// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Presentation;
using XboxDevCLI.Services;
using XboxDevCLI.Telemetry;

namespace XboxDevCLI.Commands;

internal sealed class XboxLiveConfigurationTarget
{
    private readonly Option<Guid?> _scid;
    private readonly Option<string?> _title;

    public XboxLiveConfigurationTarget(Func<ParseResult, bool>? applies = null)
    {
        _scid = new Option<Guid?>("--scid")
        {
            Description = "Service configuration ID (SCID), instead of --title-id.",
        };
        _scid.Validators.Add(result =>
        {
            if (result.Tokens.Count > 0 &&
                (!Guid.TryParse(result.Tokens[0].Value, out var value) || value == Guid.Empty))
            {
                result.AddError($"--scid must be a non-empty GUID; got '{result.Tokens[0].Value}'.");
            }
        });
        _title = XboxPartnerCommandSupport.CreateTitleIdOption(
            "XBOX title ID, such as 1234ABCD.",
            result => (applies?.Invoke(result) ?? true) && result.GetResult(_scid) is not { Implicit: false });
    }

    public void AddTo(Command command)
    {
        command.Options.Add(_scid);
        command.Options.Add(_title);
        command.Validators.Add(result =>
        {
            if (result.GetResult(_scid) is { Implicit: false } &&
                result.GetResult(_title) is { Implicit: false })
            {
                result.AddError("--scid and --title-id cannot be combined.");
            }
        });
    }

    public async Task<SelectedTarget> SelectAsync(ParseResult result, long? sellerId)
    {
        if (result.GetValue(_scid) is { } scid)
        {
            return new SelectedTarget(sellerId, scid, null);
        }

        if (result.GetValue(_title) is not { } title)
        {
            TelemetryRecorder.RecordError(TelemetryErrorTypes.Context);
            throw new InvalidOperationException(await ContextResolver.GetMissingMessageAsync(result, _title));
        }

        XboxTitleId.TryNormalize(title, out var normalized);
        return new SelectedTarget(sellerId, null, normalized);
    }

    /// <summary>
    /// Writes the configuration a request used, as a row such as
    /// <c>· Target   SCID …   seller 1234567 · title 1234ABCD</c>: a note beside the steps of a read, or, when
    /// <paramref name="settled"/>, a part of a change that's settled before it asks or sends.
    /// </summary>
    public static void WriteResolved(
        XboxLiveResolvedConfigurationTarget target, long? selectedSeller, TextWriter stderr, bool settled = false) =>
        new Terminal.StepLog(Terminal.TerminalStream.For(stderr)).Write(
            Row(target, selectedSeller, settled ? Terminal.Glyph.Done : Terminal.Glyph.Info));

    /// <summary>
    /// The configuration a request used, as a row with <paramref name="glyph"/>, or as a field of a result when
    /// it's null.
    /// </summary>
    public static Terminal.StatusRow Row(
        XboxLiveResolvedConfigurationTarget target, long? selectedSeller, Terminal.Glyph? glyph = null) =>
        Terminal.StatusRow.Of(
            glyph,
            "Target",
            $"SCID {target.Scid:D}",
            Terminal.Line.Join([
                target.SellerId is { } seller
                    ? $"seller {seller.ToString(CultureInfo.InvariantCulture)}"
                        + (selectedSeller.HasValue ? "" : " (only authorized seller)")
                    : "seller unknown",
                target.TitleId is null ? null : $"title {target.TitleId}",
                target.ResolvedTitleId is not null && target.ResolvedTitleId != target.TitleId
                    ? $"primary title {target.ResolvedTitleId}"
                    : null,
            ]));

    public const string AllowSharedConfigurationOptionName = "--allow-shared-configuration";

    public const string AllowSharedConfigurationHint =
        $"Rerun with {AllowSharedConfigurationOptionName} to change the shared configuration.";

    public static Option<bool> CreateAllowSharedConfigurationOption() => new(AllowSharedConfigurationOptionName)
    {
        Description = "Change configuration other titles are bound to without asking. Not checked with --scid.",
    };

