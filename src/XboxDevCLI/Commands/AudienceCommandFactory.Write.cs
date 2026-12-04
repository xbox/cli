// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Globalization;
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
        var membersFile = CreateMembersFileOption(
            "File listing the members, one email address per line, up to 1,000. Default: no members.");
        var confirm = CreateConfirmOption("Create without asking first.");
        var seller = XboxPartnerCommandSupport.CreateSellerIdOption();
        var baseUrl = XboxPartnerCommandSupport.CreateBaseUrlOption();
        var command = new Command("create", "Create a known-user audience")
        {
            name, membersFile, confirm, seller, baseUrl,
        };
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            ExecuteAsync(
                result, seller, baseUrl, clientFactory,
                async (client, url, sellerId) =>
                {
                    var audienceName = result.GetValue(name)!;
                    var members = result.GetValue(membersFile) is { } path ? ReadMembersFile(path) : [];
                    if (!await ChangeSteps.ConfirmAsync(
                        IsConfirmed(result, confirm),
                        dependencies.Prompt,
                        [
                            StatusRow.Done(
                                "Audience",
                                Line.Plain(audienceName).In(StyleNames.GridValueSubject),
                                Line.Join(["User", CountMembers(members.Count)])),
                        ],
                        ChangeSteps.Question("Create", audienceName),
                        "No audience was created.",
                        cancellationToken))
                    {
                        return 1;
                    }

                    var recovery = XboxPartnerCommandSupport.BuildRecoveryCommand(
                        result,
                        XboxPartnerCommandSupport.ForTerminal(audienceName) == audienceName
                            ? $"audience list --name {ShellQuoting.Quote(audienceName)}"
                            : "audience list",
                        sellerId);
                    return await WriteAsync(
                        result,
                        "Creating audience",
                        "created",
                        $"Audience creation was interrupted or its response could not be verified; it is unknown whether "
                            + $"the audience '{XboxPartnerCommandSupport.ForTerminal(audienceName)}' was created.",
                        $"Don't run the create again until you've checked. An audience with the same name is only a hint, "
                            + $"because names don't have to be unique. To look for it, run: {recovery}",
                        (correlationId, onSending) => client.CreateAudienceAsync(
                            url, sellerId, audienceName, members, correlationId, cancellationToken, onSending),
                        cancellationToken);
                },
                cancellationToken));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.RemoteMutation,
            Stage: CommandStage.Experimental,
            Details:
                "Only Partner Center can delete an audience. Needs Partner Center's customer groups Write permission " +
                "for the seller.",
            Output:
                "The new audience's name, how many members it has, its type, and its ID. --output json writes the " +
                "audience as audience get does, with name, id, members, dnaTags, sellerId, groupType, and groupUsage.",
            Examples:
            [
                new("Create an audience from a members file", "xbox audience create --name \"Nod Arena testers\" --members-file testers.txt --seller-id 1234567"),
                new("Create an audience with no members", "xbox audience create --name \"Nod Arena testers\" --seller-id 1234567"),
            ],
            ExitCodes:
            [
                new(0, "Created."),
                new(1, "Not created: the request was rejected, or nothing was sent."),
                new(3, "Sent, but the outcome is unknown. stderr gives a command to check it."),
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
        var membersFile = CreateMembersFileOption(
            "File listing every member, one email address per line, up to 1,000. An empty file removes every member.");
        var confirm = CreateConfirmOption("Update without asking first.");
        var dryRun = new Option<bool>("--dry-run")
        {
            Description = "Show the changes, without making them.",
        };
        var seller = XboxPartnerCommandSupport.CreateSellerIdOption();
        var baseUrl = XboxPartnerCommandSupport.CreateBaseUrlOption();
        var command = new Command("update", "Rename a known-user audience or replace its member list")
        {
            audienceId, name, membersFile, confirm, dryRun, seller, baseUrl,
        };
        command.Validators.Add(commandResult =>
        {
            if (commandResult.GetResult(name) is null && commandResult.GetResult(membersFile) is null)
            {
                commandResult.AddError("Pass --name, --members-file, or both: there's nothing to change.");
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
                    var id = result.GetValue(audienceId)!;
                    var newName = result.GetValue(name);
                    var members = result.GetValue(membersFile) is { } path ? ReadMembersFile(path) : null;
                    var confirmed = IsConfirmed(result, confirm);
                    var prompt = dependencies.Prompt;
                    var target = $"audience {XboxPartnerCommandSupport.ForTerminal(id)} under seller "
                        + XboxPartnerCommandSupport.ForTerminal(sellerId);
                    IEnumerable<StatusRow> rows;
                    string? currentName = null;

                    // Only a dry run or a terminal prompt reads the audience, so members are shown
                    // only where they were asked for, never in a script's stderr.
                    if (preview || (!confirmed && prompt.IsInteractive))
                    {
                        Program.WriteVerbose(result.GetValue(Program.VerboseOption),
                            () => $"Reading {target} to preview the update.");
                        JsonObject current;
                        using (RequestProgress.Start("Reading audience"))
                        {
                            current = await client.GetAudienceAsync(url, sellerId, id, cancellationToken);
                        }

                        var changes = UpdatePreview.From(id, current, newName, members);
                        if (preview)
                        {
                            Write(changes.ToJson(), OutputOptions.From(result) with { Terminal = DryRunView });
                            StepLog.Start().Note($"Dry run: {target} wasn't changed.");
                            return 0;
                        }

                        rows = changes.Describe(current);
                        currentName = changes.CurrentName;
                    }
                    else
                    {
                        rows = DescribeUpdateWithoutReading(id, newName, members);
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

                    var recovery = XboxPartnerCommandSupport.BuildRecoveryCommand(
                        result,
                        XboxPartnerCommandSupport.ForTerminal(id) == id
                            ? $"audience get {ShellQuoting.Quote(id)}"
                            : "audience list",
                        sellerId);
                    return await WriteAsync(
                        result,
                        "Updating audience",
                        "changed",
                        "Audience update was interrupted or its response could not be verified; it is unknown whether "
                            + $"audience {XboxPartnerCommandSupport.ForTerminal(id)} was changed.",
                        $"To check its stored name and members, run: {recovery}",
                        (correlationId, onSending) => client.UpdateAudienceAsync(
                            url, sellerId, id, newName, members, correlationId, cancellationToken, onSending),
                        cancellationToken);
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
                "The updated audience's name, how many members it has, its type, and its ID; with --dry-run, the new " +
                "name and the members added and removed. --output json writes the audience as audience get does, or " +
                "with --dry-run, its id, name, and members.",
            Examples:
            [
                new("Show what replacing the members would change", "xbox audience update 1152921504606846976 --members-file testers.txt --seller-id 1234567 --dry-run"),
                new("Replace the members", "xbox audience update 1152921504606846976 --members-file testers.txt --seller-id 1234567"),
                new("Rename an audience", "xbox audience update 1152921504606846976 --name \"Nod Arena beta testers\" --seller-id 1234567"),
            ],
            ExitCodes:
            [
                new(0, "Updated, or the changes shown with --dry-run."),
                new(1, "Not updated: the request was rejected, or nothing was sent."),
                new(3, "Sent, but the outcome is unknown. stderr gives a command to check it."),
            ],
            Table: XboxPartnerCommandSupport.AudienceDetailTableView,
            Terminal: Changed("Updated")));
    }

    /// <summary>
    /// What an update changes when the audience wasn't read: the audience by its ID, its new name, and how many
    /// members replace its own.
    /// </summary>
    private static IEnumerable<StatusRow> DescribeUpdateWithoutReading(
        string id, string? newName, IReadOnlyList<string>? members)
    {
        yield return StatusRow.Done("Audience", Line.Plain(id).In(StyleNames.GridValueSubject));
        if (newName is not null)
        {
            yield return StatusRow.Field("Name", newName);
        }

        if (members is not null)
        {
            yield return members.Count == 0
                ? StatusRow.Field("Members", "None", "Removes every member")
                : StatusRow.Field("Members", CountMembers(members.Count), "Replaces every member");
        }
    }

    /// <summary>What <c>audience update --dry-run</c> would change: the rename, and the members added and removed.</summary>
    private static TerminalView DryRunView { get; } = TerminalView.Rows(context =>
    {
        var preview = context.Payload;
        List<StatusRow> rows = [StatusRow.Field("ID", Text(preview, "id"))];
        if (TerminalValues.Read(preview, "name") is { ValueKind: JsonValueKind.Object })
        {
            rows.Add(StatusRow.Field("Name", Line.Range(Text(preview, "name.current"), Text(preview, "name.new"))));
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
        string? CurrentName,
        string? NewName,
        int CurrentMemberCount,
        IReadOnlyList<string>? NewMembers,
        IReadOnlyList<string> Added,
        IReadOnlyList<string> Removed)
    {
        public static UpdatePreview From(
            string id, JsonObject current, string? newName, IReadOnlyList<string>? newMembers)
        {
            List<string> currentMembers = newMembers is null ? [] : MembersOf(current);
            var newSet = new HashSet<string>(newMembers ?? [], StringComparer.OrdinalIgnoreCase);
            var currentSet = new HashSet<string>(currentMembers, StringComparer.OrdinalIgnoreCase);
            return new UpdatePreview(
                id,
                current["name"]?.GetValue<string>(),
                newName,
                currentMembers.Count,
                newMembers,
                (newMembers ?? []).Where(member => !currentSet.Contains(member)).ToList(),
                currentMembers.Where(member => !newSet.Contains(member)).ToList());
        }

        public JsonObject ToJson()
        {
            var json = new JsonObject { ["id"] = Id };
            if (NewName is not null)
            {
                json["name"] = new JsonObject { ["current"] = CurrentName, ["new"] = NewName };
            }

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

        /// <summary>
        /// The update as rows: the audience as it was read, the rename, and the members added and removed, up to
        /// <see cref="MaxPromptedMembers"/> of each.
        /// </summary>
        public IEnumerable<StatusRow> Describe(JsonObject current)
        {
            yield return StatusRow.Done(
                "Audience",
                Line.Plain(CurrentName ?? Id).In(StyleNames.GridValueSubject),
                Line.Join([current["groupType"]?.GetValue<string>(), CountMembers(MembersOf(current).Count)]));
            if (NewName is not null)
            {
                yield return StatusRow.Field("Name", Line.Range(CurrentName ?? "No name", NewName));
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
        string done,
        string unknownOutcome,
        string recovery,
        Func<string, Action, Task<JsonObject>> write,
        CancellationToken cancellationToken)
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
            StepLog.Start().Note($"Canceled before the request was sent, so the audience wasn't {done}.");
            return 1;
        }
        catch (XboxPartnerApiException exception) when (DescribeNotWritten(exception, done) is { } diagnosis)
        {
            XboxPartnerCommandSupport.WriteGatewayError(exception, result, diagnosis, exception.CorrelationId ?? correlationId);
            return 1;
        }
        catch (Exception exception) when (sent && XboxPartnerCommandSupport.IsUncertainSubmission(exception))
        {
            ErrorWriter.WriteWarning(unknownOutcome, Console.Error);
            StepLog.Start().Note(recovery);
            WriteUnknownOutcomeError(exception, result, cancellationToken, correlationId);
            return XboxPartnerCommandSupport.OutcomeUnknownExitCode;
        }

        Write(ForOutput(audience, "memberCount"), OutputOptions.From(result));
        return 0;
    }

    /// <summary>
    /// The explanation of a failure the service reports only when the write didn't reach Partner Center
    /// or was refused, or null for any other failure.
    /// </summary>
    private static string? DescribeNotWritten(XboxPartnerApiException exception, string done) =>
        ((int)exception.StatusCode, TestAccountCommandFactory.ReadProblemString(exception.ResponseBody, "code")) switch
        {
            (502, "downstream_request_rejected") =>
                $"Partner Center rejected the request, so the audience wasn't {done}.",
            (502, "audience_update_preflight_failed") =>
                $"The audience couldn't be checked before the change, so it wasn't {done}. Try again later.",
            (503, "audience_write_not_available") =>
                $"Audience changes aren't available right now, so the audience wasn't {done}. Try again later.",
            (504, "audience_write_not_sent") =>
                $"The request timed out before it reached Partner Center, so the audience wasn't {done}. Try again.",
            (403, "audience_write_forbidden" or "playtest_access_not_enabled") =>
                $"Playtests aren't enabled for this seller, or audience changes aren't available for it, so the "
                + $"audience wasn't {done}.",
            (403, "audience_permission_denied") =>
                $"You don't have Partner Center's customer groups Write permission for this seller, so the audience "
                + $"wasn't {done}. Ask a manager of the Partner Center account for access, or pass --seller-id if you "
                + "meant another seller.",
            (409, "audience_write_rejected") when done == "changed" =>
                "Partner Center rejected the change, so the audience wasn't changed. The audience may not be a "
                + "known-user audience (check its groupType with 'xbox audience get'), or the change conflicted with "
                + "another one. Rerun with --verbose to see the service's reason.",
            (409, "audience_write_rejected") =>
                $"Partner Center rejected the request, so the audience wasn't {done}.",
            _ => null,
        };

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
            Description = "Audience ID, exactly as audience list writes it, such as 1152921504606846976.",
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
            else if (XboxPartnerClient.IsDotSegment(value))
            {
                argument.AddError($"Invalid audience ID '{value}': it can't be '.' or '..'.");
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
