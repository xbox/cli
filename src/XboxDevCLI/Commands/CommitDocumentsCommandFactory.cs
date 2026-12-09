// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Parsing;
using System.Globalization;
using System.Text.Json;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Presentation;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

internal static class CommitDocumentsCommandFactory
{
    public static Command Create(TerminalPrompt? terminalPrompt = null)
    {
        var defaultPrompt = terminalPrompt ?? TerminalPrompt.Default;
        var sellerOption = new XdtsSellerOption();
        var scope = new XboxLiveConfigurationScope("Case-sensitive sandbox ID.", account: true);
        var filesOption = new Option<string[]>("--file")
        {
            Description =
                "File to save, or a quoted pattern such as \"xbox-config/*.xml\". Repeat for more. Each file's " +
                "name is its document name.",
            Required = true,
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = false,
        };
        filesOption.Validators.Add(result =>
        {
            // Collection arity applies across occurrences, not to each repeated option.
            if (result.Tokens.Count != result.IdentifierTokenCount ||
                result.Tokens.Any(token => string.IsNullOrWhiteSpace(token.Value)))
            {
                result.AddError("Each --file requires one non-empty path or glob pattern.");
            }
        });
        var validateOnlyOption = new Option<bool>("--validate-only")
        {
            Description = "Validate without saving.",
        };
        var eTagOption = new Option<string?>("--etag")
        {
            Description = "ETag the draft must still have. Default: the ETag file config download saved.",
        };
        var forceOption = new Option<bool>("--force")
        {
            Description = "Save over changes made to the draft since that ETag.",
        };
        var messageOption = new Option<string?>("--message")
        {
            Description = "Save message.",
        };
        var allowSharedOption = XboxLiveConfigurationTarget.CreateAllowSharedConfigurationOption();

        var command = new Command(
            "save",
            "Validate or save XBOX services configuration documents to the draft");
        command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.RemoteMutation,
            Details: "Players and test accounts see the draft only after xbox xbl config publish.",
            Output:
                "Whether the documents were saved, or with --validate-only validated, the configuration, and the " +
                "ETag file a save updates. --output json writes result, what XBOX services returned; etagFile; " +
                "and files. Validation messages go to stderr.",
            Examples:
            [
                new("Check that edited documents would save", "xbox xbl config save --title-id 1234ABCD --sandbox-id XDKS.1 --file \"xbox-config/*.xml\" --validate-only"),
                new("Save two documents to a sandbox's draft", "xbox xbl config save --title-id 1234ABCD --sandbox-id XDKS.1 --file xbox-config/achievements2017.xml --file xbox-config/localization.xml"),
                new("Save to the seller account's draft, with a message", "xbox xbl config save --scope account --seller-id 1234567 --file \"xbox-config-account/*.xml\" --message \"Update account configuration\""),
            ],
            ExitCodes:
            [
                new(0, "Saved or validated, or nothing differed from the draft."),
                new(1, "Not saved: XBOX services rejected the documents, or nothing was sent."),
                new(3, "Sent, but the outcome is unknown. stderr gives a command to check it."),
            ],
            Terminal: TerminalView.Rendered,
            Table: XboxPartnerCommandSupport.DocumentCommitTableView));
        sellerOption.AddTo(command);
        scope.AddTo(command);
        command.Options.Add(filesOption);
        command.Options.Add(validateOnlyOption);
        command.Options.Add(eTagOption);
        command.Options.Add(forceOption);
        command.Options.Add(messageOption);
        command.Options.Add(allowSharedOption);
        command.Validators.Add(result =>
        {
            if (scope.GetSandboxToken(result) is { } sandbox && !IsValidSandbox(sandbox))
            {
                result.AddError("--sandbox-id can't contain path characters or name a reserved file.");
            }

            if (scope.GetScope(result) == XboxLiveScope.Account &&
                result.GetResult(allowSharedOption) is { Implicit: false })
            {
                result.AddError(
                    $"{XboxLiveConfigurationTarget.AllowSharedConfigurationOptionName} cannot be used with --scope account.");
            }
        });
        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            var output = OutputOptions.From(parseResult);
            var verbose = parseResult.GetValue(Program.VerboseOption);
            try
            {
                var configuration = Program.GetConfiguration(parseResult);
                using var client = Program.XboxPartnerClientFactory is null
                    ? new XboxPartnerClient(
                        configuration,
                        authenticationService: Program.GetAuthentication(parseResult))
                    : Program.XboxPartnerClientFactory(configuration);
                _ = XboxPartnerCommandSupport.ResolveBaseUrl(configuration);
                long? sellerId = sellerOption.GetSellerId(parseResult);
                var selected = await scope.SelectAsync(parseResult, sellerId);
                Program.WriteVerbose(verbose, () =>
                    $"{(parseResult.GetValue(validateOnlyOption) ? "Validate" : "Save")} documents for {selected.Describe()}");
                return await RunAsync(
                    client,
                    selected.SellerId,
                    selected.Scope == XboxLiveScope.Account ? "account" : "sandbox",
                    selected.Scid,
                    selected.DraftSandbox,
                    parseResult.GetValue(filesOption) ?? [],
                    parseResult.GetValue(validateOnlyOption),
                    parseResult.GetValue(forceOption),
                    parseResult.GetValue(eTagOption),
                    parseResult.GetValue(messageOption),
                    output,
                    Console.Out,
                    Console.Error,
                    cancellationToken,
                    selected?.TitleId,
                    parseResult.GetValue(allowSharedOption),
                    defaultPrompt,
                    RecoveryCommandArguments.Suffix(parseResult)).ConfigureAwait(false);
            }
            catch (XboxPartnerApiException ex)
            {
                XboxPartnerCommandSupport.WriteProblem(
                    XboxPartnerCommandErrorFormatter.Format(ex, compact: true), Console.Error);
                return 1;
            }
            catch (XboxPartnerResponseException ex)
            {
                return XboxPartnerCommandSupport.WriteLocalError(ex, ex.CorrelationId);
            }
            catch (Exception ex) when (!XboxPartnerCommandSupport.IsCallerCancellation(ex, cancellationToken))
            {
                XboxPartnerCommandSupport.WriteError(
                    $"Request failed: {ex.Message}", XboxPartnerCommandSupport.CorrelationIdOf(ex));
                return 1;
            }
        });

        return command;
    }

    internal static async Task<int> RunAsync(
        XboxPartnerClient client,
        long? sellerId,
        string documentType,
        Guid? scid,
        string? sandbox,
        IReadOnlyList<string> filePatterns,
        bool validateOnly,
        bool force,
        string? eTag,
        string? message,
        OutputOptions output,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken,
        string? titleId = null,
        bool allowSharedConfiguration = false,
        TerminalPrompt? sharedConfirmation = null,
        string recoveryOptions = "")
    {
        bool compact = output.IsCompact;
        TableView? tableView = output.TableView;
        string[] files = [];
        try
        {
            string normalizedDocumentType = documentType.Trim().ToLowerInvariant();
            string? normalizedSandbox = NormalizeOptional(sandbox);
            XboxLiveScope scope = XboxLiveConfigurationScope.ScopeOf(normalizedDocumentType, normalizedSandbox);
            files = ResolveFiles(filePatterns);
            IReadOnlyList<XboxDocumentUpload> documents = await ReadDocumentsAsync(
                files,
                cancellationToken).ConfigureAwait(false);
            string eTagPath = GetEtagPath(
                files[0],
                scope,
                normalizedSandbox);
            ValidateEtagDestination(eTagPath);
            string? resolvedEtag = force
                ? null
                : NormalizeOptional(eTag) ?? await ReadSavedEtagAsync(
                    eTagPath,
                    cancellationToken).ConfigureAwait(false);
            var request = new XboxLiveCommitDocumentsRequest(
                normalizedDocumentType,
                scid,
                normalizedSandbox,
                validateOnly,
                force,
                resolvedEtag,
                NormalizeOptional(message),
                documents,
                titleId,
                allowSharedConfiguration);
            (XboxLiveCommitResponse? result, StatusRow? targetField, int exitCode) = await CommitAsync(
                client, sellerId, request, output, stderr, sharedConfirmation,
                StatusRow.Warning("Save", "Outcome unknown", "It is unknown whether the documents were saved"),
                resolved => FormatDownloadCheck(documentType, scid, sandbox, sellerId, titleId, resolved, recoveryOptions),
                cancellationToken).ConfigureAwait(false);
            if (result is null)
            {
                return exitCode;
            }

            IReadOnlyList<XboxLiveValidationMessage> validationMessages =
                XboxLiveValidationMessages.Read(result.ValidationInfo);
            bool failed = IsValidationFailure(result, validateOnly, validationMessages);
            string? responseEtag = NormalizeOptional(result.ETag);
            string? savedEtagPath = null;

            // A refused commit leaves the saved ETag alone, so the retry checks the same version.
            // Once a save is accepted, Ctrl+C no longer stops the command: the small ETag write
            // finishes and the result is written, so the next save doesn't fail on a stale ETag.
            if (!failed && !string.IsNullOrWhiteSpace(responseEtag))
            {
                savedEtagPath = await SaveEtagAsync(
                    eTagPath,
                    responseEtag,
                    validateOnly ? cancellationToken : CancellationToken.None).ConfigureAwait(false);
            }

            string json = JsonSerializer.Serialize(
                new
                {
                    result,
                    etagFile = savedEtagPath,
                    files,
                },
                compact ? CompactJsonOptions : PrettyJsonOptions);
            if (output.IsTerminal)
            {
                ResultWriter.WriteAfterSteps(
                    json,
                    output,
                    () => XboxLiveTerminalViews.Saved(
                        scope,
                        scope == XboxLiveScope.Sandbox ? normalizedSandbox : null,
                        validateOnly,
                        failed,
                        !validateOnly && result.Committed == true,
                        files.Length,
                        savedEtagPath,
                        targetField),
                    stdout,
                    stderr,
                    envelope: false);
            }
            else
            {
                stdout.WriteLine(tableView is not null
                    ? XboxPartnerTableFormatter.FormatRows(
                        tableView,
                        [
                            [
                                XboxLiveConfigurationScopes.Name(scope),
                                scope == XboxLiveScope.Sandbox ? normalizedSandbox ?? "" : "",
                                validateOnly.ToString(),
                                result.CanCommit?.ToString() ?? "",
                                result.Committed?.ToString() ?? "",
                                files.Length.ToString(
                                    System.Globalization.CultureInfo.InvariantCulture),
                                savedEtagPath ?? "",
                            ],
                        ])
                    : json);
            }

            if (!failed)
            {
                if (!validateOnly && result.Committed == true)
                {
                    ChangeSteps.WriteNext(
                        new StepLog(TerminalStream.For(stderr)),
                        DescribeSaved(recoveryOptions, sellerId, scid, normalizedSandbox, titleId));
                }

                return 0;
            }

            WriteValidationFailure(validationMessages, validateOnly, stderr);
            return 1;
        }
        catch (OperationCanceledException) when (!validateOnly && cancellationToken.IsCancellationRequested)
        {
            // CommitAsync reports a cancellation after the request was sent, so this one came before it.
            new StepLog(TerminalStream.For(stderr)).Note("Canceled before the request was sent, so no documents were saved.");
            return 1;
        }
        catch (XboxPartnerApiException ex)
        {
            XboxPartnerCommandSupport.WriteProblem(XboxPartnerCommandErrorFormatter.Format(
                ex,
                compact: true,
                CreateInvalidDocumentNameGuidance(ex, files)), stderr);
            return 1;
        }
        catch (XboxPartnerResponseException ex)
        {
            XboxPartnerCommandSupport.WriteError($"Request failed: {ex.Message}", ex.CorrelationId, stderr);
            return 1;
        }
        catch (Exception ex) when (!XboxPartnerCommandSupport.IsCallerCancellation(ex, cancellationToken))
        {
            XboxPartnerCommandSupport.WriteError(
                $"Request failed: {ex.Message}", XboxPartnerCommandSupport.CorrelationIdOf(ex), stderr);
            return 1;
        }
    }

    /// <summary>
    /// Saves documents with a progress line, and saves them again, allowing shared configuration, when XBOX
    /// services refuse because other titles share the configuration and the user confirms. A failure after the
    /// request was sent leaves the outcome unknown: it's written with <paramref name="unknown"/> and the read-only
    /// command <paramref name="check"/> returns for the configuration the save used.
    /// </summary>
    /// <returns>
    /// What XBOX services answered and, in the terminal format, the configuration the save used, as a row for its
    /// result. Without an answer, the exit code: 1 when the user didn't confirm, or 3 when the outcome is unknown.
    /// </returns>
    internal static async Task<(XboxLiveCommitResponse? Answer, StatusRow? Target, int ExitCode)> CommitAsync(
        XboxPartnerClient client,
        long? sellerId,
        XboxLiveCommitDocumentsRequest request,
        OutputOptions output,
        TextWriter stderr,
        TerminalPrompt? sharedConfirmation,
        StatusRow unknown,
        Func<XboxLiveResolvedConfigurationTarget?, string> check,
        CancellationToken cancellationToken)
    {
        var sent = false;
        string? sentCorrelationId = null;
        XboxLiveResolvedConfigurationTarget? resolved = null;
        StatusRow? targetField = null;
        try
        {
            // A refused first send saved nothing.
            var answer = await XboxLiveConfigurationTarget.SendConfirmingSharedConfigurationAsync(
                request.AllowSharedConfiguration, allow => SendAsync(request with { AllowSharedConfiguration = allow }),
                request.ValidateOnly, sharedConfirmation, stderr, cancellationToken, onRefused: () => sent = false)
                .ConfigureAwait(false);
            return (answer, targetField, answer is null ? 1 : 0);
        }
        catch (Exception ex) when (!request.ValidateOnly && sent && XboxPartnerCommandSupport.IsUncertainSubmission(ex))
        {
            XboxPartnerCommandSupport.WriteUncertainCause(ex, stderr, cancellationToken, sentCorrelationId);
            var log = new StepLog(TerminalStream.For(stderr));
            log.Write(unknown);
            log.Note($"Don't resubmit them. Check with: {check(resolved)}");
            return (null, null, XboxPartnerCommandSupport.OutcomeUnknownExitCode);
        }

        async Task<XboxLiveCommitResponse> SendAsync(XboxLiveCommitDocumentsRequest body)
        {
            resolved = null;
            var answered = false;
            try
            {
                using (RequestProgress.Start(DescribeCommit(body), stderr))
                {
                    var answer = await client.CommitXboxLiveDocumentsAsync(
                        sellerId, body, cancellationToken,
                        target => resolved = target,
                        onSending: correlationId =>
                        {
                            sent = true;
                            sentCorrelationId = correlationId;
                        })
                        .ConfigureAwait(false);
                    answered = true;
                    return answer.Value;
                }
            }
            finally
            {
                // In the terminal format, the configuration a save used is part of its result.
                if (resolved is not null && answered && output.IsTerminal)
                {
                    targetField = XboxLiveConfigurationTarget.Row(resolved, sellerId);
                }
                else if (resolved is not null)
                {
                    XboxLiveConfigurationTarget.WriteResolved(resolved, sellerId, stderr);
                }
            }
        }
    }

    /// <summary>
    /// What to run after a save: the command that publishes the documents, or, for a draft that isn't published on
    /// its own, the command that shows them. <paramref name="recoveryOptions"/> holds the caller's sign-in and profile
    /// options, so the command acts as the same account and seller. The command names the title the way the save
    /// did: by <paramref name="scid"/>, or else by <paramref name="titleId"/>.
    /// </summary>
    internal static ChangeSteps.NextStep DescribeSaved(string recoveryOptions, long? sellerId, Guid? scid, string? sandbox, string? titleId = null)
    {
        string seller = sellerId is { } id
            ? FormattableString.Invariant($" --seller-id {id}")
            : string.Empty;
        string target = scid is { } value ? $"--scid {value:D}" : $"--title-id {titleId}";
        if (sandbox is null)
        {
            return new($"{CliIdentity.CommandName} xbl config publish --scope account{seller}{recoveryOptions}");
        }

        if (string.Equals(sandbox, XboxLiveConfigurationScope.TitleDraftSandbox, StringComparison.OrdinalIgnoreCase))
        {
            return new(
                $"{CliIdentity.CommandName} xbl config status --scope title {target}{seller}{recoveryOptions}",
                "It shows where each document goes live. dataplatformconfig, titlepriv, and nsal go live with each "
                    + "sandbox's own publish, so check them with --sandbox-id <sandbox>.");
        }

        if (XboxLiveConfigurationScopes.IsTitleSandbox(sandbox))
        {
            return new(
                FormatDownloadCheck("sandbox", scid, sandbox, sellerId, titleId, recoveryOptions: recoveryOptions),
                $"A publish to HIDDEN takes the title-wide draft in ALL, not {sandbox.ToUpperInvariant()}'s own.");
        }

        return new($"{CliIdentity.CommandName} xbl config publish {target} --sandbox-id {ShellQuoting.Quote(sandbox)}{seller}{recoveryOptions}");
    }

    /// <summary>
    /// The read-only command that shows whether an interrupted save landed: the latest working
    /// documents, which a saved set replaces.
    /// </summary>
    internal static string FormatDownloadCheck(
        string documentType, Guid? scid, string? sandbox, long? sellerId = null,
        string? titleId = null, XboxLiveResolvedConfigurationTarget? resolved = null,
        string recoveryOptions = "")
    {
        string prefix = CliIdentity.CommandName;
        XboxLiveScope scope = XboxLiveConfigurationScope.ScopeOf(documentType, sandbox);
        if (scope == XboxLiveScope.Account)
        {
            long? seller = resolved?.SellerId ?? sellerId;
            return $"{prefix} xbl config download --scope account " +
                (seller is { } s ? $"--seller-id {s.ToString(CultureInfo.InvariantCulture)} " : "") +
                "--view draft --dest <directory>" + recoveryOptions;
        }

        return $"{prefix} xbl config download " +
            XboxPartnerCommandSupport.FormatConfigurationTarget(resolved, scid, titleId, sellerId) +
            (scope == XboxLiveScope.Title
                ? " --scope title"
                : $" --sandbox-id {ShellQuoting.Quote(sandbox?.Trim() ?? "")}") +
            " --view draft --dest <directory>" + recoveryOptions;
    }

    internal static string DescribeCommit(XboxLiveCommitDocumentsRequest request)
    {
        int count = request.Documents.Count;
        XboxLiveScope scope = XboxLiveConfigurationScope.ScopeOf(request.DocumentType, request.Sandbox);
        string kind = scope switch
        {
            XboxLiveScope.Account => "account ",
            XboxLiveScope.Title => "title-wide ",
            _ => "",
        };
        string documents = FormattableString.Invariant(
            $"{count} {kind}{(count == 1 ? "document" : "documents")}");
        return (request.ValidateOnly, scope == XboxLiveScope.Sandbox) switch
        {
            (true, false) => $"Validating {documents}",
            (true, true) => $"Validating {documents} for {request.Sandbox}",
            (false, false) => $"Saving {documents}",
            (false, true) => $"Saving {documents} to {request.Sandbox}",
        };
    }

    private static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        WriteIndented = true,
    };

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        WriteIndented = false,
    };

    internal static string[] ResolveFiles(IReadOnlyList<string> patterns)
    {
        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string patternValue in patterns)
        {
            string pattern = patternValue?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(pattern))
            {
                throw new ArgumentException(
                    "--file values must not be empty.",
                    nameof(patterns));
            }

            IEnumerable<string> matches;
            if (File.Exists(pattern))
            {
                matches = [Path.GetFullPath(pattern)];
            }
            else
            {
                string? directory = Path.GetDirectoryName(pattern);
                string root = Path.GetFullPath(
                    string.IsNullOrWhiteSpace(directory)
                        ? Directory.GetCurrentDirectory()
                        : directory);
                if (!Directory.Exists(root))
                {
                    throw new DirectoryNotFoundException(
                        $"Document directory does not exist: {root}");
                }

                string searchPattern = Path.GetFileName(pattern);
                matches = Directory.GetFiles(root, searchPattern, SearchOption.TopDirectoryOnly);
            }

            string[] orderedMatches =
            [
                .. matches.OrderBy(
                    static path => path,
                    StringComparer.OrdinalIgnoreCase),
            ];
            if (orderedMatches.Length == 0)
            {
                throw new FileNotFoundException(
                    $"No files matched --file value '{patternValue}'. " +
                    "Check the path or pattern, or remove it.");
            }

            foreach (string match in orderedMatches)
            {
                string fullPath = Path.GetFullPath(match);
                if (seen.Add(fullPath))
                {
                    files.Add(fullPath);
                }
            }
        }

        if (files.Count == 0)
        {
            throw new FileNotFoundException("There are no files selected to save.");
        }

        return files.ToArray();
    }

    /// <summary>
    /// Whether XBOX services didn't validate or commit the documents. Documents that match the latest ones
    /// aren't a failure.
    /// </summary>
    internal static bool IsValidationFailure(
        XboxLiveCommitResponse result,
        bool validateOnly,
        IReadOnlyList<XboxLiveValidationMessage> messages)
    {
        bool succeeded = validateOnly ? result.CanCommit == true : result.Committed == true;
        return !succeeded && !XboxLiveValidationMessages.IsUnchanged(messages);
    }

    /// <summary>Writes the validation messages to stderr after XBOX services refused the documents.</summary>
    internal static void WriteValidationFailure(
        IReadOnlyList<XboxLiveValidationMessage> messages,
        bool validateOnly,
        TextWriter stderr)
    {
        string summary = validateOnly
            ? "XBOX services can't save these documents"
            : "XBOX services didn't save these documents";
        XboxLiveValidationMessage[] shown = [.. messages.Where(static message => message.HasText)];
        var log = new StepLog(TerminalStream.For(stderr));
        log.Write(StatusRow.Failed("Validation", "Rejected", summary));
        foreach (XboxLiveValidationMessage message in shown)
        {
            log.Note(XboxLiveValidationMessages.Format(message));
        }
    }

    internal static async Task<IReadOnlyList<XboxDocumentUpload>> ReadDocumentsAsync(
        IReadOnlyList<string> files,
        CancellationToken cancellationToken)
    {
        long totalBytes = 0;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var documents = new List<XboxDocumentUpload>(files.Count);
        foreach (string file in files)
        {
            EnsureRegularFile(file, "Document");
            string name = Path.GetFileName(file);
            ValidateDocumentFileName(name);
            if (!names.Add(name))
            {
                throw new InvalidOperationException(
                    $"Multiple selected files have the document name '{name}'.");
            }

            long fileLength = new FileInfo(file).Length;
            if (fileLength > XboxUploadPolicy.MaxDocumentContentBytes - totalBytes)
            {
                throw new InvalidOperationException(
                    "The total document content cannot exceed 50 MiB.");
            }

            byte[] content = await File.ReadAllBytesAsync(file, cancellationToken)
                .ConfigureAwait(false);
            totalBytes += content.LongLength;
            if (totalBytes > XboxUploadPolicy.MaxDocumentContentBytes)
            {
                throw new InvalidOperationException(
                    "The total document content cannot exceed 50 MiB.");
            }

            documents.Add(new XboxDocumentUpload(name, content));
        }

        return documents;
    }

    internal static void ValidateDocumentFileName(string name)
    {
        if (LocalFileNameValidator.IsInvalid(name, enforceWindowsRules: true))
        {
            throw new InvalidDataException(
                $"Document file name is not supported: '{name}'.");
        }
    }

    private static string? CreateInvalidDocumentNameGuidance(
        XboxPartnerApiException exception,
        IReadOnlyList<string> files)
    {
        if (!exception.ResponseBody.Contains(
                "Invalid Document Name",
                StringComparison.OrdinalIgnoreCase) ||
            files.Count == 0)
        {
            return null;
        }

        string[] names = files
            .Select(static file => Path.GetFileName(file) ?? string.Empty)
            .Where(static name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (names.Length == 1)
        {
            return $"The selected document name '{names[0]}' was rejected. " +
                "Check the selected file name, or select a different document " +
                "with --file <path>.";
        }

        const int displayedNameLimit = 10;
        string selectedNames = string.Join(
            ", ",
            names.Take(displayedNameLimit).Select(static name => $"'{name}'"));
        if (names.Length > displayedNameLimit)
        {
            selectedNames +=
                $" (and {names.Length - displayedNameLimit} more)";
        }

        return "The error did not identify which selected document name was invalid. " +
            $"Selected names: {selectedNames}. Run again with --validate-only and one " +
            "--file <path> value at a time to identify the offending file, then rename it " +
            "or exclude it from --file.";
    }

    private static async Task<string?> ReadSavedEtagAsync(
        string path,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        EnsureRegularFile(path, "ETag");
        return NormalizeOptional(await File.ReadAllTextAsync(path, cancellationToken)
            .ConfigureAwait(false));
    }

    private static async Task<string> SaveEtagAsync(
        string path,
        string eTag,
        CancellationToken cancellationToken)
    {
        string temporaryPath = Path.Combine(
            Path.GetDirectoryName(path)!,
            $".xboxdevcli-etag-{Guid.NewGuid():N}");
        FileAttributes? originalAttributes = null;
        try
        {
            await File.WriteAllTextAsync(temporaryPath, eTag, cancellationToken)
                .ConfigureAwait(false);
            if (File.Exists(path))
            {
                originalAttributes = File.GetAttributes(path);
                File.SetAttributes(path, originalAttributes.Value & ~FileAttributes.Hidden);
            }

            File.Move(temporaryPath, path, overwrite: true);
            if (OperatingSystem.IsWindows())
            {
                File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.Hidden);
            }
        }
        catch
        {
            if (originalAttributes.HasValue && File.Exists(path))
            {
                File.SetAttributes(path, originalAttributes.Value);
            }

            throw;
        }
        finally
        {
            File.Delete(temporaryPath);
        }

        return path;
    }

    private static string GetEtagPath(
        string firstFile,
        XboxLiveScope scope,
        string? sandbox)
    {
        string fileName = XboxLiveConfigurationScope.EtagFileName(scope, sandbox);
        if (LocalFileNameValidator.IsInvalid(
                fileName,
                enforceWindowsRules: OperatingSystem.IsWindows()))
        {
            throw new InvalidDataException(
                $"The sandbox cannot be used as a local ETag file name: '{fileName}'.");
        }

        return Path.Combine(Path.GetDirectoryName(firstFile)!, fileName);
    }

    private static void ValidateEtagDestination(string path)
    {
        if (Directory.Exists(path))
        {
            throw new IOException("The ETag path is an existing directory.");
        }

        if (File.Exists(path))
        {
            EnsureRegularFile(path, "ETag");
        }
    }

    private static string? NormalizeOptional(string? value)
    {
        string? normalized = value?.Trim();
        return string.IsNullOrWhiteSpace(normalized) ? null : normalized;
    }

    private static void EnsureRegularFile(string path, string description)
    {
        // These checks prevent accidental reparse-point use. A concurrent local process
        // replacing a path after validation is outside the CLI threat model.
        FileAttributes attributes = File.GetAttributes(path);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
        {
            throw new IOException($"{description} path must be a regular file: {path}");
        }
    }

    private static bool IsValidSandbox(string? sandbox)
    {
        string value = sandbox?.Trim() ?? string.Empty;
        return !string.IsNullOrWhiteSpace(value) &&
            !value.Any(char.IsWhiteSpace) &&
            value.IndexOfAny(['/', '\\', ':', '\0']) < 0 &&
            value is not "." and not ".." &&
            !LocalFileNameValidator.IsInvalid(
                $"{value}.etag",
                enforceWindowsRules: OperatingSystem.IsWindows());
    }
}
