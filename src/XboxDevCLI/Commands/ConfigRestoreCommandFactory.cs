// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Parsing;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Presentation;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

/// <summary>
/// Builds <c>xbox xbl config restore</c>: saves an earlier version's documents as a new draft.
/// </summary>
/// <remarks>
/// A save is a merge: XBOX services keep every document the save doesn't name. So a document
/// added after the restored version stays in the draft, and restore lists it as kept.
/// </remarks>
internal static class ConfigRestoreCommandFactory
{
    /// <summary>A document name that matches nothing, so the download carries only the draft's ETag and version.</summary>
    internal const string ETagProbe = ".xboxdevcli-etag-probe";

    private const string TitleDraftSandbox = XboxLiveConfigurationScope.TitleDraftSandbox;
    private const string TitleLiveSandbox = XboxLiveConfigurationScope.TitleLiveSandbox;

    internal const string RestoreAction = "restore";
    internal const string KeepAction = "keep";

    // The documents route's views: the draft is "working".
    private const string WorkingView = "working";
    private const string PublishedView = "published";

    private static readonly JsonSerializerOptions OutputJson = new();

    /// <summary>One row per document the restore saves or keeps.</summary>
    internal static TableView RestoreTableView { get; } = new(
        FieldPath(nameof(XboxLiveRestoreResult.Changes), nameof(XboxLiveConfigurationDiff.Features)),
        [
            new CommandLine.TableColumn("FEATURE", Name(nameof(XboxLiveFeatureDiff.Name)), 32),
            new CommandLine.TableColumn("DOCUMENT", FieldPath(nameof(XboxLiveFeatureDiff.Documents), nameof(XboxLiveDocumentDiff.Name)), 32),
            new CommandLine.TableColumn(
                "ACTION",
                FieldPath(nameof(XboxLiveFeatureDiff.Documents), nameof(XboxLiveDocumentDiff.State)),
                7,
                Transform: state => ActionOf(state.GetString() ?? string.Empty)),
        ])
    {
        Expand = Name(nameof(XboxLiveFeatureDiff.Documents)),
    };

