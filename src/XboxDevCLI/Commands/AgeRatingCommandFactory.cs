// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Net;
using System.Text.Json;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Services;
using XboxDevCLI.Telemetry;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

/// <summary>
/// Builds <c>xbox age-rating</c>: a game's age ratings in Partner Center, the level each rating system gave it.
/// </summary>
internal static class AgeRatingCommandFactory
{
    /// <summary>The status of a game whose age ratings questionnaire is done.</summary>
    internal const string CompleteStatus = "Complete";

    public static Command Create()
    {
        var command = new Command("age-rating", "Get the age ratings of a game");
        command.Subcommands.Add(CreateGetCommand());
        return command.Requires(CommandRequirement.Authentication).Calls(ServiceEndpoints.XboxPartner);
    }

    private static Command CreateGetCommand()
    {
        var game = XboxPartnerGameResolver.CreateGameOptions();
        var seller = XboxPartnerCommandSupport.CreateSellerIdOption();
        var baseUrl = XboxPartnerCommandSupport.CreateBaseUrlOption();
        var command = new Command("get", "Get a game's age ratings, a rating for each rating system")
        {
            game.StoreId, game.TitleId, seller, baseUrl,
        };
        command.Validators.Add(result => XboxPartnerGameResolver.RequireOneGame(result, game));
        command.SetAction((ParseResult result, CancellationToken cancellationToken) =>
            GetAsync(result, game, seller, baseUrl, cancellationToken));
        return command.WithMetadata(new CommandMetadata(
            Safety: CommandSafety.ReadOnly,
            Details:
                "Reads the age ratings as they are in Partner Center now. The Microsoft Store shows them only after you " +
                "publish a submission. To change them, complete the age ratings questionnaire in Partner Center.",
            Output:
                "The game's Store ID, the status of its age ratings questionnaire, and each rating system's rating. " +
                "--output json writes its storeId, status, and ageRatings, a ratingSystem and level, such as ESRB and " +
                "ESRB:E, for each rating system. A game that hasn't been rated has one rating, Microsoft:UR. When the " +
                "questionnaire isn't complete, stderr says so.",
            Examples:
            [
                new("Get a game's age ratings", "xbox age-rating get --store-id 9N0000000000"),
                new("Get them as a table, finding the game by its XBOX title ID", "xbox age-rating get --title-id 1234ABCD --output table"),
            ],
            Terminal: AgeRatingsView,
            Table: AgeRatingsTable));
    }

