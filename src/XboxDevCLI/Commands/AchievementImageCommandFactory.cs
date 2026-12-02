// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Parsing;
using System.Text;
using System.Text.Json;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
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

    public static Command Create()
    {
        var image = new Command("achievement-image", "Upload, get, list, and download registered achievement images");
        image.Subcommands.Add(CreateUpload());
        image.Subcommands.Add(CreateGet());
        image.Subcommands.Add(CreateList());
        image.Subcommands.Add(DownloadAchievementImagesCommandFactory.Create());
        return image;
    }

    private static Command CreateUpload()
    {
        var sellerOption = new XdtsSellerOption();
        var scidOption = CreateScidOption();
        var fileOption = new Option<string>("--file")
        {
            Description = "Path to a PNG with a .png filename, exactly 1920x1080 pixels and at most 20 MiB.",
            Required = true,
        };
        var command = new Command("upload", "Upload and register an achievement image");
        command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.RemoteMutation,
            Scope: "An XBOX title; --scid identifies its service configuration, and --seller-id selects its authorized seller.",
            Output: "By default, the image's asset ID, which an achievement in achievements2017.xml names as its "
                + "iconImageId, then its CDN file, size, type, and URL. With --output json, the registered image object, "
                + "including iconImageId.",
            Examples:
            [
                "xbox xbl achievement-image upload --scid aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee --file achievement-1920x1080.png --seller-id 1234567",
            ],
            Terminal: XboxLiveTerminalViews.ImageUploaded,
            SafetyDetails: "Registers a new image in production through a direct Blob upload. The CLI restarts upload once only when the service requires a new upload session; it never retries registration after a timeout or temporary failure. If the outcome is unknown, inspect registered metadata and CDN images by running the printed read-only get or list command, and reuse an asset ID if you can identify your upload. Otherwise retry the upload.",
            Table: ImageRecordTable));
        sellerOption.AddTo(command);
        command.Options.Add(scidOption);
        command.Options.Add(fileOption);
        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
            await InvokeAsync(
                parseResult,
                sellerOption,
                sellerId => Task.FromResult(
                    new XboxLiveConfigurationTarget.SelectedTarget(sellerId, parseResult.GetValue(scidOption), null)),
                (client, sellerId, scid, token) =>
                    UploadAsync(client, sellerId, scid, parseResult.GetValue(fileOption)!, token),
                action: "upload",
                cancellationToken).ConfigureAwait(false));
        return command;
    }

    private static async Task<XboxLiveAchievementImage> UploadAsync(
        XboxPartnerClient client,
        long? sellerId,
        Guid scid,
        string path,
        CancellationToken cancellationToken)
    {
        using var progress = new AchievementImageUploadProgress(
            Console.Error,
            ProgressLine.StderrIsTerminal,
            Path.GetFileName(path),
            new FileInfo(path).Length);
        using var blobClient = Program.AchievementImageUploadClientFactory?.Invoke()
            ?? AchievementImageBlobUploader.CreateClient();
        return await client.UploadAchievementImageAsync(
            sellerId, scid, path, cancellationToken, blobClient,
            progress.SetPhase, progress.ReportBytes).ConfigureAwait(false);
    }

    private static Command CreateGet()
    {
        var sellerOption = new XdtsSellerOption();
        var target = new XboxLiveConfigurationTarget();
        var assetIdOption = new Option<Guid>("--asset-id")
        {
            Description = "Asset ID returned by achievement-image upload.",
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
            Scope: "One image in an XBOX title's service configuration, chosen by --scid or --title-id.",
            Output: "By default, the image's asset ID, CDN file, size, type, and URL. With --output json, the "
                + "registered image object, including iconImageId for achievements2017.xml.",
            Examples:
            [
                "xbox xbl achievement-image get --asset-id 11111111-2222-3333-4444-555555555555 --seller-id 1234567",
                "xbox xbl achievement-image get --title-id 1234ABCD --asset-id 11111111-2222-3333-4444-555555555555",
            ],
            LearnMore:
            [
                "Use the asset ID returned by upload or list to verify a registered image.",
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
                async (client, sellerId, scid, token) =>
                {
                    using var progress = RequestProgress.Start("Getting achievement image");
                    return await client.GetAchievementImageAsync(
                        sellerId, scid, parseResult.GetValue(assetIdOption)!, token).ConfigureAwait(false);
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
            Scope: "Registered images in an XBOX title's service configuration, chosen by --scid or --title-id.",
            Output: "By default, a row per registered image with its asset ID, CDN file, size, type, and whether it's " +
                "public. With --output json, a JSON array of registered images with iconImageId for " +
                "achievements2017.xml. " + ListProgress.HelpOutput,
            Examples:
            [
                "xbox xbl achievement-image list --seller-id 1234567 --output json-compact",
                "xbox xbl achievement-image list --title-id 1234ABCD --output table",
            ],
            LearnMore:
            [
                "Find image asset IDs registered for this title.",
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
                async (client, sellerId, scid, token) =>
                {
                    using var progress = ListProgress.Start("Reading achievement images");
                    return await client.ListAchievementImagesAsync(sellerId, scid, token, progress.PageRead)
                        .ConfigureAwait(false);
                },
                action: "list",
                cancellationToken).ConfigureAwait(false));
        return command;
    }

    /// <summary>
    /// <c>upload</c>'s <c>--scid</c>. Titles bound to a title share its configuration and images, and an upload by
    /// title ID couldn't be checked for them, so <c>upload</c> takes no title ID.
    /// </summary>
    private static Option<Guid> CreateScidOption()
    {
        var option = new Option<Guid>("--scid")
        {
            Description = "Service configuration ID of the XBOX title. No default. To find it from a title ID, run "
                + "'xbox xbl config status --scope title --title-id <id>' and use its scid field.",
            Required = true,
        };
        option.Validators.Add(result =>
        {
            if (result.Tokens.Count > 0 &&
                (!Guid.TryParse(result.Tokens[0].Value, out Guid value) || value == Guid.Empty))
            {
                result.AddError("--scid must be a non-empty GUID.");
            }
        });
        return option;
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

    private static async Task<int> InvokeAsync<TResult>(
        ParseResult parseResult,
        XdtsSellerOption sellerOption,
        Func<long?, Task<XboxLiveConfigurationTarget.SelectedTarget>> select,
        Func<XboxPartnerClient, long?, Guid, CancellationToken, Task<TResult>> send,
        string action,
        CancellationToken cancellationToken)
        where TResult : IXboxLiveAchievementImageResult
    {
        var output = OutputOptions.From(parseResult);
        long? sellerId = sellerOption.GetSellerId(parseResult);
        var selected = await select(sellerId);
        Guid scid = Guid.Empty;
        try
        {
            var configuration = Program.GetConfiguration(parseResult);
            using var client = Program.XboxPartnerClientFactory is null
                ? new XboxPartnerClient(
                    configuration,
                    authenticationService: Program.GetAuthentication(parseResult))
                : Program.XboxPartnerClientFactory(configuration);
            _ = XboxPartnerCommandSupport.ResolveBaseUrl(configuration);
            scid = await ResolveScidAsync(parseResult, client, selected, cancellationToken).ConfigureAwait(false);
            string operation = action switch
            {
                "upload" => "Uploading achievement image",
                "get" => "Reading achievement image",
                "list" => "Listing achievement images",
                _ => throw new InvalidOperationException("Unknown achievement image operation."),
            };
            Program.WriteVerbose(
                parseResult.GetValue(Program.VerboseOption),
                () => $"{operation} for SCID {scid:D}" +
                    (sellerId is { } id ? $" (seller {id})" : string.Empty));
            TResult result = await send(
                client, sellerId, scid, cancellationToken)
                .ConfigureAwait(false);
            if (output.IsTerminal)
            {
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
            log.Note(BuildRecoveryCommand(parseResult, scid, sellerId, ex.AssetId));
            log.Note("Use the existing asset ID if you find your image, or retry the upload.");
            log.Note("Each upload creates a separate image asset.");
            return 1;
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
