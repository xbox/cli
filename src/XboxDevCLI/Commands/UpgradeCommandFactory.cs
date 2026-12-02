// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Text.Json;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

internal static class UpgradeCommandFactory
{
    internal static Command Create(Func<HttpClient>? createClient = null, Func<string>? currentVersion = null)
    {
        var command = new Command("upgrade", "Check for a newer CLI release and show manual update instructions");
        command.Options.Add(new Option<bool>("--check")
        {
            Description = "Explicitly request a version check (also the default). Never installs an update.",
        });
        command.WithMetadata(new CommandMetadata(
            Category: HelpCategory.Support,
            Safety: CommandSafety.ReadOnly,
            Scope: "The running CLI version and the latest public stable GitHub release. No sign-in or title ID is required.",
            SafetyDetails: "Only reads release metadata. Does not download binaries, prompt, run an installer, or modify the installation.",
            Output: "Whether a newer release is available and, when one is, its release notes and how to update. "
                + "--output json writes a JSON object (schemaVersion 1) with currentVersion, latestVersion, updateAvailable, "
                + "releaseNotesUrl, message, and manual instructions. Exit 0 means the check succeeded, even when an update is available.",
            Examples: ["xbox upgrade", "xbox upgrade --check --output json-compact"],
            LearnMore: [ProjectLinks.Releases, ProjectLinks.InstallationGuide],
            Terminal: TerminalView.Rows(context => Rows(context.Payload))));
        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            var output = OutputOptions.From(parseResult);
            if (output.IsTable)
            {
                ErrorWriter.WriteMessage(Program.TableUnavailableMessage, Console.Error);
                return 1;
            }
            if (parseResult.GetValue(Program.ConfirmOption))
            {
                ErrorWriter.WriteMessage("This command only checks for updates. Omit --confirm/--yes/-y; nothing will be installed.", Console.Error);
                return 1;
            }
            try
            {
                using var client = createClient?.Invoke() ?? new HttpClient
                {
                    Timeout = CliUpdateChecker.CheckTimeout,
                };
                var result = await new CliUpdateChecker(client).CheckAsync(
                    currentVersion?.Invoke() ?? CliUpdateChecker.CurrentVersion, cancellationToken);
                var json = JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web)
                {
                    WriteIndented = !output.IsCompact,
                });
                if (output.IsTerminal)
                {
                    ResultWriter.Write(json, output, Console.Out, Console.Error, envelope: false);
                }
                else
                {
                    Console.Out.WriteLine(json);
                }

                return 0;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                ErrorWriter.WriteMessage("Update check timed out. Try again later; no installation changes were made.", Console.Error);
                return 1;
            }
            // JsonDocument.Parse(byte[]) accepts a well-formed JSON document even when a
            // string value contains invalid UTF-8 bytes; GetString() on that value is what
            // throws (InvalidOperationException), not the earlier parse call. ArgumentException
            // is included defensively, matching PlayFabApiClient's string-based JsonDocument.Parse
            // call, though the byte-array overload used here does not raise it in practice.
            catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException
                or ArgumentException or InvalidOperationException or InvalidDataException)
            {
                ErrorWriter.WriteMessage($"Update check failed: {NetworkErrors.Describe(exception)}", Console.Error);
                return 1;
            }
        });
        return command.Requires(CommandRequirement.None);
    }

    /// <summary>
    /// The check's result: the version running, and, when a newer one is out, the version, its
    /// release notes, and the two ways to update.
    /// </summary>
    private static IEnumerable<StatusRow> Rows(JsonElement result)
    {
        var current = Text(result, "currentVersion");
        var latest = Text(result, "latestVersion");
        if (TerminalValues.Read(result, "updateAvailable") is not { ValueKind: JsonValueKind.True })
        {
            yield return StatusRow.Done("Up to date", current, Line.Plain("Latest release ").Then(latest));
            yield break;
        }

        yield return StatusRow.Warning("Update", Line.Range(current, latest), "Newer release available");
        yield return StatusRow.Field("Release", Line.Styled(Text(result, "releaseNotesUrl").ToPlainText(), StyleNames.Link));
        yield return StatusRow.Field("WinGet", "winget upgrade XBOX.cli");
        yield return StatusRow.Field("Manual", Line.Styled(ProjectLinks.InstallationGuide, StyleNames.Link));
    }

    private static Line Text(JsonElement element, string property) =>
        TerminalValues.Read(element, property) is { ValueKind: JsonValueKind.String } value
            ? TerminalValues.Text(value)
            : TerminalValues.Missing;
}
