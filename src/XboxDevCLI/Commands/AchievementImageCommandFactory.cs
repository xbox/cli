// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Parsing;
using System.Text;
using System.Text.Json;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Presentation;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

internal static class AchievementImageCommandFactory
{
    private const string ImageRequirements =
        "Image requirements: .png filename, PNG image, exactly 1920x1080 pixels, at most 20 MiB (20,971,520 bytes).";
    private static readonly IReadOnlyList<TableColumn> ImageColumns =
    [
        new("ASSET ID", JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxLiveAchievementImage.AssetId)), 38),
        new("CDN FILENAME", JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxLiveAchievementImage.CdnUrl)), 36,
            Transform: url => AchievementImageCdnFileName.FromUrl(url.GetString()) ?? "-"),
        new("WIDTH", JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxLiveAchievementImage.WidthInPixels)), 8),
        new("HEIGHT", JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxLiveAchievementImage.HeightInPixels)), 8),
        new("IMAGE TYPE", JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxLiveAchievementImage.ImageType)), 12),
        new("PUBLIC", JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxLiveAchievementImage.IsPublic)), 8),
    ];

    private static readonly TableView ImageRecordTable = TableView.Record(ImageColumns);
    // `list` prints a bare array; the collection name binds the view to the typed result.
    private static readonly TableView ImageListTable = new(
        JsonNamingPolicy.CamelCase.ConvertName(nameof(XboxLiveAchievementImageCollection.Images)),
        ImageColumns);

    public static Command Create(TerminalPrompt? terminalPrompt = null)
    {
        var image = new Command("achievement-image", "Upload, get, list, and download registered achievement images");
        image.Subcommands.Add(CreateUpload(terminalPrompt ?? TerminalPrompt.Default));
        image.Subcommands.Add(CreateGet());
        image.Subcommands.Add(CreateList());
        image.Subcommands.Add(DownloadAchievementImagesCommandFactory.Create());
        return image;
    }

    private static Command CreateUpload(TerminalPrompt prompt)
    {
        var sellerOption = new XdtsSellerOption();
        var target = new XboxLiveConfigurationTarget();
        var allowSharedOption = XboxLiveConfigurationTarget.CreateAllowSharedConfigurationOption();
        var fileOption = new Option<string>("--file")
        {
            Description = ".png file, exactly 1920x1080 pixels and at most 20 MiB.",
            Required = true,
        };
        var command = new Command("upload", "Upload and register an achievement image");
        command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.RemoteMutation,
            Details: "Each upload registers another image, even of the same file.",
            Output: "The image's asset ID, which achievements2017.xml takes as iconImageId, then its CDN file, size, "
                + "type, and URL. --output json writes the registered image, including iconImageId.",
            Examples:
            [
                new("Upload an achievement image for a title", "xbox xbl achievement-image upload --title-id 1234ABCD --file achievement-1920x1080.png --seller-id 1234567"),
                new("Upload an achievement image for a SCID", "xbox xbl achievement-image upload --scid aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee --file achievement-1920x1080.png --seller-id 1234567"),
            ],
            ExitCodes:
            [
                new(0, "Registered."),
                new(1, "Not registered: the request was rejected, or nothing was sent."),
                new(3, "Sent, but the outcome is unknown. stderr gives commands to check it."),
            ],
            Terminal: XboxLiveTerminalViews.ImageUploaded,
            Table: ImageRecordTable));
        sellerOption.AddTo(command);
        target.AddTo(command);
        command.Options.Add(fileOption);
        command.Options.Add(allowSharedOption);
        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            XboxLiveResolvedConfigurationTarget? resolved = null;
            return await InvokeAsync(
                parseResult,
                sellerOption,
                sellerId => target.SelectAsync(parseResult, sellerId),
                (client, selected, token) => UploadAsync(
                    client, selected, parseResult.GetValue(fileOption)!, parseResult.GetValue(allowSharedOption),
                    prompt, resolvedTarget => resolved = resolvedTarget, token),
                action: "upload",
                cancellationToken,
                resolvedTarget: () => resolved).ConfigureAwait(false);
        });
        return command;
    }

    private static async Task<XboxLiveAchievementImage?> UploadAsync(
        XboxPartnerClient client,
        XboxLiveConfigurationTarget.SelectedTarget selected,
        string path,
        bool allowSharedConfiguration,
        TerminalPrompt prompt,
        Action<XboxLiveResolvedConfigurationTarget> targetResolved,
        CancellationToken cancellationToken)
    {
        // A refusal at initialize uploaded nothing.
        return await XboxLiveConfigurationTarget.SendConfirmingSharedConfigurationAsync(
            allowSharedConfiguration, SendAsync, validateOnly: false, prompt, Console.Error, cancellationToken)
            .ConfigureAwait(false);

        async Task<XboxLiveAchievementImage> SendAsync(bool allowShared)
        {
            using var progress = new AchievementImageUploadProgress(
                Console.Error,
                ProgressLine.StderrIsTerminal,
                Path.GetFileName(path),
                new FileInfo(path).Length);
            using var blobClient = Program.AchievementImageUploadClientFactory?.Invoke()
                ?? AchievementImageBlobUploader.CreateClient();
            return await client.UploadAchievementImageAsync(
                selected.SellerId, selected.Scid, selected.TitleId, path, cancellationToken, blobClient,
                progress.SetPhase, progress.ReportBytes, allowShared, targetResolved).ConfigureAwait(false);
        }
    }

    private static Command CreateGet()
    {
        var sellerOption = new XdtsSellerOption();
        var target = new XboxLiveConfigurationTarget();
        var assetIdOption = new Option<Guid>("--asset-id")
        {
            Description = "Asset ID, as achievement-image upload or list returns it.",
            Required = true,
        };
        assetIdOption.Validators.Add(result =>
        {
            if (result.Tokens.Count > 0 &&
                (!Guid.TryParse(result.Tokens[0].Value, out Guid value) || value == Guid.Empty))
            {
                result.AddError("--asset-id must be a non-empty GUID.");
            }
        });
        var command = new Command("get", "Get an already registered achievement image");
        command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.ReadOnly,
            Output: "The image's asset ID, CDN file, size, type, and URL. --output json writes the registered image, "
                + "including iconImageId, the value achievements2017.xml takes.",
            Examples:
            [
                new("Get an image of the title in saved context", "xbox xbl achievement-image get --asset-id 11111111-2222-3333-4444-555555555555"),
                new("Get an image of another title", "xbox xbl achievement-image get --title-id 1234ABCD --asset-id 11111111-2222-3333-4444-555555555555"),
            ],
            Terminal: XboxLiveTerminalViews.Image,
            Table: ImageRecordTable));
        sellerOption.AddTo(command);
        target.AddTo(command);
        command.Options.Add(assetIdOption);
        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
            await InvokeAsync(
                parseResult,
                sellerOption,
                sellerId => target.SelectAsync(parseResult, sellerId),
                async (client, selected, token) =>
                {
                    using var progress = RequestProgress.Start("Getting achievement image");
                    return await client.GetAchievementImageAsync(
                        selected.SellerId, selected.Scid!.Value, parseResult.GetValue(assetIdOption)!, token)
                        .ConfigureAwait(false);
                },
                action: "get",
                cancellationToken).ConfigureAwait(false));
        return command;
    }

    private static Command CreateList()
    {
        var sellerOption = new XdtsSellerOption();
        var target = new XboxLiveConfigurationTarget();
        var command = new Command("list", "List registered achievement images for a title or SCID");
        command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.ReadOnly,
            Output: "A row per registered image: its asset ID, CDN file, size, type, and whether it's public. "
                + "--output json writes an array of the images, each including iconImageId, the value "
                + "achievements2017.xml takes.",
            Examples:
            [
                new("List the images of the title in saved context", "xbox xbl achievement-image list"),
                new("List another title's images, as a table", "xbox xbl achievement-image list --title-id 1234ABCD --output table"),
            ],
            Terminal: XboxLiveTerminalViews.Images,
            Table: ImageListTable));
        sellerOption.AddTo(command);
        target.AddTo(command);
        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
            await InvokeAsync(
                parseResult,
                sellerOption,
                sellerId => target.SelectAsync(parseResult, sellerId),
                async (client, selected, token) =>
                {
                    using var progress = ListProgress.Start("Reading achievement images");
                    return await client.ListAchievementImagesAsync(
                        selected.SellerId, selected.Scid!.Value, token, progress.PageRead).ConfigureAwait(false);
                },
                action: "list",
                cancellationToken).ConfigureAwait(false));
        return command;
    }

    /// <summary>
    /// The SCID to read images from: <c>--scid</c> as given, or the one XBOX services use for a title ID, which is its
    /// primary title's when it's bound, written to stderr with <c>--verbose</c>.
    /// </summary>
    internal static async Task<Guid> ResolveScidAsync(
        ParseResult result,
        XboxPartnerClient client,
        XboxLiveConfigurationTarget.SelectedTarget selected,
        CancellationToken cancellationToken)
    {
        if (selected.Scid is { } scid)
        {
            return scid;
        }

        XboxLiveResolvedConfigurationTarget? resolved = null;
        using (RequestProgress.Start($"Looking up XBOX title {selected.TitleId}"))
        {
            await client.GetXboxLiveConfigurationStatusAsync(
                selected.SellerId, XboxLiveScope.Title, null, null, cancellationToken,
                selected.TitleId, target => resolved = target).ConfigureAwait(false);
        }

        // A title ID request always names the SCID it used, or fails.
        if (result.GetValue(Program.VerboseOption))
        {
            XboxLiveConfigurationTarget.WriteResolved(resolved!, selected.SellerId, Console.Error);
        }

        return resolved!.Scid;
    }

    /// <summary>
    /// Runs an achievement image request. A get or list by title ID first looks up the title's SCID. An upload sends
    /// the title ID itself, and <paramref name="resolvedTarget"/> returns the configuration the service used.
    /// </summary>
    private static async Task<int> InvokeAsync<TResult>(
        ParseResult parseResult,
        XdtsSellerOption sellerOption,
        Func<long?, Task<XboxLiveConfigurationTarget.SelectedTarget>> select,
        Func<XboxPartnerClient, XboxLiveConfigurationTarget.SelectedTarget, CancellationToken, Task<TResult?>> send,
        string action,
        CancellationToken cancellationToken,
        Func<XboxLiveResolvedConfigurationTarget?>? resolvedTarget = null)
        where TResult : class, IXboxLiveAchievementImageResult
    {
        var output = OutputOptions.From(parseResult);
        long? sellerId = sellerOption.GetSellerId(parseResult);
        var selected = await select(sellerId);
        try
        {
            var configuration = Program.GetConfiguration(parseResult);
            using var client = Program.XboxPartnerClientFactory is null
                ? new XboxPartnerClient(
                    configuration,
                    authenticationService: Program.GetAuthentication(parseResult))
                : Program.XboxPartnerClientFactory(configuration);
            _ = XboxPartnerCommandSupport.ResolveBaseUrl(configuration);
            if (action != "upload")
            {
                selected = selected with
                {
                    Scid = await ResolveScidAsync(parseResult, client, selected, cancellationToken).ConfigureAwait(false),
                    TitleId = null,
                };
            }

            string operation = action switch
            {
                "upload" => "Uploading achievement image",
                "get" => "Reading achievement image",
                "list" => "Listing achievement images",
                _ => throw new InvalidOperationException("Unknown achievement image operation."),
            };
            Program.WriteVerbose(
                parseResult.GetValue(Program.VerboseOption),
                () => $"{operation} for " +
                    (selected.TitleId is { } title ? $"title {title}" : $"SCID {selected.Scid:D}") +
                    (sellerId is { } id ? $" (seller {id})" : string.Empty));
            // An upload to shared configuration that wasn't confirmed has said why.
            if (await send(client, selected, cancellationToken).ConfigureAwait(false) is not { } result)
            {
                return 1;
            }

            if (resolvedTarget?.Invoke() is { } resolved)
            {
                XboxLiveConfigurationTarget.WriteResolved(resolved, sellerId, Console.Error);
            }

            if (output.IsTerminal)
            {
                ResultWriter.SetApart(Console.Error);
                ResultWriter.Write(FormatImageJson(result, compact: true), output, Console.Out, Console.Error, envelope: false);
                return 0;
            }

            string formatted;
            if (output.TableView is { } view)
            {
                using var document = JsonDocument.Parse(result.RawResponse);
                formatted = result is XboxLiveAchievementImageCollection
                    ? TableFormatter.FormatCollection(document.RootElement, view)
                    : TableFormatter.Format(document.RootElement, view);
            }
            else
            {
                formatted = FormatImageJson(result, output.IsCompact);
            }

            Console.Out.WriteLine(formatted);
            return 0;
        }
        catch (XboxPartnerUploadOutcomeException ex)
        {
            if (ex.InnerException is XboxPartnerApiException api)
            {
                XboxPartnerCommandSupport.WriteProblem(
                    XboxPartnerCommandErrorFormatter.Format(api, compact: true, sensitiveValues: ex.SensitiveValues),
                    Console.Error);
            }
            else
            {
                XboxPartnerCommandSupport.WriteError(
                    $"Request failed: {XboxPartnerCommandErrorFormatter.Redact(ex.Message, ex.SensitiveValues)}",
                    XboxPartnerCommandSupport.CorrelationIdOf(ex));
            }

            var log = StepLog.Start();
            log.Write(StatusRow.Warning(
                "Upload", "Outcome unknown", "The service did not confirm image registration"));
            log.Note("Inspect registered image metadata and CDN image contents by running:");
            log.Note(BuildRecoveryCommand(
                parseResult, resolvedTarget?.Invoke()?.Scid ?? selected.Scid!.Value, sellerId, ex.AssetId));
            log.Note("Use the existing asset ID if you find your image, or retry the upload.");
            log.Note("Each upload creates a separate image asset.");
            return XboxPartnerCommandSupport.OutcomeUnknownExitCode;
        }
        catch (XboxPartnerImageRegistrationRejectedException ex)
        {
            XboxPartnerCommandSupport.WriteProblem(XboxPartnerCommandErrorFormatter.Format(
                (XboxPartnerApiException)ex.InnerException!, compact: true,
                sensitiveValues: ex.SensitiveValues), Console.Error);
            StepLog.Start().Note(ex.Resolution);
            return 1;
        }
        catch (XboxPartnerApiException ex)
        {
            bool uploadBadRequest = action == "upload" &&
                ex.StatusCode == System.Net.HttpStatusCode.BadRequest;
            XboxPartnerCommandSupport.WriteProblem(XboxPartnerCommandErrorFormatter.Format(
                ex, compact: true,
                uploadBadRequest ? ImageRequirements : null,
                omitAdditionalDetailWithFieldErrors: uploadBadRequest), Console.Error);
            return 1;
        }
        catch (XboxPartnerResponseException ex)
        {
            XboxPartnerCommandSupport.WriteError($"Request failed: {ex.Message}", ex.CorrelationId);
            return 1;
        }
        catch (OperationCanceledException) when (action == "upload" && cancellationToken.IsCancellationRequested)
        {
            StepLog.Start().Note("Canceled before the registration request was sent, so no image was registered.");
            return 1;
        }
        catch (Exception ex) when (!XboxPartnerCommandSupport.IsCallerCancellation(ex, cancellationToken))
        {
            XboxPartnerCommandSupport.WriteError(
                $"Request failed: {ex.Message}", XboxPartnerCommandSupport.CorrelationIdOf(ex));
            return 1;
        }
    }

    private static string FormatImageJson(IXboxLiveAchievementImageResult result, bool compact)
    {
        using var document = JsonDocument.Parse(result.RawResponse);
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = !compact }))
        {
            if (result is XboxLiveAchievementImageCollection collection)
            {
                writer.WriteStartArray();
                for (int index = 0; index < collection.Images.Count; index++)
                {
                    WriteImage(document.RootElement[index], collection.Images[index].AssetId, writer);
                }
                writer.WriteEndArray();
            }
            else if (result is XboxLiveAchievementImage image)
            {
                WriteImage(document.RootElement, image.AssetId, writer);
            }
            else
            {
                throw new InvalidOperationException("Unsupported achievement image response.");
            }
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteImage(JsonElement response, Guid assetId, Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        foreach (JsonProperty property in response.EnumerateObject())
        {
            if (property.Name != "iconImageId")
            {
                property.WriteTo(writer);
            }
        }
        writer.WriteString("iconImageId", assetId);
        writer.WriteEndObject();
    }

    private static string BuildRecoveryCommand(
        ParseResult result, Guid scid, long? sellerId, Guid? assetId)
    {
        var arguments = new List<string>();
        arguments.AddRange([
            "xbl", "achievement-image", assetId is null ? "list" : "get",
            "--scid", scid.ToString("D"),
        ]);
        if (sellerId is { } id)
        {
            arguments.AddRange(["--seller-id", id.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        }

        if (assetId is { } knownAssetId)
        {
            arguments.AddRange(["--asset-id", knownAssetId.ToString("D")]);
        }

        return RecoveryCommandArguments.Build(result, arguments);
    }
}