    public static Command Create(TerminalPrompt? terminalPrompt = null)
    {
        var defaultPrompt = terminalPrompt ?? TerminalPrompt.Default;
        var sellerOption = new XdtsSellerOption();
        var versionOption = new Option<string>("--version")
        {
            HelpName = "number",
            Description =
                "The version to put back in the draft. config status shows the draft and published version numbers.",
            Required = true,
        };
        versionOption.Validators.Add(result =>
        {
            if (result.Tokens is [var token, ..] && ParseVersion(token.Value) is null)
            {
                result.AddError(
                    $"'{token.Value}' isn't a version number. Run '{CliIdentity.CommandName} xbl config status' " +
                    "to see the draft and published version numbers.");
            }
        });
        var scope = new XboxLiveConfigurationScope(
            "The case-sensitive sandbox ID whose draft is restored. ALL, HIDDEN, and HISTORY hold the " +
            "title-wide configuration: use --scope title for it.",
            account: true);
        var allowSharedOption = XboxLiveConfigurationTarget.CreateAllowSharedConfigurationOption();
        var featureOption = new Option<string[]>("--feature")
        {
            HelpName = "name",
            Description =
                "Restore only this feature: a document name such as achievements2017.xml, or a " +
                "document type such as achievements2017. Repeat for more. Default: every feature.",
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = false,
        };
        var messageOption = new Option<string?>("--message")
        {
            Description = "Save message. Default: 'Restore version <number>'.",
        };
        var validateOnlyOption = new Option<bool>("--validate-only")
        {
            Description = "List what would change and validate it, without saving. Default: false, which saves.",
        };

        var command = new Command("restore", "Put an earlier version back in the draft");
        command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.RemoteMutation,
            Scope: "One XBOX title's sandbox or title draft, or the seller account's draft.",
            Output:
                "By default, whether the version was restored, or with --validate-only validated, the " +
                "documents restored and kept, and the command that undoes the restore. With --output json, " +
                "one JSON object: the restored version, the documents restored and kept, the draft " +
                "compared with the version by feature, the save result, and the command that undoes " +
                "the restore. Table output shows one row per document restored or kept. Exit code 1 " +
                "when XBOX services reject the documents. Exit code 3 when the save was sent but its " +
                "outcome is unknown: don't resubmit it; stderr prints a command to check with.",
            Examples:
            [
                "xbox xbl config restore --version 52 --sandbox-id XDKS.1 --validate-only",
                "xbox xbl config restore --version 52 --title-id 1234ABCD --sandbox-id XDKS.1 --feature achievements2017 --output table",
                "xbox xbl config restore --version 52 --title-id 1234ABCD --sandbox-id XDKS.1 --message \"Roll back achievements\"",
            ],
            SafetyDetails:
                "Without --validate-only, saves the version's documents to the draft. Players and test " +
                "accounts see them only after config publish. Stderr ends with the command that undoes " +
                "the restore. A restore by --title-id, validation included, to configuration other titles " +
                "are bound to lists them and asks first; without a terminal it's refused unless you pass " +
                "--allow-shared-configuration. A restore by --scid isn't checked.",
            LearnMore:
            [
                "config status shows the draft and published version numbers; config restore --version <number> --validate-only shows what restoring that version would change.",
                "A save can't remove a document, so documents added after the version stay in the draft, and the output lists them as kept.",
                "The version is one of the draft's own scope: for the sandbox scope, a draft or published version of --sandbox-id.",
            ],
            Terminal: TerminalView.Rendered,
            Table: RestoreTableView));
        sellerOption.AddTo(command);
        command.Options.Add(versionOption);
        scope.AddTo(command);
        command.Options.Add(featureOption);
        command.Options.Add(messageOption);
        command.Options.Add(validateOnlyOption);
        command.Options.Add(allowSharedOption);
        command.Validators.Add(result =>
        {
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
            XboxLiveConfigurationScope.Selection selected = await scope.SelectAsync(parseResult, sellerOption.GetSellerId(parseResult));

            var request = new ConfigRestoreRequest(
                selected.Scope,
                selected.Scid,
                selected.Sandbox,
                ParseVersion(parseResult.GetValue(versionOption))!.Value,
                parseResult.GetValue(featureOption) ?? [],
                parseResult.GetValue(messageOption),
                parseResult.GetValue(validateOnlyOption))
            {
                TitleId = selected.Scid is null ? selected.TitleId : null,
                AllowSharedConfiguration = parseResult.GetValue(allowSharedOption),
            };
            if (selected.Sandbox is { } sandbox && XboxLiveConfigurationScopes.IsTitleSandbox(sandbox))
            {
                ErrorWriter.WriteMessage(
                    $"{sandbox} holds the title's configuration, not one sandbox's. Use --scope title instead of --sandbox-id {sandbox}.",
                    Console.Error);
                return 1;
            }

            var configuration = Program.GetConfiguration(parseResult);
            using var client = Program.XboxPartnerClientFactory is null
                ? new XboxPartnerClient(configuration, authenticationService: Program.GetAuthentication(parseResult))
                : Program.XboxPartnerClientFactory(configuration);
            _ = XboxPartnerCommandSupport.ResolveBaseUrl(configuration);
            Program.WriteVerbose(
                verbose,
                () => $"{(request.ValidateOnly ? "Validate restoring" : "Restore")} version {request.Version} to {selected.Describe()}");
            return await RunAsync(
                client, selected.SellerId, request, output, Console.Out, Console.Error, cancellationToken, RecoveryCommandArguments.Suffix(parseResult), defaultPrompt)
                .ConfigureAwait(false);
        });

        return command;
    }

    /// <summary>What to restore: the draft, by its scope, and the version to put back in it.</summary>
    internal sealed record ConfigRestoreRequest(
        XboxLiveScope Scope,
        Guid? Scid,
        string? Sandbox,
        ulong Version,
        IReadOnlyList<string> Features,
        string? Message,
        bool ValidateOnly)
    {
        /// <summary>The title by its XBOX title ID, when <c>--title-id</c> named it instead of <c>--scid</c>.</summary>
        public string? TitleId { get; init; }

        /// <summary>Whether to change configuration other titles are bound to without asking.</summary>
        public bool AllowSharedConfiguration { get; init; }
    }

    internal static async Task<int> RunAsync(
        XboxPartnerClient client,
        long? sellerId,
        ConfigRestoreRequest request,
        OutputOptions output,
        TextWriter stdout,
        TextWriter stderr,
        CancellationToken cancellationToken,
        string recoveryOptions = "",
        TerminalPrompt? sharedConfirmation = null)
    {
        var log = new StepLog(TerminalStream.For(stderr));
        string scopeName = XboxLiveConfigurationScopes.Name(request.Scope);
        var sent = false;
        string? sentCorrelationId = null;
        var answered = false;
        long? savedSeller = null;
        try
        {
            XboxLiveConfigurationSnapshot draft;
            XboxLiveConfigurationSnapshot version;
            XboxLiveComparisonResult comparison;
            (IReadOnlyList<XboxLiveDocumentDiff> Documents, IReadOnlyDictionary<string, byte[]> Content) titleDocuments =
                ([], new Dictionary<string, byte[]>());
            using (RequestProgress.Start($"Reading version {request.Version}", stderr))
            {
                var comparer = new XboxLiveConfigurationComparer(client, sellerId, request.Scope, request.Scid, request.TitleId);
                draft = await comparer.GetDraftAsync(request.Sandbox, cancellationToken).ConfigureAwait(false);
                version = await comparer.GetVersionAsync(request.Version, request.Sandbox, cancellationToken).ConfigureAwait(false);
                comparison = await comparer
                    .CompareAsync(draft, version, new XboxLiveComparisonOptions { Features = request.Features }, cancellationToken)
                    .ConfigureAwait(false);
                if (request.Scope == XboxLiveScope.Title)
                {
                    titleDocuments = await CompareSandboxPublishDocumentsAsync(
                        client, sellerId, request, draft, version, cancellationToken).ConfigureAwait(false);
                }
            }

            XboxLiveDocumentDiff[] extra = [.. titleDocuments.Documents];
            foreach (string note in comparison.Notes.Where(note => !extra.Any(document =>
                         request.Features.Any(feature =>
                             note == XboxLiveConfigurationComparison.NoMatchNote(feature)
                             && XboxLiveConfigurationComparison.Matches(feature, XboxLiveFeatureNames.NameOf(document.Name), document.Name)))))
            {
                ErrorWriter.WriteWarning(TerminalText.SingleLine(note), stderr);
            }

            XboxLiveConfigurationDiff diff = extra.Length == 0
                ? comparison.Diff
                : comparison.Diff with
                {
                    HasDifferences = comparison.Diff.HasDifferences || extra.Any(document => document.State != XboxLiveDocumentDifferences.Same),
                    Features =
                    [
                        .. comparison.Diff.Features,
                        .. extra.Select(document => new XboxLiveFeatureDiff
                        {
                            Name = XboxLiveFeatureNames.NameOf(document.Name),
                            Documents = [document],
                        }),
                    ],
                };
            string[] unmatched = [.. request.Features.Where(feature => !diff.Features.Any(group =>
                group.Documents.Any(document => XboxLiveConfigurationComparison.Matches(feature, group.Name, document.Name))))];
            if (unmatched.Length > 0)
            {
                log.Write(StatusRow.Failed("Restore", "Nothing restored", "A --feature matches no document"));
                log.Note("Check each --feature against 'config diff', or remove it.");
                return 1;
            }

            var restored = new List<XboxLiveDocumentDiff>();
            var kept = new List<XboxLiveDocumentDiff>();
            var otherScope = new List<string>();
            foreach (XboxLiveDocumentDiff document in diff.Features.SelectMany(group => group.Documents))
            {
                if (document.State == XboxLiveDocumentDifferences.Same)
                {
                    continue;
                }

                if (!string.Equals(document.Scope, scopeName, StringComparison.Ordinal))
                {
                    otherScope.Add(document.Name);
                }
                else if (ActionOf(document.State) == KeepAction)
                {
                    kept.Add(document);
                }
                else
                {
                    restored.Add(document);
                }
            }

            string draftName = Target(request);
            if (otherScope.Count > 0)
            {
                ErrorWriter.WriteWarning(TerminalText.SingleLine(
                    $"Not restored: {string.Join(", ", otherScope)}. Title documents are saved in the title's draft, " +
                    $"so restoring the {draftName} draft doesn't change them."), stderr);
            }

            if (kept.Count > 0)
            {
                ErrorWriter.WriteWarning(TerminalText.SingleLine(
                    $"Kept in the draft: {string.Join(", ", kept.Select(document => document.Name))}. Version " +
                    $"{request.Version} doesn't have {(kept.Count == 1 ? "it" : "them")}, and a save can't remove a document."), stderr);
            }

            // Restoring the previous draft version puts back each document the draft had; a
            // document it didn't have can't be removed by a save.
            string[] undone = [.. restored.Where(document => document.State == XboxLiveDocumentDifferences.Changed).Select(document => document.Name)];
            string[] added = [.. restored.Where(document => document.State != XboxLiveDocumentDifferences.Changed).Select(document => document.Name)];
            if (added.Length > 0)
            {
                ErrorWriter.WriteWarning(TerminalText.SingleLine(
                    $"Can't be undone: {string.Join(", ", added)}. The draft doesn't have " +
                    $"{(added.Length == 1 ? "it" : "them")}, and a save can't remove a document."), stderr);
            }

            var result = new XboxLiveRestoreResult
            {
                Version = request.Version,
                ValidateOnly = request.ValidateOnly,
                Restored = [.. restored.Select(document => document.Name)],
                Kept = [.. kept.Select(document => document.Name)],
                Changes = diff,
            };
            if (restored.Count == 0)
            {
                Write(result, output, stdout, stderr, draftName);
                log.Write(otherScope.Count > 0
                    ? StatusRow.Info("Restore", "Nothing restored")
                    : StatusRow.Info(
                        "Restore",
                        "Nothing to restore",
                        $"The {draftName} draft already has version {request.Version}'s documents"));
                return 0;
            }

            // The version's bytes, unchanged. A download is checked against the hash the comparison used.
            IReadOnlyDictionary<string, byte[]> content = await XboxLiveConfigurationComparison
                .ReadAsync(version, [.. restored.Where(document => !titleDocuments.Content.ContainsKey(document.Name))], scopeName, cancellationToken)
                .ConfigureAwait(false);
            XboxDocumentUpload[] documents =
            [
                .. restored.Select(document => new XboxDocumentUpload(
                    document.Name,
                    titleDocuments.Content.TryGetValue(document.Name, out byte[]? bytes) ? bytes : content[document.Name])),
            ];
            string? eTag = null;
            if (!request.ValidateOnly && draft.Side.Version is { } draftVersion)
            {
                XboxPartnerDocumentArchive current = await client.GetXboxLiveDocumentsAsync(
                    sellerId,
                    new XboxLiveGetDocumentsRequest(
                        DocumentType(request),
                        request.Scid,
                        CommitSandbox(request),
                        WorkingView,
                        null,
                        [ETagProbe],
                        request.TitleId),
                    cancellationToken).ConfigureAwait(false);
                if (current.Version != draftVersion)
                {
                    log.Write(StatusRow.Failed(
                        "Restore",
                        "Not saved",
                        $"The {draftName} draft changed while it was read: it's version {current.Version} now, not {draftVersion}"));
                    log.Note("Nothing was saved. Run the command again.");
                    return 1;
                }

                // Saving with the draft's ETag fails if anyone saves before this restore does.
                eTag = current.ETag;
            }

            var commit = new XboxLiveCommitDocumentsRequest(
                DocumentType(request),
                request.Scid,
                CommitSandbox(request),
                request.ValidateOnly,
                Force: false,
                eTag,
                string.IsNullOrWhiteSpace(request.Message)
                    ? FormattableString.Invariant($"Restore version {request.Version}")
                    : request.Message.Trim(),
                documents,
                request.TitleId,
                request.AllowSharedConfiguration);
            XboxLiveCommitResponse saved;
            try
            {
                saved = await SendAsync(commit).ConfigureAwait(false);
            }
            catch (XboxPartnerApiException ex) when (
                !commit.AllowSharedConfiguration &&
                XboxLiveConfigurationTarget.ReadSharedConfiguration(ex) is { } shared)
            {
                // The service refused the first send, so nothing was saved.
                sent = false;
                if (!await XboxLiveConfigurationTarget.ConfirmSharedConfigurationAsync(
                    shared, ex, request.ValidateOnly, sharedConfirmation, stderr,
                    cancellationToken).ConfigureAwait(false))
                {
                    return 1;
                }

                saved = await SendAsync(commit with { AllowSharedConfiguration = true }).ConfigureAwait(false);
            }

            async Task<XboxLiveCommitResponse> SendAsync(XboxLiveCommitDocumentsRequest body)
            {
                XboxLiveResolvedConfigurationTarget? resolved = null;
                try
                {
                    using (RequestProgress.Start(CommitDocumentsCommandFactory.DescribeCommit(body), stderr))
                    {
                        return (await client.CommitXboxLiveDocumentsAsync(
                            sellerId, body, cancellationToken,
                            target => resolved = target,
                            onSending: correlationId =>
                            {
                                sent = true;
                                sentCorrelationId = correlationId;
                            }).ConfigureAwait(false)).Value;
                    }
                }
                finally
                {
                    if (resolved is not null)
                    {
                        savedSeller = resolved.SellerId;
                        XboxLiveConfigurationTarget.WriteResolved(resolved, sellerId, stderr);
                    }
                }
            }

            answered = true;
            IReadOnlyList<XboxLiveValidationMessage> messages = XboxLiveValidationMessages.Read(saved.ValidationInfo);
            bool failed = CommitDocumentsCommandFactory.IsValidationFailure(saved, request.ValidateOnly, messages);
            bool committed = !request.ValidateOnly && !failed && saved.Committed == true;

            result = result with
            {
                Result = saved,
                Undo = committed && undone.Length > 0 && draft.Side.Version is { } undoVersion
                    ? UndoCommand(recoveryOptions, request, undoVersion, sellerId ?? savedSeller, undone)
                    : null,
            };

            // A table has no outcome column, so a rejected save writes no rows; JSON keeps its result.
            if (!(failed && output.TableView is not null))
            {
                Write(result, output, stdout, stderr, draftName, failed);
            }

            if (failed)
            {
                CommitDocumentsCommandFactory.WriteValidationFailure(messages, request.ValidateOnly, stderr);
                return 1;
            }

            if (committed)
            {
                log.Note(CommitDocumentsCommandFactory.DescribeSaved(recoveryOptions, sellerId, request.Scid, CommitSandbox(request), request.TitleId));
                if (result.Undo is { } undo)
                {
                    log.Note($"Undo: {undo}");
                }
            }

            return 0;
        }
        catch (Exception ex) when (!request.ValidateOnly && sent && !answered
            && XboxPartnerCommandSupport.IsUncertainSubmission(ex))
        {
            XboxPartnerCommandSupport.WriteUncertainCause(ex, stderr, cancellationToken, sentCorrelationId);
            log.Write(StatusRow.Warning("Restore", "Outcome unknown", "It is unknown whether the documents were restored"));
            log.Note($"Don't resubmit them. Check with: {StatusCommand(recoveryOptions, request, sellerId)}");
            return XboxPartnerCommandSupport.OutcomeUnknownExitCode;
        }
        catch (XboxPartnerApiException ex) when (
            sent && ex.StatusCode == System.Net.HttpStatusCode.Conflict
            && TestAccountCommandFactory.ReadProblemString(ex.ResponseBody, "code") == "conflict")
        {
            // XBOX services refuse the save's ETag: someone saved to the draft after restore read it.
            XboxPartnerCommandSupport.WriteCorrelationRow(ex.CorrelationId, stderr);
            log.Write(StatusRow.Failed(
                "Restore", "Not saved", $"The {Target(request)} draft changed after it was read"));
            log.Note("Nothing was saved. Run the command again.");
            return 1;
        }
        catch (XboxPartnerApiException ex)
        {
            XboxPartnerCommandSupport.WriteProblem(XboxPartnerCommandErrorFormatter.Format(ex, compact: true), stderr);
            return 1;
        }
        catch (XboxLiveComparisonException ex)
        {
            XboxPartnerCommandSupport.WriteError(ex.Message, ex.CorrelationId, stderr);
            return 1;
        }
        catch (XboxPartnerResponseException ex)
        {
            XboxPartnerCommandSupport.WriteError($"Request failed: {ex.Message}", ex.CorrelationId, stderr);
            return 1;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            XboxPartnerCommandSupport.WriteError("Request timed out.", stderr: stderr);
            return 1;
        }
    }

    /// <summary>
    /// The command that puts back the previous draft's copy of each document the restore changed:
    /// the same draft and seller, named exactly, so it doesn't touch anything else.
    /// </summary>
    internal static string UndoCommand(string recoveryOptions, ConfigRestoreRequest request, ulong draftVersion, long? sellerId, IReadOnlyList<string> documents) =>
        string.Join(' ', [
            CliIdentity.CommandName,
            "xbl config restore --version",
            draftVersion.ToString(CultureInfo.InvariantCulture),
            .. TargetOptions(request, sellerId),
            .. documents.Select(document => $"--feature {ShellQuoting.Quote(document)}"),
        ]) + recoveryOptions;

    /// <summary>The read-only <c>config status</c> that shows whether a restore saved: its draft's version moves on.</summary>
    internal static string StatusCommand(string recoveryOptions, ConfigRestoreRequest request, long? sellerId) =>
        string.Join(' ', [CliIdentity.CommandName, "xbl config status", .. TargetOptions(request, sellerId)]) + recoveryOptions;

    private static IEnumerable<string> TargetOptions(ConfigRestoreRequest request, long? sellerId)
    {
        if (sellerId is { } seller)
        {
            yield return FormattableString.Invariant($"--seller-id {seller}");
        }

        if (request.Scope != XboxLiveScope.Sandbox)
        {
            yield return $"--scope {XboxLiveConfigurationScopes.Name(request.Scope)}";
        }

        if (request.Scid is { } scid)
        {
            yield return $"--scid {scid:D}";
        }
        else if (request.TitleId is { } titleId)
        {
            yield return $"--title-id {ShellQuoting.Quote(titleId)}";
        }

        if (request.Sandbox is { } sandbox)
        {
            yield return $"--sandbox-id {ShellQuoting.Quote(sandbox)}";
        }
    }

    /// <summary>
    /// What restoring does with a document that differs, from its state with the draft as the old
    /// side: a document only the draft has is kept, and any other is saved as the version has it.
    /// </summary>
    internal static string ActionOf(string state) =>
        state == XboxLiveDocumentDifferences.Removed ? KeepAction : RestoreAction;

    private static void Write(
        XboxLiveRestoreResult result, OutputOptions output, TextWriter stdout, TextWriter stderr, string draft, bool failed = false)
    {
        if (output.IsTerminal)
        {
            ResultWriter.WriteAfterSteps(
                JsonSerializer.Serialize(result, OutputJson),
                output,
                () => XboxLiveTerminalViews.Restored(result, draft, failed),
                stdout,
                stderr,
                envelope: false);
            return;
        }

        if (output.TableView is { } view)
        {
            HashSet<string> shown = [.. result.Restored, .. result.Kept];
            stdout.WriteLine(XboxPartnerTableFormatter.FormatRows(
                view,
                result.Changes.Features.SelectMany(feature => feature.Documents
                    .Where(document => shown.Contains(document.Name))
                    .Select(document => new[] { feature.Name, document.Name, ActionOf(document.State) }))));
            return;
        }

        stdout.WriteLine(PlayFabApiClient.FormatJson(JsonSerializer.Serialize(result, OutputJson), output.IsCompact));
    }

    /// <summary>
    /// The title documents that go live with each sandbox's own publish (<c>dataplatformconfig</c>,
    /// <c>titlepriv</c>, and <c>nsal</c>), compared between the title's draft and the version. The
    /// title's comparison leaves them out, because publishing the title doesn't make them live, but
    /// they're saved in the title's draft, so a title restore puts them back too. Returns each one's
    /// comparison and the version's bytes.
    /// </summary>
    private static async Task<(IReadOnlyList<XboxLiveDocumentDiff> Documents, IReadOnlyDictionary<string, byte[]> Content)> CompareSandboxPublishDocumentsAsync(
        XboxPartnerClient client,
        long? sellerId,
        ConfigRestoreRequest request,
        XboxLiveConfigurationSnapshot draft,
        XboxLiveConfigurationSnapshot version,
        CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, byte[]> before = draft.Side.Version is { } draftVersion
            ? await DownloadSandboxPublishDocumentsAsync(
                client, sellerId, request.Scid, request.TitleId, TitleDraftSandbox, WorkingView, draftVersion, string.Empty, cancellationToken).ConfigureAwait(false)
            : new Dictionary<string, byte[]>();
        bool published = version.Side.View == XboxLiveSideViews.Published;
        IReadOnlyDictionary<string, byte[]> after = await DownloadSandboxPublishDocumentsAsync(
            client,
            sellerId,
            request.Scid,
            request.TitleId,
            published ? TitleLiveSandbox : TitleDraftSandbox,
            published ? PublishedView : WorkingView,
            request.Version,
            published ? XboxLiveDiffDocuments.PublishedSourcePrefix : string.Empty,
            cancellationToken).ConfigureAwait(false);

        var documents = new List<XboxLiveDocumentDiff>();
        foreach (string name in before.Keys.Union(after.Keys).Order(StringComparer.Ordinal))
        {
            if (request.Features.Count > 0
                && !request.Features.Any(feature => XboxLiveConfigurationComparison.Matches(feature, XboxLiveFeatureNames.NameOf(name), name)))
            {
                continue;
            }

            string? oldHash = before.TryGetValue(name, out byte[]? oldBytes) ? XboxLiveConfigurationComparison.Hash(oldBytes) : null;
            string? newHash = after.TryGetValue(name, out byte[]? newBytes) ? XboxLiveConfigurationComparison.Hash(newBytes) : null;
            documents.Add(new XboxLiveDocumentDiff
            {
                Name = name,
                Scope = XboxLiveConfigurationScopes.Title,
                State = (oldHash, newHash) switch
                {
                    (null, _) => XboxLiveDocumentDifferences.Added,
                    (_, null) => XboxLiveDocumentDifferences.Removed,
                    _ when string.Equals(oldHash, newHash, StringComparison.Ordinal) => XboxLiveDocumentDifferences.Same,
                    _ => XboxLiveDocumentDifferences.Changed,
                },
                OldHash = oldHash,
                NewHash = newHash,
            });
        }

        return (documents, after);
    }

    /// <summary>One version's documents of the sandbox-publish title types, by name, with <paramref name="prefix"/> removed.</summary>
    private static async Task<IReadOnlyDictionary<string, byte[]>> DownloadSandboxPublishDocumentsAsync(
        XboxPartnerClient client,
        long? sellerId,
        Guid? scid,
        string? titleId,
        string sandbox,
        string view,
        ulong version,
        string prefix,
        CancellationToken cancellationToken)
    {
        XboxPartnerDocumentArchive archive = await client.GetXboxLiveDocumentsAsync(
            sellerId,
            new XboxLiveGetDocumentsRequest("sandbox", scid, sandbox, view, version, [], titleId),
            cancellationToken).ConfigureAwait(false);
        if (archive.Version != version)
        {
            throw new InvalidDataException($"The download was version {archive.Version}, not {version}. Nothing was saved. Run the command again.");
        }

        return XboxLiveDocumentArchives.Read(archive.Content)
            .Where(entry => entry.Key.StartsWith(prefix, StringComparison.Ordinal) && entry.Key.Length > prefix.Length)
            .Select(entry => (Name: entry.Key[prefix.Length..], entry.Value))
            .Where(entry => XboxLiveConfigurationScopes.PublishesWithSandbox(entry.Name))
            .ToDictionary(entry => entry.Name, entry => entry.Value, StringComparer.Ordinal);
    }

    private static string DocumentType(ConfigRestoreRequest request) =>
        request.Scope == XboxLiveScope.Account ? "account" : "sandbox";

    /// <summary>Where the draft is saved: the sandbox, <c>ALL</c> for the title, or null for the account.</summary>
    private static string? CommitSandbox(ConfigRestoreRequest request) => request.Scope switch
    {
        XboxLiveScope.Sandbox => request.Sandbox,
        XboxLiveScope.Title => TitleDraftSandbox,
        _ => null,
    };

    private static string Target(ConfigRestoreRequest request) => request.Scope switch
    {
        XboxLiveScope.Sandbox => request.Sandbox!,
        XboxLiveScope.Title => "title",
        _ => "account",
    };

    private static ulong? ParseVersion(string? value) =>
        ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out ulong version) && version > 0
            ? version
            : null;

    private static string Name(string property) => JsonNamingPolicy.CamelCase.ConvertName(property);

    private static string FieldPath(params string[] properties) => string.Join('.', properties.Select(Name));
}

