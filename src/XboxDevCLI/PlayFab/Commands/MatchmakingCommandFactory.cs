// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.PlayFab.Generated.Multiplayer;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;
using static XboxDevCLI.PlayFab.Commands.PlayFabCommandHelper;

namespace XboxDevCLI.PlayFab.Commands;

/// <summary>
/// Creates the <c>playfab matchmaking</c> command group: reading a title's matchmaking queues.
/// <list type="bullet">
///   <item><c>queue list</c> — <c>ListMatchmakingQueues</c>.</item>
///   <item><c>queue get</c> — <c>GetMatchmakingQueue</c>, by name.</item>
/// </list>
/// </summary>
internal static class MatchmakingCommandFactory
{
    internal const string ListMatchmakingQueuesPath = "/Match/ListMatchmakingQueues";
    internal const string GetMatchmakingQueuePath = "/Match/GetMatchmakingQueue";

    public static Command Create()
    {
        var matchmaking = new Command("matchmaking", "Read the title's matchmaking queues");

        var queue = new Command("queue", "Read matchmaking queues");
        queue.Subcommands.Add(CreateQueueListCommand());
        queue.Subcommands.Add(CreateQueueGetCommand());
        matchmaking.Subcommands.Add(queue);

        return matchmaking;
    }

    private static Command CreateQueueListCommand()
    {
        var command = new Command("list", "List the title's matchmaking queues");

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            WithClientAsync(parseResult, cancellationToken, (client, output, stdout, stderr, cancellationToken) =>
                RunAsync(client, ListMatchmakingQueuesPath, new ListMatchmakingQueuesRequest(), output, stdout, stderr, cancellationToken)));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [ListMatchmakingQueuesPath],
            Output: "A row for each queue, with its name, match sizes, and whether it allocates a server. "
                + "--output json writes MatchMakingQueues.",
            Terminal: TerminalView.Collection(
                nameof(ListMatchmakingQueuesResult.MatchMakingQueues),
                "queue",
                TerminalColumn.Of("NAME", nameof(MatchmakingQueueConfig.Name), 30),
                TerminalColumn.Of("MIN", nameof(MatchmakingQueueConfig.MinMatchSize), 5),
                TerminalColumn.Of("MAX", nameof(MatchmakingQueueConfig.MaxMatchSize), 5),
                TerminalColumn.Of("SERVER", nameof(MatchmakingQueueConfig.ServerAllocationEnabled), 7)),
            Table: new TableView(
                nameof(ListMatchmakingQueuesResult.MatchMakingQueues),
                [
                    new("NAME", nameof(MatchmakingQueueConfig.Name), 30),
                    new("MIN", nameof(MatchmakingQueueConfig.MinMatchSize), 5),
                    new("MAX", nameof(MatchmakingQueueConfig.MaxMatchSize), 5),
                    new("SERVER", nameof(MatchmakingQueueConfig.ServerAllocationEnabled), 7),
                    new("BUILD", nameof(MatchmakingQueueConfig.BuildId), 38),
                ]),
            Examples: [new("List matchmaking queues", "xbox playfab matchmaking queue list")]));
    }

    private static Command CreateQueueGetCommand()
    {
        var queueNameOption = RequiredOption("--queue-name", "Name of the queue.");
        var command = new Command("get", "Get a matchmaking queue's configuration") { queueNameOption };

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            WithClientAsync(parseResult, cancellationToken, (client, output, stdout, stderr, cancellationToken) =>
                RunAsync(client, GetMatchmakingQueuePath, new GetMatchmakingQueueRequest { QueueName = parseResult.GetValue(queueNameOption) }, output, stdout, stderr, cancellationToken)));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: [GetMatchmakingQueuePath],
            Output: "The queue's name, match and ticket sizes, server allocation, and build. "
                + "--output json writes MatchmakingQueue, with its rules.",
            Terminal: TerminalView.RecordAt(
                nameof(GetMatchmakingQueueResult.MatchmakingQueue),
                new TerminalField("Name", nameof(MatchmakingQueueConfig.Name), Subject: true),
                new TerminalField("Min match size", nameof(MatchmakingQueueConfig.MinMatchSize)),
                new TerminalField("Max match size", nameof(MatchmakingQueueConfig.MaxMatchSize)),
                new TerminalField("Max ticket size", nameof(MatchmakingQueueConfig.MaxTicketSize)),
                new TerminalField("Server allocation", nameof(MatchmakingQueueConfig.ServerAllocationEnabled)),
                new TerminalField("Build ID", nameof(MatchmakingQueueConfig.BuildId)),
                new TerminalField("Build alias", $"{nameof(MatchmakingQueueConfig.BuildAliasParams)}.{nameof(BuildAliasParams.AliasId)}")),
            Examples: [new("Get a queue", "xbox playfab matchmaking queue get --queue-name NodArenaRanked")]));
    }
}
