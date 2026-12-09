// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

internal static partial class AudienceCommandFactory
{
    /// <summary>The most members an audience's member list can hold.</summary>
    internal const int MaxMembers = 1000;

    /// <summary>The longest audience name, in UTF-16 code units.</summary>
    internal const int MaxNameLength = 200;
    internal const int MaxPlayerTitleLength = 200;
    internal const int MaxPlayerDescriptionLength = 2000;

    /// <summary>The most members-file problems an error lists before summarizing the rest.</summary>
    private const int MaxListedProblems = 10;

    /// <summary>The most added or removed members the confirmation prompt lists; --dry-run lists all.</summary>
    internal const int MaxPromptedMembers = 10;

    private static Command CreateCreateCommand(
        Func<IConfiguration, XboxPartnerClient>? clientFactory,
        XboxPartnerJobDependencies dependencies)
    {
        var name = CreateNameOption($"The audience's name, up to {MaxNameLength} characters.");
        name.Required = true;
        var playerTitle = CreatePlayerTextOption("--player-title", $"The title players see, up to {MaxPlayerTitleLength} characters.", allowEmpty: false, MaxPlayerTitleLength);
        playerTitle.Required = true;
        var playerDescription = CreatePlayerTextOption("--player-description", $"The description players see, up to {MaxPlayerDescriptionLength:N0} characters.", allowEmpty: true, MaxPlayerDescriptionLength);
        var membersFile = CreateMembersFileOption(
            "File listing the members, one email address per line, up to 1,000. Default: no members.");
        var idempotencyKey = XboxPartnerCommandSupport.CreateIdempotencyKeyOption("create", "audience");
        var confirm = CreateConfirmOption("Create without asking first.");
        var seller = XboxPartnerCommandSupport.CreateSellerIdOption();
        var baseUrl = XboxPartnerCommandSupport.CreateBaseUrlOption();
        var command = new Command("create", "Create a Playtest audience")
        {
            name, playerTitle, playerDescription, membersFile, idempotencyKey, confirm, seller, baseUrl,
        };
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            ExecuteAsync(
                result, seller, baseUrl, clientFactory,
                async (client, url, sellerId) =>
                {
                    var audienceName = result.GetValue(name)!;
                    var title = result.GetValue(playerTitle)!;
                    var description = result.GetValue(playerDescription);
                    var members = result.GetValue(membersFile) is { } path ? ReadMembersFile(path) : [];
                    if (!await ChangeSteps.ConfirmAsync(
                        IsConfirmed(result, confirm),
                        dependencies.Prompt,
                        [
                            StatusRow.Done(
                                "Audience",
                                Line.Plain(audienceName).In(StyleNames.GridValueSubject),
                                CountMembers(members.Count)),
                            .. CreatedDetailRows(title, description),
                        ],
                        ChangeSteps.Question("Create", audienceName),
                        "No audience was created.",
                        cancellationToken))
                    {
                        return 1;
                    }

                    // A new key per invocation unless --idempotency-key repeats one. The request is never retried.
                    var key = result.GetValue(idempotencyKey)?.Trim() ?? Guid.NewGuid().ToString();
                    var plain = new[] { audienceName, title, description, result.GetValue(membersFile) }
                        .All(value => value is null || XboxPartnerCommandSupport.ForTerminal(value) == value);
                    var retry = plain
                        ? "send the same idempotency key: " + XboxPartnerCommandSupport.BuildRecoveryCommand(
                            result,
                            $"audience create --name {ShellQuoting.Quote(audienceName)} "
                                + $"--player-title {ShellQuoting.Quote(title)}"
                                + (description is null ? string.Empty : $" --player-description {ShellQuoting.Quote(description)}")
                                + (result.GetValue(membersFile) is { } file ? $" --members-file {ShellQuoting.Quote(file)}" : string.Empty)
                                + $" --idempotency-key {ShellQuoting.Quote(key)}",
                            sellerId)
                        : $"run the same command again with --idempotency-key {ShellQuoting.Quote(key)}. "
                            + "The full command isn't shown because an option has a line break or another control character.";
                    var recovery = XboxPartnerCommandSupport.BuildRecoveryCommand(
                        result,
                        plain ? $"audience list --name {ShellQuoting.Quote(audienceName)}" : "audience list",
                        sellerId);
                    return await WriteAsync(
                        result,
                        "Creating audience",
                        AudienceNotCreated,
                        "Audience creation was interrupted or its response could not be verified; it is unknown whether "
                            + $"the audience '{XboxPartnerCommandSupport.ForTerminal(audienceName)}' was created.",
                        [
                            $"To retry without creating a second audience, {retry}",
                            $"If the retry is refused, check whether the audience exists before creating it with a new key: {recovery}",
                        ],
                        (correlationId, onSending) => client.CreateAudienceAsync(
                            url, sellerId, audienceName, title, description, members, key, correlationId,
                            cancellationToken, onSending),
                        cancellationToken,
                        readCommand: recovery);
                },
                cancellationToken));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.RemoteMutation,
            Stage: CommandStage.Experimental,
            Details:
                "The name must be one the seller doesn't already use. Only Partner Center can delete an audience. " +
                "Needs Partner Center's customer groups Write permission for the seller.",
            Output:
                "The new audience's name, title, and ID. --output json writes the audience as audience get does, " +
                "except that members is null: run audience get for them. stderr gives a retry command if the " +
                "outcome is unknown.",
            Examples:
            [
                new("Create an audience from a members file", "xbox audience create --name \"Nod Arena testers\" --player-title \"Nod Arena alpha\" --members-file testers.txt --seller-id 1234567"),
                new("Create an audience with no members", "xbox audience create --name \"Nod Arena testers\" --player-title \"Nod Arena alpha\" --seller-id 1234567"),
            ],
            ExitCodes:
            [
                new(0, "Created."),
                new(1, "Not created: the request was rejected, or nothing was sent."),
                new(3, "Sent, but the outcome is unknown. stderr gives a command that retries it safely."),
            ],
            Table: XboxPartnerCommandSupport.AudienceDetailTableView,
            Terminal: Changed("Created")));
    }

    private static Command CreateUpdateCommand(
        Func<IConfiguration, XboxPartnerClient>? clientFactory,
        XboxPartnerJobDependencies dependencies)
    {
        var audienceId = CreateAudienceIdArgument();
        var name = CreateNameOption($"New name, up to {MaxNameLength} characters.");
        var playerTitle = CreatePlayerTextOption("--player-title", $"New title players see, up to {MaxPlayerTitleLength} characters.", allowEmpty: false, MaxPlayerTitleLength);
        var playerDescription = CreatePlayerTextOption(
            "--player-description", $"New description players see, up to {MaxPlayerDescriptionLength:N0} characters. An empty value clears it.", allowEmpty: true, MaxPlayerDescriptionLength);
        var membersFile = CreateMembersFileOption(
            "File listing every member, one email address per line, up to 1,000. An empty file removes every member.");
        var ifMatch = new Option<string?>("--if-match")
        {
            Description = "Change the name, title, or description only if the audience still has this etag, from "
                + "audience get --output json. Default: the etag it has now.",
            HelpName = "etag",
        };
        ifMatch.Validators.Add(result =>
        {
            if (result.Tokens.Count > 0 && PlaytestCommandFactory.QuoteEtag(result.Tokens[0].Value) is null)
            {
                result.AddError("--if-match must be one etag as 'xbox audience get --output json' shows it. "
                    + "'*', weak (W/) etags, and lists are refused.");
            }
        });
        var confirm = CreateConfirmOption("Update without asking first.");
        var dryRun = new Option<bool>("--dry-run")
        {
            Description = "Show the changes, without making them.",
        };
        var seller = XboxPartnerCommandSupport.CreateSellerIdOption();
        var baseUrl = XboxPartnerCommandSupport.CreateBaseUrlOption();
        var command = new Command("update", "Change an audience's details or replace its member list")
        {
            audienceId, name, playerTitle, playerDescription, membersFile, ifMatch, confirm, dryRun, seller, baseUrl,
        };
        command.Validators.Add(commandResult =>
        {
            if (new Option[] { name, playerTitle, playerDescription, membersFile }
                .All(option => commandResult.GetResult(option) is null))
            {
                commandResult.AddError(
                    "Pass --name, --player-title, --player-description, --members-file, or more than one: there's nothing to change.");
            }
            else if (commandResult.GetResult(ifMatch) is not null
                && new Option[] { name, playerTitle, playerDescription }.All(option => commandResult.GetResult(option) is null))
            {
                commandResult.AddError(
                    "--if-match applies only to the name, title, and description. A members change sends no etag.");
            }
        });
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
        {
            var preview = result.GetValue(dryRun);
            if (preview && OutputOptions.From(result).IsTable)
            {
                ErrorWriter.WriteMessage(
                    "--dry-run can't write a table. Omit --output table, or pass --output json.",
                    Console.Error);
                return Task.FromResult(1);
            }

            return ExecuteAsync(
                result, seller, baseUrl, clientFactory,
                async (client, url, sellerId) =>
                {
                    var id = XboxPartnerClient.NormalizeAudienceId(result.GetValue(audienceId)!);
                    var newName = result.GetValue(name);
                    var title = result.GetValue(playerTitle);
                    var description = result.GetValue(playerDescription);
                    var members = result.GetValue(membersFile) is { } path ? ReadMembersFile(path) : null;
                    var changesDetails = newName is not null || title is not null || description is not null;
                    var confirmed = IsConfirmed(result, confirm);
                    var prompt = dependencies.Prompt;
                    var target = $"audience {id} under seller " + XboxPartnerCommandSupport.ForTerminal(sellerId);
                    IEnumerable<StatusRow> rows;
                    string? currentName = null;
                    JsonObject? current = null;

                    // Only a dry run or a terminal prompt reads the audience for a preview, so members are shown
                    // only where they were asked for, never in a script's stderr.
                    if (preview || (!confirmed && prompt.IsInteractive))
                    {
                        Program.WriteVerbose(result.GetValue(Program.VerboseOption),
                            () => $"Reading {target} to preview the update.");
                        using (RequestProgress.Start("Reading audience"))
                        {
                            current = await client.GetAudienceAsync(url, sellerId, id, cancellationToken);
                        }

                        var changes = UpdatePreview.From(id, current, newName, title, description, members);
                        if (preview)
                        {
                            Write(changes.ToJson(), OutputOptions.From(result) with { Terminal = DryRunView });
                            StepLog.Start().Note($"Dry run: {target} wasn't changed.");
                            return 0;
                        }

                        rows = changes.Describe();
                        currentName = changes.CurrentName;
                    }
                    else
                    {
                        rows = DescribeUpdateWithoutReading(id, newName, title, description, members);
                    }

                    if (!await ChangeSteps.ConfirmAsync(
                        confirmed,
                        prompt,
                        rows,
                        currentName is null
                            ? $"Update audience {id}?"
                            : ChangeSteps.Question("Update", currentName),
                        "The audience wasn't changed.",
                        cancellationToken))
                    {
                        return 1;
                    }

                    // The service needs the etag to change details. Without --if-match, it's the one just read, so
                    // the change applies to that version and not to one someone else has since changed.
                    var etag = result.GetValue(ifMatch)?.Trim();
                    if (changesDetails && etag is null)
                    {
                        if (current is null)
                        {
                            using (RequestProgress.Start("Reading audience"))
                            {
                                current = await client.GetAudienceAsync(url, sellerId, id, cancellationToken);
                            }
                        }

                        etag = current["etag"]?.GetValue<string>()
                            ?? throw new XboxPartnerResponseException(
                                current.ToJsonString(), null, new InvalidDataException("The audience response has no etag."));
                    }

                    var recovery = XboxPartnerCommandSupport.BuildRecoveryCommand(result, $"audience get {id}", sellerId);
                    return await WriteAsync(
                        result,
                        "Updating audience",
                        AudienceNotChanged,
                        "Audience update was interrupted or its response could not be verified; it is unknown whether "
                            + $"audience {id} was changed.",
                        [$"To check its stored details and members, run: {recovery}"],
                        (correlationId, onSending) => client.UpdateAudienceAsync(
                            url, sellerId, id, newName, title, description, members,
                            changesDetails ? PlaytestCommandFactory.QuoteEtag(etag) : null,
                            correlationId, cancellationToken, onSending),
                        cancellationToken,
                        recovery);
                },
                cancellationToken);
        });
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.RemoteMutation,
            Stage: CommandStage.Experimental,
            Details:
                "Keeps whatever you don't pass. A members file replaces the whole list, so members it leaves out are " +
                "removed. Needs Partner Center's customer groups Write permission for the seller.",
            Output:
                "The updated audience's name, title, and ID; with --dry-run, what would change and the members added and " +
                "removed. --output json writes the audience as audience get does; when it has no members, run audience get.",
            Examples:
            [
                new("Show what replacing the members would change", "xbox audience update 11111111-2222-3333-4444-555555555555 --members-file testers.txt --seller-id 1234567 --dry-run"),
                new("Replace the members", "xbox audience update 11111111-2222-3333-4444-555555555555 --members-file testers.txt --seller-id 1234567"),
                new("Rename an audience", "xbox audience update 11111111-2222-3333-4444-555555555555 --name \"Nod Arena beta testers\" --seller-id 1234567"),
                new("Clear the description players see", "xbox audience update 11111111-2222-3333-4444-555555555555 --player-description \"\" --seller-id 1234567"),
            ],
            ExitCodes:
            [
                new(0, "Updated, or the changes shown with --dry-run."),
                new(1, "Not updated: the request was rejected or nothing was sent."),
                new(3, "Sent, but the outcome is unknown, or the details changed and the members might not have. stderr says what to run next."),
            ],
            Table: XboxPartnerCommandSupport.AudienceDetailTableView,
            Terminal: Changed("Updated")));
    }

    private static Option<string?> CreatePlayerTextOption(string optionName, string description, bool allowEmpty, int maxLength)
    {
        var option = new Option<string?>(optionName) { HelpName = "text", Description = description };
        option.Validators.Add(result =>
        {
            if (result.Tokens.Count > 0 && !allowEmpty && string.IsNullOrWhiteSpace(result.Tokens[0].Value))
            {
                result.AddError($"Invalid {optionName}: it can't be empty.");
            }
            else if (result.Tokens.Count > 0 && result.Tokens[0].Value.Length > maxLength)
            {
                result.AddError($"Invalid {optionName}: it can't be longer than {maxLength:N0} characters.");
            }
        });
        return option;
    }

    private static IEnumerable<StatusRow> CreatedDetailRows(string title, string? description)
    {
        yield return StatusRow.Field("Title", title);
        if (!string.IsNullOrEmpty(description))
        {
            yield return StatusRow.Field("Description", description);
        }
    }

    /// <summary>What an update changes when the audience wasn't read: the audience by its ID, then each change.</summary>
    private static IEnumerable<StatusRow> DescribeUpdateWithoutReading(
        string id, string? newName, string? title, string? description, IReadOnlyList<string>? members)
    {
        yield return StatusRow.Done("Audience", Line.Plain(id).In(StyleNames.GridValueSubject));
        if (newName is not null)
        {
            yield return StatusRow.Field("Name", newName);
        }

        if (title is not null)
        {
            yield return StatusRow.Field("Title", title);
        }

        if (description is not null)
        {
            yield return description.Length == 0
                ? StatusRow.Field("Description", "None", "Clears the description")
                : StatusRow.Field("Description", description);
        }

        if (members is not null)
        {
            yield return members.Count == 0
                ? StatusRow.Field("Members", "None", "Removes every member")
                : StatusRow.Field("Members", CountMembers(members.Count), "Replaces every member");
        }
    }

    /// <summary>What <c>audience update --dry-run</c> would change: each changed detail, and the members added and removed.</summary>
    private static TerminalView DryRunView { get; } = TerminalView.Rows(context =>
    {
        var preview = context.Payload;
        List<StatusRow> rows = [StatusRow.Field("ID", Text(preview, "id"))];
        foreach (var (label, path) in new[] { ("Name", "name"), ("Title", "playerTitle"), ("Description", "playerDescription") })
        {
            if (TerminalValues.Read(preview, path) is { ValueKind: JsonValueKind.Object })
            {
                rows.Add(StatusRow.Field(label, Line.Range(Text(preview, path + ".current"), Text(preview, path + ".new"))));
            }
        }

        if (TerminalValues.Read(preview, "members") is { ValueKind: JsonValueKind.Object })
        {
            var added = Members(preview, "members.added");
            var removed = Members(preview, "members.removed");
            rows.Add(StatusRow.Field(
                "Members",
                Line.Range(Text(preview, "members.currentCount"), Text(preview, "members.newCount")),
                Line.Join([Line.Plain($"{added.Count} added"), Line.Plain($"{removed.Count} removed")])));
            rows.AddRange(added.Select((member, index) => StatusRow.Field(index == 0 ? "Added" : string.Empty, member)));
            rows.AddRange(removed.Select((member, index) => StatusRow.Field(index == 0 ? "Removed" : string.Empty, member)));
        }

        return rows;
    });

    private static List<Line> Members(JsonElement preview, string path) =>
        TerminalValues.Read(preview, path) is { ValueKind: JsonValueKind.Array } members
            ? [.. members.EnumerateArray().Select(TerminalValues.Text)]
            : [];

    /// <summary>What an update changes, compared with the audience as it was read.</summary>
    private sealed record UpdatePreview(
        string Id,
        JsonObject Current,
        string? NewName,
        string? NewTitle,
        string? NewDescription,
        int CurrentMemberCount,
        IReadOnlyList<string>? NewMembers,
        IReadOnlyList<string> Added,
        IReadOnlyList<string> Removed)
    {
        public string? CurrentName => Current["name"]?.GetValue<string>();

        public static UpdatePreview From(
            string id,
            JsonObject current,
            string? newName,
            string? newTitle,
            string? newDescription,
            IReadOnlyList<string>? newMembers)
        {
            List<string> currentMembers = newMembers is null ? [] : MembersOf(current);
            var newSet = new HashSet<string>(newMembers ?? [], StringComparer.OrdinalIgnoreCase);
            var currentSet = new HashSet<string>(currentMembers, StringComparer.OrdinalIgnoreCase);
            return new UpdatePreview(
                id,
                current,
                newName,
                newTitle,
                newDescription,
                currentMembers.Count,
                newMembers,
                (newMembers ?? []).Where(member => !currentSet.Contains(member)).ToList(),
                currentMembers.Where(member => !newSet.Contains(member)).ToList());
        }

        public JsonObject ToJson()
        {
            var json = new JsonObject { ["id"] = Id };
            Change(json, "name", NewName);
            Change(json, "playerTitle", NewTitle);
            Change(json, "playerDescription", NewDescription);
            if (NewMembers is not null)
            {
                json["members"] = new JsonObject
                {
                    ["currentCount"] = CurrentMemberCount,
                    ["newCount"] = NewMembers.Count,
                    ["added"] = new JsonArray([.. Added.Select(member => (JsonNode?)member)]),
                    ["removed"] = new JsonArray([.. Removed.Select(member => (JsonNode?)member)]),
                };
            }

            return json;
        }

        private void Change(JsonObject json, string field, string? value)
        {
            if (value is not null)
            {
                json[field] = new JsonObject { ["current"] = Current[field]?.DeepClone(), ["new"] = value };
            }
        }

        /// <summary>
        /// The update as rows: the audience as it was read, each changed detail, and the members added and
        /// removed, up to <see cref="MaxPromptedMembers"/> of each.
        /// </summary>
        public IEnumerable<StatusRow> Describe()
        {
            yield return StatusRow.Done(
                "Audience",
                Line.Plain(CurrentName ?? Id).In(StyleNames.GridValueSubject),
                CountMembers(MembersOf(Current).Count));
            if (NewName is not null)
            {
                yield return StatusRow.Field("Name", Line.Range(CurrentName ?? "No name", NewName));
            }

            if (NewTitle is not null)
            {
                yield return StatusRow.Field("Title", Line.Range(Current["playerTitle"]?.GetValue<string>() ?? "No title", NewTitle));
            }

            if (NewDescription is not null)
            {
                yield return StatusRow.Field(
                    "Description",
                    Line.Range(Current["playerDescription"]?.GetValue<string>() ?? "None", NewDescription.Length == 0 ? "None" : NewDescription));
            }

            if (NewMembers is not null)
            {
                yield return StatusRow.Field(
                    "Members",
                    Line.Range(CountMembers(CurrentMemberCount), CountMembers(NewMembers.Count)),
                    Line.Join([$"{Added.Count} added", $"{Removed.Count} removed"]));
                foreach (var row in Rows('+', Added).Concat(Rows('-', Removed)))
                {
                    yield return row;
                }
            }
        }

        private static IEnumerable<StatusRow> Rows(char sign, IReadOnlyList<string> members)
        {
            foreach (var member in members.Take(MaxPromptedMembers))
            {
                yield return StatusRow.Field(string.Empty, $"{sign} {member}");
            }

            if (members.Count > MaxPromptedMembers)
            {
                yield return StatusRow.Field(
                    string.Empty, $"{sign} {members.Count - MaxPromptedMembers} more", "--dry-run lists every change");
            }
        }
    }

    /// <summary>
    /// Sends one audience write and writes its result. A failure the service reports before the write
    /// reached Partner Center is a definite failure; any other failure after sending leaves the outcome unknown.
    /// </summary>
    private static async Task<int> WriteAsync(
        ParseResult result,
        string progress,
        string notWritten,
        string unknownOutcome,
        IReadOnlyList<string> recovery,
        Func<string, Action, Task<JsonObject>> write,
        CancellationToken cancellationToken,
        string? readCommand = null,
        Func<XboxPartnerApiException, string?>? describe = null,
        Func<JsonObject, int>? written = null)
    {
        var correlationId = Guid.NewGuid().ToString();
        Program.WriteVerbose(result.GetValue(Program.VerboseOption),
            () => $"{progress} with correlation ID {correlationId}.");
        var sent = false;
        JsonObject audience;
        try
        {
            using (RequestProgress.Start(progress))
            {
                audience = await write(correlationId, () => sent = true);
            }
        }
        catch (OperationCanceledException) when (!sent && cancellationToken.IsCancellationRequested)
        {
            StepLog.Start().Note($"Canceled before the request was sent, so {notWritten}.");
            return 1;
        }
        catch (XboxPartnerApiException exception) when (IsPartialUpdate(exception))
        {
            XboxPartnerCommandSupport.WriteGatewayError(
                exception, result,
                "The details were changed, but the members might not have been replaced. Check them, and if they "
                + "differ, run the update again with only --members-file.",
                exception.CorrelationId ?? correlationId);
            WriteNotes(recovery);
            return XboxPartnerCommandSupport.OutcomeUnknownExitCode;
        }
        catch (XboxPartnerApiException exception) when (IsUpdateNotApplied(exception))
        {
            // The stored audience is unchanged, but a rename might have reached Partner Center's customer group, so
            // it isn't a definite failure. Sending the same update again is safe and brings the two back in line.
            XboxPartnerCommandSupport.WriteGatewayError(
                exception, result,
                "The change might not have been applied. Run the same command again, which is safe to repeat.",
                exception.CorrelationId ?? correlationId);
            WriteNotes(recovery);
            return XboxPartnerCommandSupport.OutcomeUnknownExitCode;
        }
        catch (XboxPartnerApiException exception) when (describe?.Invoke(exception) is { } diagnosis)
        {
            XboxPartnerCommandSupport.WriteGatewayError(
                exception, result, diagnosis, exception.CorrelationId ?? correlationId, showDetail: true);
            return 1;
        }
        catch (XboxPartnerApiException exception) when (DescribeNotWritten(exception, notWritten, readCommand) is { } diagnosis)
        {
            XboxPartnerCommandSupport.WriteGatewayError(exception, result, diagnosis, exception.CorrelationId ?? correlationId);
            return 1;
        }
        catch (Exception exception) when (sent
            && (XboxPartnerCommandSupport.IsUncertainSubmission(exception) || IsCreateInProgress(exception)))
        {
            ErrorWriter.WriteWarning(unknownOutcome, Console.Error);
            WriteNotes(recovery);
            WriteUnknownOutcomeError(exception, result, cancellationToken, correlationId);
            return XboxPartnerCommandSupport.OutcomeUnknownExitCode;
        }

        Write(audience, OutputOptions.From(result));
        return written?.Invoke(audience) ?? 0;
    }

    private const string AudienceNotCreated = "the audience wasn't created";

    private const string AudienceNotChanged = "the audience wasn't changed";

    /// <summary>
    /// The explanation of a failure the service reports only when the write didn't reach Partner Center
    /// or was refused, or null for any other failure. <paramref name="notWritten"/> says what didn't happen,
    /// such as <c>the audience wasn't created</c>.
    /// </summary>
    private static string? DescribeNotWritten(XboxPartnerApiException exception, string notWritten, string? readCommand) =>
        ((int)exception.StatusCode, TestAccountCommandFactory.ReadProblemString(exception.ResponseBody, "code")) switch
        {
            (502, "downstream_request_rejected") =>
                $"Partner Center rejected the request, so {notWritten}.",
            (502, "audience_update_preflight_failed") =>
                $"The audience couldn't be checked before the change, so {notWritten}. Try again later.",
            (503, "audience_write_not_available") =>
                $"Audience changes aren't available right now, so {notWritten}. Try again later.",
            (504, "audience_write_not_sent") =>
                $"The request timed out before it reached Partner Center, so {notWritten}. Try again.",
            (403, "audience_write_forbidden" or "playtest_access_not_enabled") =>
                $"Playtests aren't enabled for this seller, or audience changes aren't available for it, so "
                + $"{notWritten}.",
            (403, "audience_permission_denied") =>
                $"You don't have Partner Center's customer groups Write permission for this seller, so "
                + $"{notWritten}. Ask a manager of the Partner Center account for access, or pass --seller-id if you "
                + "meant another seller.",
            (409, "audience_write_rejected") when notWritten == AudienceNotChanged =>
                "Partner Center rejected the change, so the audience wasn't changed. It may have conflicted with "
                + "another change. Rerun with --verbose to see the service's reason.",
            (409, "audience_write_rejected") =>
                "Partner Center rejected the request. If this was a retry with the same idempotency key, an audience "
                + "might have been left only partly created. Contact support if it's there but unusable, and don't retry "
                + $"with a new key until you've checked. To check, run: {readCommand ?? "xbox audience list"}",
            (412, "audience_version_conflict") =>
                $"The audience changed after its etag was read, so {notWritten}. Run '{readCommand ?? "xbox audience get"}' "
                + "to read it again, check that your change still applies, and retry.",
            (409, "audience_name_exists") =>
                $"The seller already has an audience with that name, so {notWritten}. Use another name.",
            (400, "audience_seat_limit_exceeded") =>
                $"The members are more than the audience's seat limit allows, so {notWritten}.",
            (422, "idempotency_key_reused") =>
                $"That idempotency key was already used for a different audience, so {notWritten}. "
                + "Use a new key.",
            _ => null,
        };

    private static void WriteNotes(IReadOnlyList<string> notes)
    {
        var log = StepLog.Start();
        foreach (var note in notes)
        {
            log.Note(note);
        }
    }

    private static bool IsPartialUpdate(XboxPartnerApiException exception) =>
        TestAccountCommandFactory.ReadProblemString(exception.ResponseBody, "code") == "audience_partially_updated";

    private static bool IsUpdateNotApplied(XboxPartnerApiException exception) =>
        exception.StatusCode == HttpStatusCode.ServiceUnavailable
        && TestAccountCommandFactory.ReadProblemString(exception.ResponseBody, "code") == "audience_update_not_applied";

    // Another request with the same idempotency key is still creating the audience, so it might exist.
    private static bool IsCreateInProgress(Exception exception) =>
        exception is XboxPartnerApiException { StatusCode: HttpStatusCode.Conflict } api
        && TestAccountCommandFactory.ReadProblemString(api.ResponseBody, "code") == "audience_create_in_progress";

    // Unlike WriteRequestError, never writes an unreadable response, which can hold the audience's members.
    private static void WriteUnknownOutcomeError(
        Exception exception, ParseResult result, CancellationToken cancellationToken, string correlationId)
    {
        switch (exception)
        {
            case XboxPartnerApiException api:
                XboxPartnerCommandSupport.WriteGatewayError(api, result, correlationId: api.CorrelationId ?? correlationId);
                break;
            case XboxPartnerResponseException response:
                XboxPartnerCommandSupport.WriteError(
                    $"The response could not be read: {TerminalText.SingleLine(response.Message)}",
                    response.CorrelationId ?? correlationId);
                break;
            default:
                XboxPartnerCommandSupport.WriteRequestError(exception, result, cancellationToken, correlationId);
                break;
        }
    }

    private static Argument<string> CreateAudienceIdArgument()
    {
        var audienceId = new Argument<string>("audience-id")
        {
            Description = "Audience ID, a GUID as audience list writes it, such as 11111111-2222-3333-4444-555555555555.",
        };
        audienceId.Validators.Add(argument =>
        {
            if (argument.Tokens.Count == 0)
            {
                return;
            }

            var value = argument.Tokens[0].Value;
            if (string.IsNullOrWhiteSpace(value))
            {
                argument.AddError("Invalid audience ID: it can't be empty.");
            }
            else if (!XboxPartnerClient.IsAudienceId(value))
            {
                argument.AddError($"Invalid audience ID '{value}': audience commands take a Playtest audience GUID, such as 11111111-2222-3333-4444-555555555555. Numeric customer group IDs aren't supported.");
            }
        });
        return audienceId;
    }

    private static Option<string> CreateNameOption(string description)
    {
        var option = new Option<string>("--name") { HelpName = "text", Description = description };
        option.Validators.Add(result =>
        {
            if (result.Tokens.Count == 0)
            {
                return;
            }

            var value = result.Tokens[0].Value;
            if (string.IsNullOrWhiteSpace(value))
            {
                result.AddError("Invalid --name: it can't be empty.");
            }
            else if (value.Length > MaxNameLength)
            {
                result.AddError($"Invalid --name: it can't be longer than {MaxNameLength} characters.");
            }
        });
        return option;
    }

    private static Option<string?> CreateMembersFileOption(string description)
    {
        var option = new Option<string?>("--members-file") { HelpName = "path", Description = description };
        option.Validators.Add(result =>
        {
            if (result.Tokens.Count > 0 && string.IsNullOrWhiteSpace(result.Tokens[0].Value))
            {
                result.AddError("Invalid --members-file: the path can't be empty.");
            }
        });
        return option;
    }

    private static Option<bool> CreateConfirmOption(string description) =>
        new("--confirm", "--yes", "-y") { Description = description };

    private static bool IsConfirmed(ParseResult result, Option<bool> confirm) =>
        result.GetResult(confirm) is { Implicit: false }
            ? result.GetValue(confirm)
            : result.GetValue(Program.ConfirmOption);

    private static string CountMembers(int count) => count == 1 ? "1 member" : $"{count} members";

    /// <summary>
    /// Reads a members file: strict UTF-8, or UTF-16 with a byte order mark, one member per line, each
    /// trimmed, with blank lines and repeats (ignoring case) dropped and case kept. Lines that aren't plain
    /// email addresses are refused, before the member limit is checked. Errors name the file and line
    /// numbers, never its contents.
    /// </summary>
    internal static IReadOnlyList<string> ReadMembersFile(string path)
    {
        var shown = TerminalText.SingleLine(path);
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException)
        {
            throw new IOException($"The members file '{shown}' could not be read: {TerminalText.SingleLine(exception.Message)}", exception);
        }

        // Windows PowerShell 5.1 redirects output to a file as UTF-16 with a byte order mark.
        Encoding encoding = bytes.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE })
            ? new UnicodeEncoding(bigEndian: false, byteOrderMark: true, throwOnInvalidBytes: true)
            : bytes.AsSpan().StartsWith(new byte[] { 0xFE, 0xFF })
                ? new UnicodeEncoding(bigEndian: true, byteOrderMark: true, throwOnInvalidBytes: true)
                : new UTF8Encoding(encoderShouldEmitUTF8Identifier: true, throwOnInvalidBytes: true);
        var preamble = encoding.Preamble;
        var start = bytes.AsSpan().StartsWith(preamble) ? preamble.Length : 0;
        string text;
        try
        {
            text = encoding.GetString(bytes, start, bytes.Length - start);
        }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException($"The members file '{shown}' isn't valid UTF-8 or UTF-16 text.", exception);
        }

        var members = new List<string>();
        var problems = new List<string>();
        var lines = text.Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var member = lines[index].Trim();
            if (member.Length == 0)
            {
                continue;
            }

            var lineNumber = index + 1;
            members.Add(member);
            if (member.EnumerateRunes().Any(r => Rune.GetUnicodeCategory(r) == UnicodeCategory.Format))
            {
                problems.Add($"line {lineNumber}: has an invisible character");
            }
            // MailAddress parses "Name <address>" too, so the address must be the whole line.
            else if (!MailAddress.TryCreate(member, out var address) || address.Address != member)
            {
                problems.Add($"line {lineNumber}: not a plain email address");
            }
        }

        if (problems.Count > 0)
        {
            var message = new List<string> { $"The members file '{shown}' has lines to fix, so nothing was sent:" };
            message.AddRange(problems.Take(MaxListedProblems).Select(problem => "  " + problem));
            if (problems.Count > MaxListedProblems)
            {
                message.Add($"  and {problems.Count - MaxListedProblems} more");
            }

            throw new InvalidDataException(string.Join(Environment.NewLine, message));
        }

        members = members.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (members.Count > MaxMembers)
        {
            throw new InvalidDataException(
                $"The members file '{shown}' lists {members.Count} members; an audience can have at most {MaxMembers}.");
        }

        return members;
    }
}
