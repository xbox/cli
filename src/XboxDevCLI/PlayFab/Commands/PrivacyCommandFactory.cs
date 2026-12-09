// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.CommandLine;
using XboxDevCLI.PlayFab.Generated.Admin;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;
using static XboxDevCLI.PlayFab.Commands.PlayFabCommandHelper;

namespace XboxDevCLI.PlayFab.Commands;

/// <summary>
/// Creates the <c>playfab privacy</c> command group for master-player-account privacy operations:
/// <list type="bullet">
///   <item><c>export</c> — queues a full data export of a master player account via
///   <c>/Admin/ExportMasterPlayerData</c> and returns a job receipt id.</item>
///   <item><c>played-titles</c> — lists the titles a player has played via
///   <c>/Admin/GetPlayedTitleList</c>.</item>
/// </list>
/// Both endpoints take only a <c>--playfab-id</c>. <c>export</c> merely <em>queues</em> the export
/// (PlayFab emails a download link to the title's notification address when the dump is ready); the
/// bundled PlayFab metadata exposes no job-status endpoint, so there is no <c>--wait</c>/poll option.
/// </summary>
internal static class PrivacyCommandFactory
{
    private const string PlayFabExportGuideUrl =
        "https://learn.microsoft.com/gaming/playfab/data-analytics/privacy-compliance/gdpr-exporting-player-data";

    public static Command Create()
    {
        var privacy = new Command(
            "privacy",
            "Master-player-account privacy operations (data export, played-title list).");
        privacy.Subcommands.Add(CreateExportCommand());
        privacy.Subcommands.Add(CreatePlayedTitlesCommand());
        return privacy;
    }

    #region export

    private static Command CreateExportCommand()
    {
        var playFabIdOption = PlayFabIdRequired();

        var command = new Command(
            "export",
            "Queue an export of a player's data")
        {
            playFabIdOption,
        };
        var playerOptions = PlayerOptions.AddTo(command, playFabIdOption);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            playerOptions.WithClientAsync(parseResult, cancellationToken, (client, playFabId, output, stdout, stderr, cancellationToken) =>
                RunExportAsync(
                    client,
                    playFabId,
                    output, stdout, stderr,
                    cancellationToken)));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: ["/Admin/ExportMasterPlayerData"],
            Details:
                "PlayFab emails a download link to the notification email address configured for the " +
                "title; the CLI doesn't return the data. The export holds the player's data from every " +
                "title of the publisher they played. It can't be recalled once queued.",
            Output: "That the export is queued, and its job receipt ID. --output json writes JobReceiptId.",
            Terminal: TerminalView.Outcome(
                context => StatusRow.Outcome(
                    "Queued",
                    "Export",
                    context.ParseResult is { } parseResult && playerOptions.PlayFabId(parseResult) is { } playFabId ? $"player {playFabId}" : null),
                context => [StatusRow.Field("Job receipt", TerminalValues.Text(context.Payload, nameof(ExportMasterPlayerDataResult.JobReceiptId)))]),
            Examples:
            [
                new("Queue an export of a player's data", "xbox playfab privacy export --playfab-id PLAYER123 --playfab-title-id ABC123"),
            ],
            LearnMore:
            [
                "PlayFab's export guide: " + PlayFabExportGuideUrl,
            ]));
    }

    /// <summary>
    /// Action for <c>privacy export</c>: queues a master-player-data export via
    /// <c>/Admin/ExportMasterPlayerData</c> and writes the <c>JobReceiptId</c> result.
    /// </summary>
    /// <remarks>
    /// <c>ExportMasterPlayerData</c> is not in the catastrophic hard-gated set (only
    /// <c>Delete*</c>/<c>Shutdown*</c> are), so this deliberately does <b>not</b> pass
    /// <c>confirmedDestructive: true</c>; the export only queues a read-out of existing data and
    /// does not delete or mutate the account.
    /// </remarks>
    internal static async Task<int> RunExportAsync(
        PlayFabApiClient client, string playFabId,
        OutputOptions output, TextWriter stdout, TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var request = new ExportMasterPlayerDataRequest { PlayFabId = playFabId };
        return await RunAsync(client, "/Admin/ExportMasterPlayerData", request, output, stdout, stderr, cancellationToken: cancellationToken);
    }

    #endregion

    #region played-titles

    private static Command CreatePlayedTitlesCommand()
    {
        var playFabIdOption = PlayFabIdRequired();

        var command = new Command(
            "played-titles",
            "List the titles a player has played")
        {
            playFabIdOption,
        };
        var playerOptions = PlayerOptions.AddTo(command, playFabIdOption);

        command.SetAction((ParseResult parseResult, CancellationToken cancellationToken) =>
            playerOptions.WithClientAsync(parseResult, cancellationToken, (client, playFabId, output, stdout, stderr, cancellationToken) =>
                RunPlayedTitlesAsync(
                    client,
                    playFabId,
                    output, stdout, stderr,
                    cancellationToken)));

        return command.WithMetadata(new CommandMetadata(
            ApiPaths: ["/Admin/GetPlayedTitleList"],
            Output: "The PlayFab title ID of each title the player has played. --output json writes a TitleIds array.",
            Terminal: TerminalView.Collection(
                nameof(GetPlayedTitleListResult.TitleIds),
                "title",
                new TerminalColumn("TITLE ID", TerminalValues.Text, 32)),
            Examples:
            [
                new("List the titles a player has played", "xbox playfab privacy played-titles --playfab-id PLAYER123"),
                new("List the titles played by the player with a Nintendo Service Account ID", "xbox playfab privacy played-titles --player nintendo/0123456789abcdef"),
            ]));
    }

    /// <summary>
    /// Action for <c>privacy played-titles</c>: lists the titles the player has played via
    /// <c>/Admin/GetPlayedTitleList</c>.
    /// </summary>
    internal static async Task<int> RunPlayedTitlesAsync(
        PlayFabApiClient client, string playFabId,
        OutputOptions output, TextWriter stdout, TextWriter stderr,
        CancellationToken cancellationToken)
    {
        var request = new GetPlayedTitleListRequest { PlayFabId = playFabId };
        return await RunAsync(client, "/Admin/GetPlayedTitleList", request, output, stdout, stderr, cancellationToken: cancellationToken);
    }

    #endregion
}