    private static async Task<int> GetAsync(
        ParseResult result,
        XboxPartnerGameResolver.GameOptions game,
        Option<string?> sellerOption,
        Option<string?> baseUrlOption,
        CancellationToken cancellationToken)
    {
        string? storeId = null;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var configuration = Program.GetConfiguration(result);
            var baseUrl = XboxPartnerCommandSupport.ResolveBaseUrl(result, baseUrlOption, configuration);
            using var client = Program.XboxPartnerClientFactory is null
                ? new XboxPartnerClient(configuration, authenticationService: Program.GetAuthentication(result))
                : Program.XboxPartnerClientFactory(configuration);
            var sellerId = await XboxPartnerCommandSupport.GetSellerIdAsync(result, sellerOption)
                .WaitAsync(cancellationToken);
            storeId = await XboxPartnerGameResolver.ResolveStoreIdAsync(
                result, game, client, baseUrl, sellerId, cancellationToken);

            string json;
            using (RequestProgress.Start("Reading age ratings"))
            {
                json = await client.GetAgeRatingsAsync(baseUrl, sellerId, storeId, cancellationToken);
            }

            WriteIncomplete(json, storeId);
            ResultWriter.Write(json, OutputOptions.From(result), Console.Out, Console.Error, envelope: false);
            return 0;
        }
        catch (XboxPartnerApiException exception)
        {
            TelemetryRecorder.RecordError(exception);
            // The formatter already gives a 429's retry advice, and the general 400 advice points to --verbose output
            // this path doesn't write, so both keep only the service's detail.
            string? explanation = DescribeFailure(
                    exception, storeId, storeId is null ? null : XboxPartnerGameResolver.FollowUpOption(result, game, storeId))
                ?? (exception.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.TooManyRequests
                    ? null
                    : XboxPartnerErrorGuidance.DescribeParts(
                        exception, Program.GetInvocation(result).IsAutomationSelected).Diagnosis);
            XboxPartnerCommandSupport.WriteProblem(
                XboxPartnerCommandErrorFormatter.Format(exception, compact: true, explanation), Console.Error);
            return 1;
        }
        // Only a response that couldn't be read, and a request timeout, which cancels without the caller, are reported
        // here. Everything else, including the caller's cancellation, reaches the shared error boundary.
        catch (Exception exception) when (exception is XboxPartnerResponseException
            || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested))
        {
            XboxPartnerCommandSupport.WriteRequestError(exception, result, cancellationToken);
            return 1;
        }
    }

    /// <summary>
    /// Explains a product that isn't a game, a game without age ratings in the seller, and a failed read.
    /// Returns null for other failures, and failures before the game is known, which get the general guidance.
    /// <paramref name="gameOption"/> is how the caller named the game, such as <c>--title-id 1234ABCD</c>.
    /// </summary>
    internal static string? DescribeFailure(XboxPartnerApiException exception, string? storeId, string? gameOption) =>
        storeId is null
            ? null
            : exception.StatusCode switch
            {
                HttpStatusCode.NotFound when XboxPartnerErrorGuidance.IsGameNotFound(exception) =>
                    $"Product {storeId} isn't a game, so it has no age ratings to read. Check {gameOption}.",
                HttpStatusCode.NotFound =>
                    $"No age ratings were found for Store ID {storeId} in your seller. Check {gameOption}. If you belong to "
                    + "several sellers, select the game's seller in Partner Center, and try again.",
                HttpStatusCode.BadGateway =>
                    $"The age ratings of game {storeId} couldn't be read. Try again later.",
                _ => null,
            };

    /// <summary>The age ratings: the game's Store ID and questionnaire status, then a line for each rating system.</summary>
    private static TerminalView AgeRatingsView { get; } = TerminalView.Rows(context =>
    {
        var ratings = context.Payload;
        List<StatusRow> rows =
        [
            StatusRow.Field("Store ID", TerminalValues.Text(ratings, "storeId").In(StyleNames.GridValueSubject)),
            StatusRow.Field("Status", TerminalValues.Text(ratings, "status")),
        ];
        var items = TerminalValues.Read(ratings, "ageRatings") is { ValueKind: JsonValueKind.Array } list
            ? list.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object).ToList()
            : [];
        if (items.Count == 0)
        {
            rows.Add(StatusRow.Field("Ratings", TerminalValues.Missing));
        }

        foreach (var item in items)
        {
            string system = XboxPartnerCommandSupport.ReadString(item, "ratingSystem");
            rows.Add(StatusRow.Field(
                system.Length > 0 ? system : "Rating",
                Level(system, XboxPartnerCommandSupport.ReadString(item, "level"))));
        }

        return rows;
    });

    /// <summary>A row for each rating system, each repeating the game's Store ID and status.</summary>
    private static TableView AgeRatingsTable { get; } = TableView.Record(
    [
        new TableColumn("STORE ID", "storeId", 12),
        new TableColumn("STATUS", "status", 10),
        new TableColumn("RATING SYSTEM", "ageRatings.ratingSystem", 24),
        new TableColumn("LEVEL", "ageRatings.level", 32),
    ]) with
    {
        Expand = "ageRatings",
    };

    // The service prefixes each level with its system, as in ESRB:E; the row's label already names the system.
    private static Line Level(string system, string level)
    {
        if (level.Length == 0)
        {
            return TerminalValues.Missing;
        }

        string prefix = system + ":";
        return system.Length > 0 && level.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && level.Length > prefix.Length
            ? level[prefix.Length..]
            : level;
    }

    /// <summary>Says on stderr when the age ratings questionnaire isn't complete or has no status, so ratings that might not be final stand out.</summary>
    private static void WriteIncomplete(string json, string storeId)
    {
        using var document = JsonDocument.Parse(json);
        string status = XboxPartnerCommandSupport.ReadString(document.RootElement, "status");
        if (status.Length == 0)
        {
            ErrorWriter.WriteWarning(
                $"Partner Center didn't report the status of the age ratings questionnaire of game {storeId}, so its "
                    + $"ratings might not be final. Check it in Partner Center: {AgeRatingsPageUrl(storeId)}",
                Console.Error);
        }
        else if (!string.Equals(status, CompleteStatus, StringComparison.OrdinalIgnoreCase))
        {
            ErrorWriter.WriteWarning(
                $"The age ratings questionnaire of game {storeId} isn't complete ({status}). Complete it in Partner Center: "
                    + AgeRatingsPageUrl(storeId),
                Console.Error);
        }
    }

    /// <summary>The game's Age ratings page in Partner Center, where its questionnaire is filled in.</summary>
    internal static string AgeRatingsPageUrl(string storeId) =>
        $"https://partner.microsoft.com/dashboard/products/{Uri.EscapeDataString(storeId)}/ageratings/summary";
}