/// <summary>
/// What <c>config restore</c> did, or with <c>--validate-only</c> would do: the documents it saves
/// and keeps, and the draft compared with the restored version.
/// </summary>
internal sealed record XboxLiveRestoreResult
{
    /// <summary>The version put back in the draft.</summary>
    [JsonPropertyName("version")]
    public required ulong Version { get; init; }

    [JsonPropertyName("validateOnly")]
    public bool ValidateOnly { get; init; }

    /// <summary>The documents saved as the version has them.</summary>
    [JsonPropertyName("restored")]
    public required IReadOnlyList<string> Restored { get; init; }

    /// <summary>The documents the version doesn't have, which stay in the draft.</summary>
    [JsonPropertyName("kept")]
    public required IReadOnlyList<string> Kept { get; init; }

    /// <summary>The draft (<c>old</c>) compared with the version (<c>new</c>), as <c>config diff</c> compares them.</summary>
    [JsonPropertyName("changes")]
    public required XboxLiveConfigurationDiff Changes { get; init; }

    /// <summary>The save's result, as <c>config save</c> returns it. Absent when nothing differs.</summary>
    [JsonPropertyName("result")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public XboxLiveCommitResponse? Result { get; init; }

    /// <summary>The command that undoes the restore. Absent unless it changed a document the draft already had.</summary>
    [JsonPropertyName("undo")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Undo { get; init; }
}
