// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using Microsoft.Extensions.Configuration;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

internal static class LogoutCommandFactory
{
    public static Command Create() => Create(Program.GetAuthentication);

    internal static Command Create(Func<ParseResult, AuthenticationService> authenticationServiceFactory)
    {
        var command = new Command("logout", "Sign out and clear cached Microsoft Entra credentials");

        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            var authService = authenticationServiceFactory(parseResult);
            if (authService.IsAutomation)
            {
                ErrorWriter.WriteMessage(authService.GetNotApplicableMessage("logout"), Console.Error);
                return 1;
            }

            var result = await authService.LogoutAsync(cancellationToken);

            if (result.RemovedAccountCount == 0)
            {
                StatusCommandFactory.WriteRows([StatusRow.Info("Signed out", "No account was signed in")]);
                return 0;
            }

            var usernames = result.Usernames
                .Where(username => !string.IsNullOrWhiteSpace(username))
                .ToArray();
            var accounts = TerminalValues.Count(result.RemovedAccountCount, "account");
            StatusCommandFactory.WriteRows(
            [
                usernames.Length == 0
                    ? StatusRow.Done("Signed out", accounts)
                    : StatusRow.Done(
                        "Signed out",
                        Line.Join(usernames.Select(username => (Line?)username)).In(StyleNames.GridValueSubject),
                        result.RemovedAccountCount == 1 ? null : accounts),
            ]);
            return 0;
        });

        return command
            .FormatsErrors((_, message) => $"Logout failed: {message}")
            .WithMetadata(new CommandMetadata(
                Output: "The accounts signed out. --output doesn't change it.",
                Examples: ["xbox auth logout"],
                Terminal: TerminalView.Rendered));
    }
}
