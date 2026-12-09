// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.CommandLine;
using System.Text.Encodings.Web;
using System.Text.Json;
using XboxDevCLI.PlayFab.Generated.Data;
using XboxDevCLI.Services;
using XboxDevCLI.Telemetry;
using XboxDevCLI.Terminal;
using static XboxDevCLI.PlayFab.Commands.PlayFabCommandHelper;

namespace XboxDevCLI.PlayFab.Commands;

/// <summary>
/// Creates the "playfab file" command group for listing, downloading, uploading, and deleting
/// entity files via the PlayFab Data (File) API.
/// </summary>
internal static class FileCommandFactory
{
    private static readonly string[] AllowedAzureBlobHostSuffixes =
    [
        "blob.core.windows.net",
        "blob.core.usgovcloudapi.net",
        "blob.core.chinacloudapi.cn",
        "blob.core.cloudapi.de",
    ];

    private static readonly JsonSerializerOptions OutputOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
    };

    internal const string GetFilesPath = "/File/GetFiles";
    internal const string InitiateFileUploadsPath = "/File/InitiateFileUploads";
    internal const string FinalizeFileUploadsPath = "/File/FinalizeFileUploads";
    internal const string AbortFileUploadsPath = "/File/AbortFileUploads";
    internal const string DeleteFilesPath = "/File/DeleteFiles";

    /// <summary>How long canceling a pending upload may take, which also bounds the wait after Ctrl-C.</summary>
    internal static readonly TimeSpan AbortTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Creates the client for the storage transfer; tests replace it to fake storage.</summary>
    internal static Func<HttpClient>? BlobClientFactory;

    public static Command Create()
    {
        var command = new Command("file", "Manage entity files");
        command.Subcommands.Add(CreateListCommand());
        command.Subcommands.Add(CreateDownloadCommand());
        command.Subcommands.Add(CreateUploadCommand());
        command.Subcommands.Add(CreateDeleteCommand());

        return command;
    }

    internal static (string apiPath, GetFilesRequest request) BuildListCall(
        string entityId, string entityType)
    {
        var request = new GetFilesRequest
        {
            Entity = new EntityKey { Id = entityId, Type = entityType },
        };

        return (GetFilesPath, request);
    }

    internal static (string apiPath, DeleteFilesRequest request) BuildDeleteCall(
        string entityId, string entityType, string[] fileNames)
    {
        var request = new DeleteFilesRequest
        {
            Entity = new EntityKey { Id = entityId, Type = entityType },
            FileNames = new List<string>(fileNames),
        };

        return (DeleteFilesPath, request);
    }

    private const string EntityPurpose = "The entity whose files to use";

    private static Command CreateListCommand()
    {
        var command = new Command("list", "List an entity's files");
        var entityOptions = EntityOptions.AddTo(command, EntityPurpose, EntityRequirement.Required);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            entityOptions.WithClientAsync(parseResult, cancellationToken, (client, entity, output, stdout, stderr, cancellationToken) =>
                RunListAsync(
                    client,
                    entity!.Value.Id,
                    entity.Value.Type,
                    output, stdout, stderr,
                    cancellationToken)));

        // File metadata is keyed by file name rather than returned as an array; the renderer
        // enumerates the values of a keyed collection, so a view describes it the same way.
        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [GetFilesPath],
            Examples:
            [
                new("List a player's files", "xbox playfab file list --entity title_player_account/TITLEPLAYER123"),
                new("List a player's files as a table", "xbox playfab file list --entity title_player_account/TITLEPLAYER123 --output table"),
                new("List the title's own files", "xbox playfab file list --entity title --playfab-title-id ABC123"),
                new("List the files of the player with a PSN account ID", "xbox playfab file list --player psn/1000000000000000001"),
            ],
            Output: "A row for each of the entity's files, with its name, size, and when it was last modified. "
                + "--output json writes the files keyed by name, each with its FileName, Size, LastModified, "
                + "Checksum, and DownloadUrl. Each DownloadUrl is a pre-authenticated URL that grants download "
                + "access for a limited time.",
            Terminal: TerminalView.Collection(
                nameof(GetFilesResponse.Metadata),
                "file",
                TerminalColumn.Of("NAME", nameof(GetFileMetadata.FileName), 40),
                new TerminalColumn("SIZE", file => TerminalValues.Read(file, nameof(GetFileMetadata.Size)) is { ValueKind: JsonValueKind.Number } size
                    ? Line.Plain(size.TryGetInt64(out var bytes) ? Bytes(bytes) : size.GetRawText())
                    : TerminalValues.Missing, 16),
                new TerminalColumn("MODIFIED", file => TerminalValues.Read(file, nameof(GetFileMetadata.LastModified)) is { } time
                    ? TerminalValues.Time(time)
                    : TerminalValues.Missing, 24)),
            Table: new TableView(
                nameof(GetFilesResponse.Metadata),
                [
                    new TableColumn("FILE NAME", nameof(GetFileMetadata.FileName), 40),
                    new TableColumn("LAST MODIFIED", nameof(GetFileMetadata.LastModified), 24),
                    new TableColumn("CHECKSUM", nameof(GetFileMetadata.Checksum), 34),
                ])));
    }

    /// <summary>
    /// Executes the "file list" logic against an already-constructed client.
    /// Extracted from the command action so the branching/output logic can be
    /// unit-tested with a fake transport and captured output streams.
    /// </summary>
    internal static async Task<int> RunListAsync(
        PlayFabApiClient client,
        string entityId,
        string entityType,
        Output.OutputOptions output,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(output);

        var (apiPath, request) = BuildListCall(entityId, entityType);
        var jsonBody = JsonSerializer.Serialize(request, RequestOptions);

        try
        {
            var response = await client.CallApiAsync(apiPath, jsonBody, cancellationToken: cancellationToken);

            // This command has its own formatter rather than routing through the shared invoke
            // path, so it honours the declared view itself. Taking OutputOptions rather than a
            // bare format string is what makes that obligation visible in the signature.
            if (output.IsTerminal)
            {
                WriteFileMetadataTerminal(response, output, stdout, stderr);
            }
            else
            {
                stdout.WriteLine(output.TableView is null
                    ? FormatFileMetadata(response, output.IsCompact)
                    : FormatFileMetadataTable(response, output.TableView));
            }

            return 0;
        }
        catch (PlayFabApiException ex)
        {
            ErrorWriter.Write(ex, stderr);
            return 1;
        }
    }

    private static Command CreateDownloadCommand()
    {
        var nameOption = new Option<string>("--name")
        {
            Description = "Name of the file to download.",
            Required = true,
        };

        var outputPathOption = new Option<string?>("--dest")
        {
            Description = "Local path to write. Default: the file's name, in the current directory.",
        };

        var command = new Command("download", "Download one of an entity's files")
        {
            nameOption,
            outputPathOption,
        };
        var entityOptions = EntityOptions.AddTo(command, EntityPurpose, EntityRequirement.Required);

        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            var fileName = parseResult.GetValue(nameOption)!;
            var outputPath = parseResult.GetValue(outputPathOption);
            var output = Output.OutputOptions.From(parseResult);

            try
            {
                using var client = PlayFabCommandHelper.CreateClient(parseResult);
                if (await entityOptions.TryResolveAsync(parseResult, client, Console.Error, cancellationToken) is not (true, { } entity))
                {
                    return 1;
                }

                var (entityId, entityType) = (entity.Id, entity.Type);
                using var httpClient = BlobClientFactory?.Invoke() ?? new HttpClient();
                return await RunDownloadAsync(
                    client, httpClient, entityId, entityType, fileName, outputPath,
                    BuildListCommandSuggestion(parseResult, entityId, entityType), Console.Error, cancellationToken);
            }
            catch (Exception ex) when (CommandErrorBoundary.IsExpected(ex))
            {
                ErrorWriter.WriteMessage($"Download failed: {TerminalText.Message(NetworkErrors.Describe(ex))}", Console.Error);
                return 1;
            }
        });

        // Only GetFiles is a PlayFab call; the bytes come from the storage URL it returns. The
        // details name the local write because that is the part of the effect the read-only
        // classification does not cover.
        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [GetFilesPath],
            Details: "Replaces a local file already at the destination.",
            Examples:
            [
                new("Download a player's save.json to the current directory", "xbox playfab file download --entity title_player_account/TITLEPLAYER123 --name save.json"),
                new("Download it to another path", "xbox playfab file download --entity title_player_account/TITLEPLAYER123 --name save.json --dest backup/save.json"),
                new("Download the save.json of the player with a PlayFab ID", "xbox playfab file download --player PLAYER123 --name save.json"),
            ],
            Output: FileOperationOutput("where it wrote the file"),
            Terminal: TerminalView.Rendered));
    }

    /// <summary>
    /// Describes what a file operation writes, for its Help. Upload, download, and delete move or
    /// remove a file, like <c>cp</c> and <c>rm</c>; they aren't data commands, so they return no
    /// JSON and leave stdout empty, which keeps a script from reading their message as data.
    /// </summary>
    private static string FileOperationOutput(string stderrMessage) =>
        "Nothing on stdout. stderr says " + stderrMessage + ".";

    /// <summary>
    /// The <c>file list</c> invocation that shows the files on the same entity of the same title,
    /// for an error to suggest. The title is always named, even when it came from saved context,
    /// so the suggestion reads the same title wherever it is run.
    /// </summary>
    internal static string BuildListCommandSuggestion(
        ParseResult parseResult, string entityId, string entityType) =>
        $"{CliIdentity.CommandName} playfab file list " +
        $"--entity {ShellQuoting.Quote($"{entityType}/{entityId}")}" +
        PlayFabCommandHelper.RecoveryOptions(parseResult);

    /// <summary>
    /// Executes the "file download" logic against an already-constructed
    /// PlayFab client and a blob-transfer <see cref="HttpClient"/>. Extracted
    /// from the command action so the metadata-parsing and download branches
    /// can be unit-tested with fake transports and a captured error stream.
    /// It takes no stdout: a file operation writes nothing there. When the
    /// file isn't on the entity, the error suggests <paramref name="listCommand"/>,
    /// from <see cref="BuildListCommandSuggestion"/>.
    /// </summary>
    internal static async Task<int> RunDownloadAsync(
        PlayFabApiClient client,
        HttpClient blobClient,
        string entityId,
        string entityType,
        string fileName,
        string? outputPath,
        string listCommand,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        string resolvedOutputPath;

        try
        {
            resolvedOutputPath = ResolveDownloadOutputPath(outputPath, fileName);

            // Get the file metadata (which includes the download URL)
            var (apiPath, request) = BuildListCall(entityId, entityType);
            var response = await client.CallApiAsync(apiPath, JsonSerializer.Serialize(request, RequestOptions), cancellationToken: cancellationToken);

            // Extract the download URL from the Metadata dictionary
            using var doc = JsonDocument.Parse(response);
            var dataElement = doc.RootElement.TryGetProperty("data", out var d) ? d : doc.RootElement;

            if (!dataElement.TryGetProperty("Metadata", out var metadata) ||
                metadata.ValueKind != JsonValueKind.Object)
            {
                ErrorWriter.WriteMessage("No files found on this entity.", stderr);
                return 1;
            }

            // Suggests `file list` instead of printing the entity's file names, which are
            // unbounded and come from PlayFab unsanitized.
            if (!metadata.TryGetProperty(fileName, out var fileEntry))
            {
                ErrorWriter.WriteMessage($"File '{fileName}' not found on this entity. To see its files, run:\n{listCommand}", stderr);
                return 1;
            }

            if (!fileEntry.TryGetProperty("DownloadUrl", out var urlElement) ||
                urlElement.ValueKind != JsonValueKind.String)
            {
                ErrorWriter.WriteMessage($"No download URL available for '{fileName}'.", stderr);
                return 1;
            }

            var downloadUrl = urlElement.GetString()!;
            ValidateAzureBlobTransferUrl(downloadUrl, "download");

            // Download the file
            using var downloadResponse = await blobClient.GetAsync(downloadUrl, cancellationToken);
            TelemetryRecorder.RecordResponseStatus((int)downloadResponse.StatusCode);
            if (!downloadResponse.IsSuccessStatusCode)
            {
                ErrorWriter.WriteMessage($"Download failed with HTTP {(int)downloadResponse.StatusCode}.", stderr);
                return 1;
            }

            var directory = Path.GetDirectoryName(resolvedOutputPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            long bytesWritten;
            await using (var fileStream = new FileStream(resolvedOutputPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await downloadResponse.Content.CopyToAsync(fileStream, cancellationToken);
                bytesWritten = fileStream.Length;
            }

            WriteRows(
                stderr,
                StatusRow.Downloaded(fileName, Bytes(bytesWritten)),
                StatusRow.Field("Saved to", resolvedOutputPath));
            return 0;
        }
        catch (PlayFabApiException ex)
        {
            ErrorWriter.Write(ex, stderr);
            return 1;
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // The transfer timed out. Ctrl-C isn't caught, so it stops the command quietly.
            TelemetryRecorder.RecordError(TelemetryErrorTypes.Transport);
            ErrorWriter.WriteMessage($"Download failed: {ex.Message}", stderr);
            return 1;
        }
    }

    internal static string ResolveDownloadOutputPath(string? outputPath, string fileName)
    {
        var baseDirectory = Path.GetFullPath(Directory.GetCurrentDirectory());

        if (outputPath is null)
        {
            ValidateDefaultDownloadFileName(fileName);
            return ResolveConfinedPath(baseDirectory, fileName);
        }

        if (string.IsNullOrWhiteSpace(outputPath))
        {
            throw new InvalidOperationException("Download destination resolves to an empty path.");
        }

        // `-` is reserved for stdout, which isn't implemented yet. Without this, it would be a
        // relative path, and the download would land in a file named `-`.
        if (outputPath == "-")
        {
            throw new InvalidOperationException(
                "Downloading to stdout with '--dest -' isn't implemented yet. Pass a file path to --dest.");
        }

        ValidateDestinationFileName(outputPath);

        string resolvedOutputPath;
        if (Path.IsPathRooted(outputPath))
        {
            resolvedOutputPath = Path.GetFullPath(outputPath);
        }
        else
        {
            resolvedOutputPath = ResolveConfinedPath(baseDirectory, outputPath);
        }

        if (Directory.Exists(resolvedOutputPath))
        {
            throw new InvalidOperationException("Download destination must include a file name.");
        }

        return resolvedOutputPath;
    }

    internal static void ValidateDefaultDownloadFileName(string fileName)
    {
        if (LocalFileNameValidator.IsInvalid(
            fileName,
            enforceWindowsRules: OperatingSystem.IsWindows()))
        {
            throw new InvalidOperationException(
                $"PlayFab file name '{fileName}' is not a valid local file name. Specify a local file path with --dest.");
        }
    }

    private static void ValidateDestinationFileName(string outputPath)
    {
        var destinationFileName = Path.GetFileName(outputPath);
        if (string.IsNullOrEmpty(destinationFileName) || destinationFileName is "." or "..")
        {
            throw new InvalidOperationException("Download destination must include a file name.");
        }
    }

    private static string ResolveConfinedPath(string baseDirectory, string path)
    {
        var candidatePath = Path.GetFullPath(path, baseDirectory);
        var relativeToBase = Path.GetRelativePath(baseDirectory, candidatePath);

        if (relativeToBase.Equals("..", StringComparison.Ordinal) ||
            relativeToBase.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ||
            relativeToBase.StartsWith($"..{Path.AltDirectorySeparatorChar}", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Download destination must stay within the expected directory.");
        }

        return candidatePath;
    }

    internal static void ValidateAzureBlobTransferUrl(string url, string operation)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var parsedUrl) || string.IsNullOrWhiteSpace(parsedUrl.Host))
        {
            throw new InvalidOperationException($"Invalid {operation} URL returned by PlayFab.");
        }

        if (!IsAllowedAzureBlobHost(parsedUrl.Host))
        {
            throw new InvalidOperationException(
                $"Rejected {operation} URL host '{parsedUrl.Host}'. Only Azure Blob Storage hosts are allowed.");
        }
    }

    internal static bool IsAllowedAzureBlobHost(string host)
    {
        foreach (var suffix in AllowedAzureBlobHostSuffixes)
        {
            if (host.Equals(suffix, StringComparison.OrdinalIgnoreCase) ||
                host.EndsWith($".{suffix}", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static Command CreateUploadCommand()
    {
        var fileOption = new Option<string>("--file")
        {
            Description = "Local file to upload.",
            Required = true,
        };

        var nameOption = new Option<string?>("--name")
        {
            Description = "Name to store the file under. Default: the local file's name.",
        };

        var command = new Command("upload", "Upload a file to an entity, adding or replacing it")
        {
            fileOption,
            nameOption,
        };
        var entityOptions = EntityOptions.AddTo(command, EntityPurpose, EntityRequirement.Required);

        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            var filePath = parseResult.GetValue(fileOption)!;
            var remoteName = parseResult.GetValue(nameOption);
            var output = Output.OutputOptions.From(parseResult);

            try
            {
                using var client = PlayFabCommandHelper.CreateClient(parseResult);
                if (await entityOptions.TryResolveAsync(parseResult, client, Console.Error, cancellationToken) is not (true, { } entity))
                {
                    return 1;
                }

                var (entityId, entityType) = (entity.Id, entity.Type);
                using var httpClient = BlobClientFactory?.Invoke() ?? new HttpClient();
                return await RunUploadAsync(
                    client, httpClient, entityId, entityType, filePath, remoteName, PlayFabCommandHelper.RecoveryOptions(parseResult),
                    Console.Error, cancellationToken);
            }
            catch (Exception ex) when (CommandErrorBoundary.IsExpected(ex))
            {
                ErrorWriter.WriteMessage($"Upload failed: {TerminalText.Message(ex.Message)}", Console.Error);
                return 1;
            }
        });

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [InitiateFileUploadsPath, FinalizeFileUploadsPath, AbortFileUploadsPath],
            Details:
                "Until the upload finishes, the game's own uploads to the entity's files fail. If the " +
                "upload fails or you press Ctrl+C, the CLI cancels it.",
            Examples:
            [
                new("Upload save.json to a player's files", "xbox playfab file upload --entity title_player_account/TITLEPLAYER123 --file save.json --playfab-title-id ABC123"),
                new("Upload save.json as slot1.json", "xbox playfab file upload --entity title_player_account/TITLEPLAYER123 --file save.json --name slot1.json --playfab-title-id ABC123"),
            ],
            Output: FileOperationOutput("what it uploaded"),
            Terminal: TerminalView.Rendered));
    }

    /// <summary>
    /// Executes the "file upload" logic against an already-constructed PlayFab
    /// client and a blob-transfer <see cref="HttpClient"/>. Extracted from the
    /// command action so the initiate/PUT/finalize/abort branches can be unit-tested
    /// with fake transports and a captured error stream. It takes no stdout: a
    /// file operation writes nothing there. <c>recoveryOptions</c> ends the follow-up
    /// commands a failure suggests, such as <c> --playfab-title-id ABC123</c>.
    /// </summary>
    internal static async Task<int> RunUploadAsync(
        PlayFabApiClient client,
        HttpClient blobClient,
        string entityId,
        string entityType,
        string filePath,
        string? remoteName,
        string recoveryOptions,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        // `-` is reserved for stdin, which isn't implemented yet. Without this, a local file named
        // `-` would be uploaded.
        if (filePath == "-")
        {
            ErrorWriter.WriteMessage(
                "Uploading from stdin with '--file -' isn't implemented yet. Pass a file path to --file.",
                stderr);
            return 1;
        }

        if (!File.Exists(filePath))
        {
            ErrorWriter.WriteMessage($"File not found: {filePath}", stderr);
            return 1;
        }

        var resolvedFilePath = Path.GetFullPath(filePath);
        WriteRows(stderr, StatusRow.Info("Source", resolvedFilePath));

        var fileName = remoteName ?? Path.GetFileName(resolvedFilePath);
        var entity = new EntityKey { Id = entityId, Type = entityType };

        // Step 1: Initiate the upload. From here until it's finalized, PlayFab holds it pending,
        // and a pending upload blocks every later upload to the entity's files.
        InitiateFileUploadsResponse initiateResponse;
        try
        {
            var initiateRequest = new InitiateFileUploadsRequest
            {
                Entity = entity,
                FileNames = new List<string> { fileName },
            };

            initiateResponse = await client.CallApiAsync<InitiateFileUploadsRequest, InitiateFileUploadsResponse>(
                InitiateFileUploadsPath, initiateRequest,
                cancellationToken: cancellationToken);
        }
        catch (PlayFabApiException ex)
        {
            ErrorWriter.Write(ex, stderr);

            // PlayFab may have started the upload, but without the profile version its response
            // carries, a cancel could also cancel an upload the game started afterwards.
            if (ex.Outcome is PlayFabCallOutcome.NoResponse or PlayFabCallOutcome.Inconclusive or PlayFabCallOutcome.Succeeded)
            {
                stderr.WriteLine(
                    $"PlayFab may have started the upload of '{fileName}', and the CLI can't tell which upload " +
                    $"to cancel, so it leaves it alone.{Environment.NewLine}" +
                    PendingUpload.LockedAdvice(recoveryOptions, entity, fileName));
            }

            return 1;
        }

        var pending = new PendingUpload(
            client, entity, fileName, initiateResponse.ProfileVersion, recoveryOptions, stderr);

        // Tracked from here, not from when a cancel starts: after Ctrl-C, System.CommandLine stops
        // waiting for the command after two seconds, which the transfer or finalize can outlast
        // before it gets to the cancel.
        return await ExitCleanup.Default.Track(TransferAndFinalizeAsync(
            blobClient, initiateResponse, pending, resolvedFilePath, stderr, cancellationToken));
    }

    /// <summary>
    /// Steps 2 and 3 of an upload PlayFab has started: sends the bytes and finalizes the upload,
    /// or cancels it if either fails. Returns the command's exit code.
    /// </summary>
    private static async Task<int> TransferAndFinalizeAsync(
        HttpClient blobClient,
        InitiateFileUploadsResponse initiateResponse,
        PendingUpload pending,
        string resolvedFilePath,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        // Step 2: Upload the file content via HTTP PUT (stream to avoid loading entire file in memory)
        try
        {
            if (initiateResponse.UploadDetails == null || initiateResponse.UploadDetails.Count == 0)
            {
                ErrorWriter.WriteMessage("No upload URL returned by PlayFab.", stderr);
                return await pending.AbortAsync(finalizeMayHaveApplied: false);
            }

            var uploadUrl = initiateResponse.UploadDetails[0].UploadUrl;
            if (string.IsNullOrEmpty(uploadUrl))
            {
                ErrorWriter.WriteMessage("Empty upload URL returned by PlayFab.", stderr);
                return await pending.AbortAsync(finalizeMayHaveApplied: false);
            }

            ValidateAzureBlobTransferUrl(uploadUrl, "upload");

            using var fileStream = new FileStream(resolvedFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 81920, useAsync: true);
            using var putContent = new StreamContent(fileStream);
            putContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");

            using var putResponse = await blobClient.PutAsync(uploadUrl, putContent, cancellationToken);
            TelemetryRecorder.RecordResponseStatus((int)putResponse.StatusCode);
            if (!putResponse.IsSuccessStatusCode)
            {
                var errorBody = await putResponse.Content.ReadAsStringAsync(cancellationToken);
                ErrorWriter.WriteMessage($"File upload failed with HTTP {(int)putResponse.StatusCode}: {errorBody}", stderr);
                return await pending.AbortAsync(finalizeMayHaveApplied: false);
            }
        }
        catch (Exception ex)
        {
            if (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                TelemetryRecorder.RecordError(TelemetryErrorTypes.Transport);
            }
            else
            {
                TelemetryRecorder.RecordError(ex);
            }

            ErrorWriter.WriteMessage(
                ex switch
                {
                    OperationCanceledException when cancellationToken.IsCancellationRequested => "Upload canceled.",
                    OperationCanceledException => "Upload failed: the file transfer timed out.",
                    _ => $"Upload failed: {NetworkErrors.Describe(ex)}",
                },
                stderr);
            return await pending.AbortAsync(finalizeMayHaveApplied: false);
        }

        // Step 3: Finalize the upload
        try
        {
            var finalizeRequest = new FinalizeFileUploadsRequest
            {
                Entity = pending.Entity,
                FileNames = new List<string> { pending.FileName },
                ProfileVersion = initiateResponse.ProfileVersion,
            };

            await pending.Client.CallApiAsync<FinalizeFileUploadsRequest, FinalizeFileUploadsResponse>(
                FinalizeFileUploadsPath, finalizeRequest,
                cancellationToken: cancellationToken);
        }
        catch (PlayFabApiException ex)
        {
            ErrorWriter.Write(ex, stderr);

            // PlayFab answered with success, so the upload is finalized and nothing is pending;
            // only its response was unusable.
            if (ex.Outcome == PlayFabCallOutcome.Succeeded)
            {
                return 1;
            }

            return await pending.AbortAsync(
                finalizeMayHaveApplied: ex.Outcome is PlayFabCallOutcome.NoResponse or PlayFabCallOutcome.Inconclusive);
        }
        catch (Exception ex)
        {
            ErrorWriter.WriteMessage($"Upload failed: {ex.Message}", stderr);
            return await pending.AbortAsync(finalizeMayHaveApplied: true);
        }

        WriteRows(
            stderr,
            StatusRow.Uploaded(pending.FileName, Bytes(new FileInfo(resolvedFilePath).Length)));
        return 0;
    }

    /// <summary>
    /// An upload PlayFab holds pending between <c>InitiateFileUploads</c> and
    /// <c>FinalizeFileUploads</c>, which a failed upload cancels so it doesn't block later uploads.
    /// </summary>
    private sealed record PendingUpload(
        PlayFabApiClient Client,
        EntityKey Entity,
        string FileName,
        double ProfileVersion,
        string RecoveryOptions,
        TextWriter Stderr)
    {
        /// <summary>
        /// Cancels the pending upload and reports the outcome, returning the command's exit code.
        /// </summary>
        /// <remarks>
        /// The cancel is sent with the profile version <c>InitiateFileUploads</c> returned, so
        /// PlayFab refuses it with <c>EntityProfileVersionMismatch</c> if anything has changed the
        /// entity's files since, including a finalize that applied. That makes it safe to send when
        /// the finalize's outcome is unknown: it can cancel only an upload that is still pending.
        /// It runs on its own timeout rather than the command's token, so it still runs after Ctrl-C.
        /// </remarks>
        /// <param name="finalizeMayHaveApplied">
        /// Whether <c>FinalizeFileUploads</c> was sent and its outcome is unknown.
        /// </param>
        public async Task<int> AbortAsync(bool finalizeMayHaveApplied)
        {
            Stderr.WriteLine($"Canceling the pending upload of '{FileName}' so it doesn't block later uploads to this entity's files...");

            using var timeout = new CancellationTokenSource(AbortTimeout);
            try
            {
                var request = new AbortFileUploadsRequest
                {
                    Entity = Entity,
                    FileNames = new List<string> { FileName },
                    ProfileVersion = ProfileVersion,
                };

                await Client.CallApiAsync<AbortFileUploadsRequest, AbortFileUploadsResponse>(
                    AbortFileUploadsPath, request, timeout.Token);

                WriteCanceled();
            }
            catch (PlayFabApiException ex) when (ex.Outcome == PlayFabCallOutcome.Succeeded)
            {
                // PlayFab answered with success, so the cancel applied; only its response was unusable.
                WriteCanceled();
            }
            // PlayFab answers FileNotFound, not NoEntityFileOperationPending, for a file that has
            // neither a pending upload nor a version on the profile.
            catch (PlayFabApiException ex) when (ex.ApiError is "NoEntityFileOperationPending" or "FileNotFound")
            {
                Stderr.WriteLine(finalizeMayHaveApplied
                    ? $"PlayFab has no pending upload of '{FileName}' to cancel, so nothing is locked, but the finalize may have applied. {CheckFinalizeAdvice()}"
                    : $"PlayFab has no pending upload of '{FileName}' to cancel, so nothing is locked.");
            }
            catch (PlayFabApiException ex) when (ex.ApiError == "EntityProfileVersionMismatch")
            {
                Stderr.WriteLine(finalizeMayHaveApplied
                    ? $"Didn't cancel the upload of '{FileName}', because the entity's files changed after it started, most likely because the finalize applied. {CheckFinalizeAdvice()}{Environment.NewLine}{LockedAdvice()}"
                    : $"Couldn't cancel the pending upload of '{FileName}', because the entity's files changed after it started, so the CLI left them alone.{Environment.NewLine}{LockedAdvice()}");
            }
            catch (Exception ex)
            {
                var reason = timeout.IsCancellationRequested
                    ? $"PlayFab didn't answer within {AbortTimeout.TotalSeconds:0} seconds"
                    : ex.Message;

                // Without an answer, or with a server error, the cancel may still have applied.
                var lead = ex is PlayFabApiException { Outcome: PlayFabCallOutcome.NoResponse or PlayFabCallOutcome.Inconclusive }
                    ? $"Couldn't tell whether the pending upload of '{FileName}' was canceled: {reason}"
                    : $"Couldn't cancel the pending upload of '{FileName}': {reason}";
                Stderr.WriteLine(finalizeMayHaveApplied
                    ? $"{lead}{Environment.NewLine}The finalize may have applied. {CheckFinalizeAdvice()}{Environment.NewLine}{LockedAdvice()}"
                    : $"{lead}{Environment.NewLine}{LockedAdvice()}");
            }

            return 1;
        }

        private void WriteCanceled() =>
            Stderr.WriteLine($"Canceled the pending upload of '{FileName}'. The entity's files are unchanged.");

        private string CheckFinalizeAdvice() =>
            $"To check whether '{FileName}' changed, run:" +
            $"{Environment.NewLine}  {CliIdentity.CommandName} playfab file list " +
            $"--entity {ShellQuoting.Quote($"{Entity.Type}/{Entity.Id}")}{RecoveryOptions}";

        private string LockedAdvice() => LockedAdvice(RecoveryOptions, Entity, FileName);

        /// <summary>
        /// Says a pending upload of <paramref name="fileName"/> blocks later uploads, and prints the
        /// command that cancels it.
        /// </summary>
        /// <remarks>
        /// The body goes through stdin rather than <c>--body</c>: Windows PowerShell 5.1, and
        /// PowerShell before 7.3, drop the double quotes inside an argument passed to a native
        /// program, but not inside one piped to it. The body holds only the entity and file name
        /// from the command line, so printing it can't put a secret in a log.
        /// </remarks>
        internal static string LockedAdvice(string recoveryOptions, EntityKey entity, string fileName)
        {
            var body = JsonSerializer.Serialize(
                new AbortFileUploadsRequest { Entity = entity, FileNames = new List<string> { fileName } },
                RequestOptions);

            return
                $"If the upload is still pending, it blocks later uploads to this entity's files, including the game's own, " +
                $"which fail with EntityFileOperationPending. If they do, cancel it with:{Environment.NewLine}" +
                $"  {ShellQuoting.PrintLine(body)} | {CliIdentity.CommandName} playfab api {AbortFileUploadsPath} --body-file -{recoveryOptions}";
        }
    }

    private static Command CreateDeleteCommand()
    {
        var namesArgument = new Argument<string[]>("names")
        {
            Description = "Names of the files to delete.",
            Arity = ArgumentArity.OneOrMore,
        };

        var command = new Command("delete", "Delete one or more of an entity's files")
        {
            namesArgument,
        };
        var entityOptions = EntityOptions.AddTo(command, "The entity whose files to delete", EntityRequirement.Required);

        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            // /File/DeleteFiles is a destructive operation. Resolve the entity first, so the
            // confirmation names whose files go, then pass confirmedDestructive so the client's
            // fail-closed guard allows it.
            return await entityOptions.WithClientAsync(parseResult, cancellationToken, async (client, entity, output, _, stderr, cancellationToken) =>
            {
                var confirmedDestructive = await Program.ConfirmDestructiveOperationAsync(
                    parseResult,
                    DeleteFilesPath,
                    [
                        ("Entity", $"{entity!.Value.Type} {entity.Value.Id}"),
                        ("Files", string.Join(" · ", parseResult.GetValue(namesArgument)!)),
                    ],
                    cancellationToken);
                if (!confirmedDestructive)
                {
                    return 1;
                }

                return await RunDeleteAsync(
                    client,
                    entity!.Value.Id,
                    entity.Value.Type,
                    parseResult.GetValue(namesArgument)!,
                    confirmedDestructive, stderr,
                    cancellationToken);
            });
        });

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [DeleteFilesPath],
            Details: "With --entity title, or a --player other than title/<id>, pass --playfab-title-id on the command line.",
            Examples:
            [
                new("Delete a player's save.json", "xbox playfab file delete save.json --entity title_player_account/TITLEPLAYER123 --playfab-title-id ABC123 --confirm"),
                new("Delete the title's own save.json", "xbox playfab file delete save.json --entity title --playfab-title-id ABC123 --confirm"),
                new("Delete the save.json of the player with a Steam ID", "xbox playfab file delete save.json --player steam/76561190000000001 --playfab-title-id ABC123 --confirm"),
            ],
            Output: FileOperationOutput("which files it deleted"),
            Terminal: TerminalView.Rendered));
    }

    /// <summary>
    /// Executes the "file delete" logic against an already-constructed client.
    /// The destructive-confirmation decision is resolved by the caller and
    /// passed in as <paramref name="confirmedDestructive"/>, so this method's
    /// branches can be unit-tested without the interactive prompt. It takes no
    /// stdout: a file operation writes nothing there.
    /// </summary>
    internal static async Task<int> RunDeleteAsync(
        PlayFabApiClient client,
        string entityId,
        string entityType,
        string[] names,
        bool confirmedDestructive,
        TextWriter stderr,
        CancellationToken cancellationToken)
    {
        if (!confirmedDestructive)
        {
            return 1;
        }

        var (apiPath, request) = BuildDeleteCall(entityId, entityType, names);
        var jsonBody = JsonSerializer.Serialize(request, RequestOptions);

        try
        {
            await client.CallApiAsync(apiPath, jsonBody, confirmedDestructive: true, cancellationToken: cancellationToken);

            ResultWriter.SetApart(stderr);
            WriteRows(
                stderr,
                StatusRow.Outcome(
                    "Deleted",
                    Line.Join(names.Select(name => (Line?)Line.Plain(name))),
                    TerminalValues.Count(names.Length, "file")));
            return 0;
        }
        catch (PlayFabApiException ex)
        {
            ErrorWriter.Write(ex, stderr);
            return 1;
        }
    }

    /// <summary>
    /// Extracts just the file metadata entries from the raw GetFiles response.
    /// The Metadata field is a dictionary keyed by file name.
    /// </summary>
    /// <summary>
    /// Projects the <c>Metadata</c> map out of a <c>GetFiles</c> response.
    /// </summary>
    /// <remarks>
    /// A response that will not parse is a failed request, not a result: returning the raw body
    /// here wrote it to stdout and reported success, which breaks the rule that a failure emits no
    /// success-shaped stdout. Letting it throw routes it to the caller's error path — the same
    /// place the table branch already lands for the identical response.
    /// </remarks>
    private static string FormatFileMetadata(string rawResponse, bool compact)
    {
        using var doc = ParseFileMetadataResponse(rawResponse);
        {
            var dataElement = GetDataElement(doc.RootElement);

            if (dataElement.TryGetProperty("Metadata", out var metadata))
            {
                var options = compact
                    ? new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }
                    : OutputOptions;
                return JsonSerializer.Serialize(metadata, options);
            }

            return "{}";
        }
    }

    private static string FormatFileMetadataTable(string rawResponse, TableView view)
    {
        using var doc = ParseFileMetadataResponse(rawResponse);
        var dataElement = GetDataElement(doc.RootElement);

        // GetFiles may omit Metadata instead of returning an empty object. The JSON path has long
        // treated that as an empty result; table output should do the same rather than surfacing a
        // missing-collection error for a valid empty response.
        if (dataElement.ValueKind == JsonValueKind.Object
            && !dataElement.TryGetProperty("Metadata", out _))
        {
            return TableFormatter.EmptyNotice;
        }

        return Program.FormatTableOutput(rawResponse, view);
    }

    // GetFiles may omit Metadata for an entity with no files, which the list shows as empty.
    private static void WriteFileMetadataTerminal(string rawResponse, Output.OutputOptions output, TextWriter stdout, TextWriter stderr)
    {
        using var doc = ParseFileMetadataResponse(rawResponse);
        var dataElement = GetDataElement(doc.RootElement);
        var response = dataElement.ValueKind == JsonValueKind.Object && !dataElement.TryGetProperty("Metadata", out _)
            ? """{"data":{"Metadata":{}}}"""
            : rawResponse;
        ResultWriter.Write(response, output, stdout, stderr);
    }

    /// <summary>A file operation's report on stderr, as rows of the steps grid.</summary>
    private static void WriteRows(TextWriter stderr, params StatusRow[] rows) =>
        ResultWriter.WriteTerminal(new StatusGrid(rows, GridLayout.Steps).ToRenderable(ResultWriter.Unicode(stderr)), stderr);

    /// <summary>A size in bytes, as in <c>2,048 bytes</c>.</summary>
    private static string Bytes(long count) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{count:N0} {(count == 1 ? "byte" : "bytes")}");

    private static JsonDocument ParseFileMetadataResponse(string rawResponse)
    {
        try
        {
            return JsonDocument.Parse(rawResponse);
        }
        catch (Exception exception) when (exception is JsonException or ArgumentException)
        {
            throw new InvalidDataException(
                "The file list response was not valid JSON, so it cannot be shown. Re-run with --verbose to see the request.",
                exception);
        }
    }

    private static JsonElement GetDataElement(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data)
            ? data
            : root;
}