    /// <summary>
    /// Reads the service's refusal of a write to configuration other titles share, which it returns until the
    /// request sends allowSharedConfiguration. Returns null for any other error.
    /// </summary>
    public static SharedConfiguration? ReadSharedConfiguration(XboxPartnerApiException exception)
    {
        if (exception.StatusCode != System.Net.HttpStatusCode.Conflict)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(exception.ResponseBody);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                GetString(root, "code") != XboxPartnerCommandErrorFormatter.SharedConfigurationRequiresConfirmationCode ||
                !Guid.TryParse(GetString(root, "scid"), out Guid scid) || scid == Guid.Empty ||
                !root.TryGetProperty("boundTitleIds", out JsonElement bound) || bound.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var titles = new List<string>();
            foreach (JsonElement title in bound.EnumerateArray())
            {
                if (title.ValueKind != JsonValueKind.String || !XboxTitleId.TryNormalize(title.GetString()!, out var id))
                {
                    return null;
                }

                titles.Add(id);
            }

            string? owner = GetString(root, "titleId") is { } rawOwner && XboxTitleId.TryNormalize(rawOwner, out var normalized)
                ? normalized
                : null;
            return titles.Count == 0 ? null : new SharedConfiguration(scid, owner, titles);
        }
        catch (JsonException)
        {
            return null;
        }

        static string? GetString(JsonElement element, string name) =>
            element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
    }

    public static string SharedConfigurationMessage(SharedConfiguration shared, bool validateOnly = false)
    {
        const int Listed = 10;
        int count = shared.BoundTitleIds.Count;
        string titles = string.Join(", ", shared.BoundTitleIds.Take(Listed)) +
            (count > Listed ? $", and {count - Listed} more" : "");
        return $"This configuration (SCID {shared.Scid:D}" +
            (shared.TitleId is null ? "" : $", title {shared.TitleId}") +
            $") is shared by {count} bound title{(count == 1 ? "" : "s")}: {titles}. " +
            (validateOnly
                ? "Validation checks it against all of them; nothing is saved."
                : "Changes apply to all of them.");
    }

    /// <summary>
    /// Sends with <paramref name="send"/>, passing whether to allow shared configuration. When XBOX services refuse
    /// because other titles share the configuration, it calls <paramref name="onRefused"/>, explains, and asks
    /// whether to send again allowing it; without a terminal it writes the service's error, which says how to opt in.
    /// Returns null, having written why, when it doesn't send again.
    /// </summary>
    public static async Task<T?> SendConfirmingSharedConfigurationAsync<T>(
        bool allowShared,
        Func<bool, Task<T>> send,
        bool validateOnly,
        TerminalPrompt? prompt,
        TextWriter stderr,
        CancellationToken cancellationToken,
        Action? onRefused = null)
        where T : class
    {
        XboxPartnerApiException refusal;
        SharedConfiguration shared;
        try
        {
            return await send(allowShared).ConfigureAwait(false);
        }
        catch (XboxPartnerApiException ex) when (!allowShared && ReadSharedConfiguration(ex) is { } found)
        {
            (refusal, shared) = (ex, found);
        }

        onRefused?.Invoke();
        Terminal.ErrorWriter.WriteWarning(SharedConfigurationMessage(shared, validateOnly), stderr);
        if (prompt is null || !prompt.IsInteractive)
        {
            XboxPartnerCommandSupport.WriteProblem(
                XboxPartnerCommandErrorFormatter.Format(refusal, compact: true), stderr);
            TelemetryRecorder.RecordError(TelemetryErrorTypes.NotConfirmed);
            return null;
        }

        var log = new Terminal.StepLog(Terminal.TerminalStream.For(stderr));
        bool confirmed;
        try
        {
            // A known refusal, so Ctrl+C here says nothing changed rather than exiting quietly.
            confirmed = await prompt.ConfirmAsync(
                log,
                validateOnly ? "Validate the shared configuration?" : "Change the shared configuration?",
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            confirmed = false;
        }

        if (confirmed)
        {
            return await send(true).ConfigureAwait(false);
        }

        log.Write(Terminal.StatusRow.Failed(
            "Confirm",
            "Canceled",
            validateOnly ? "Nothing was validated." : "Nothing was changed."));
        XboxPartnerCommandSupport.WriteCorrelationRow(refusal.CorrelationId, stderr);
        TelemetryRecorder.RecordError(TelemetryErrorTypes.NotConfirmed);
        return null;
    }

    /// <summary>A configuration other titles are bound to: its SCID, the title that owns it, and theirs.</summary>
    internal sealed record SharedConfiguration(Guid Scid, string? TitleId, IReadOnlyList<string> BoundTitleIds);

    internal sealed record SelectedTarget(long? SellerId, Guid? Scid, string? TitleId)
    {
        public string Describe() =>
            $"seller {(SellerId?.ToString(CultureInfo.InvariantCulture) ?? "(only authorized seller)")}" +
            (TitleId is null ? "" : $", title {TitleId}") +
            (Scid.HasValue ? $", SCID {Scid:D}" : "");
    }
}
