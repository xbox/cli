// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using Microsoft.Extensions.Configuration;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Presentation;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

internal static class LoginCommandFactory
{
    public static Command Create() => Create(Program.GetAuthentication);

    internal static Command Create(Func<ParseResult, AuthenticationService> authenticationServiceFactory)
    {
        var command = new Command("login", "Sign in with Microsoft Entra ID");

        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            var authService = authenticationServiceFactory(parseResult);
            if (authService.IsAutomation)
            {
                ErrorWriter.WriteMessage(authService.GetNotApplicableMessage("login"), Console.Error);
                return 1;
            }

            if (parseResult.GetValue(TerminalPrompt.NoInputOption))
            {
                ErrorWriter.WriteMessage(
                    "Signing in opens a browser, so 'auth login' can't run with --no-input. Run it again without --no-input.",
                    Console.Error);
                return 1;
            }

            var result = await authService.LoginAsync(cancellationToken);
            StatusCommandFactory.WriteRows(
            [
                StatusRow.Outcome("Signed in", Line.Plain(result.Account.Username)),
                StatusRow.Field("Expires", StatusCommandFactory.Expires(result.ExpiresOn)),
            ]);
            return 0;
        });

        return command
            .FormatsErrors((_, message) => $"Login failed: {message}")
            .WithMetadata(new CommandMetadata(
                Details: "Opens your browser to sign in, and replaces any account already signed in.",
                Output: "The account signed in, and when its token expires.",
                WritesText: true,
                Examples: [new("Sign in", "xbox auth login")],
                Terminal: TerminalView.Rendered));
    }
}
