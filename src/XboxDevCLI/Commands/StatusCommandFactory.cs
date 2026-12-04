// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Identity.Client;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

internal static class StatusCommandFactory
{
    /// <summary>
    /// Builds the <c>status</c> command, which reports the signed-in developer identity.
    /// Rows a person reads are the default; <c>--output json</c> or <c>json-compact</c> emits
    /// machine-readable JSON for agents. The PlayFab title and other context values are reported
    /// by <c>context get</c>, not here.
    /// </summary>
    public static Command Create() =>
        Create(Program.GetAuthentication);

    /// <summary><see cref="Create()"/> with the sign-in service supplied, for tests.</summary>
    internal static Command Create(Func<ParseResult, AuthenticationService> authFactory)
    {
        var command = new Command("status", "Show the signed-in account and when its token expires");

        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            var asJson = OutputOptions.IsJsonRequested(parseResult);
            var compact = OutputOptions.From(parseResult).IsCompact;

            // A failure to read the sign-in settings or the token cache is reported by the error
            // boundary in this command's format (FormatError), and exits 1. Only an account that
            // isn't in a readable cache is signed out.
            var authService = authFactory(parseResult);
            if (authService.IsAutomation)
            {
                return await WriteServicePrincipalStatusAsync(authService, asJson, compact, cancellationToken);
            }

            var account = await authService.GetCachedAccountAsync(cancellationToken);
            if (account == null)
            {
                if (asJson)
                {
                    Console.WriteLine(SerializeStatus(new { signedIn = false }, compact));
                    return 0;
                }

                WriteRows(
                [
                    StatusRow.Field("Account", "Not signed in"),
                    StatusRow.Field(string.Empty, Line.Styled(
                        $"Run '{CliIdentity.CommandName} auth login' to sign in.",
                        StyleNames.GridDetail)),
                ]);
                return 0;
            }

            AuthenticationResult? token = null;
            try
            {
                token = await authService.AcquireTokenSilentAsync(cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Account is known; omit token-derived fields rather than failing the status read.
                // Cancellation propagates so an interrupted status never reports success.
            }

            if (asJson)
            {
                var payload = new
                {
                    signedIn = true,
                    username = account.Username,
                    homeAccountId = account.HomeAccountId?.Identifier,
                    environment = account.Environment,
                    tenantId = token?.TenantId,
                    tokenType = token?.TokenType,
                    tokenExpiresAt = token?.ExpiresOn,
                    scopes = token?.Scopes?.ToArray(),
                };
                Console.WriteLine(SerializeStatus(payload, compact));
                return 0;
            }

            List<StatusRow> rows = [StatusRow.Field("Account", Line.Plain(account.Username).In(StyleNames.GridValueSubject))];
            if (token != null)
            {
                rows.Add(StatusRow.Field("Tenant ID", token.TenantId));
                rows.Add(StatusRow.Field("Expires", Expires(token.ExpiresOn)));
            }

            WriteRows(rows);
            return 0;
        });

        return command
            .FormatsErrors(FormatError, FormatJsonError)
            .WithMetadata(new CommandMetadata(
                Output:
                    "The signed-in account, its tenant, and when its token expires, or the service principal in a "
                    + "service-principal mode. --output json writes signedIn, username, tenantId, tokenExpiresAt, and "
                    + "scopes; in a service-principal mode, authenticationMode, appId, objectId, and roles replace username.",
                Examples:
                [
                    new("Show who is signed in", "xbox auth status"),
                    new("Show the status as JSON", "xbox auth status --output json"),
                ],
                Terminal: TerminalView.Rendered));
    }

    /// <summary>
    /// How a failure before the status is known is worded on stderr, naming the selected
    /// service-principal mode. stdout stays empty and the exit code is 1, so a failure is never
    /// read as signed out.
    /// </summary>
    private static string FormatError(ParseResult parseResult, string message)
    {
        var invocation = Program.GetInvocation(parseResult);
        return invocation.IsAutomationSelected
            ? $"Failed to retrieve status in '{invocation.AuthenticationModeName}' mode: {message}"
            : $"Failed to retrieve status: {message}";
    }

    /// <summary>
    /// A failure before the status is known, for JSON output: see <see cref="ErrorJson"/>.
    /// </summary>
    private static string FormatJsonError(ParseResult parseResult, string message, bool compact)
    {
        var invocation = Program.GetInvocation(parseResult);
        return ErrorJson(invocation.IsAutomationSelected ? invocation.AuthenticationModeName : null, message, compact);
    }

    /// <summary>
    /// A failure before the status is known as JSON: <c>signedIn</c> false, the selected
    /// service-principal mode in <c>authenticationMode</c> when there is one, and the
    /// <c>error</c>.
    /// </summary>
    private static string ErrorJson(string? authenticationMode, string error, bool compact) =>
        authenticationMode is null
            ? SerializeStatus(new { signedIn = false, error }, compact)
            : SerializeStatus(new { signedIn = false, authenticationMode, error }, compact);

    /// <summary>
    /// Reports a service-principal mode by acquiring an app-only token and describing it from its
    /// claims. The raw token is never printed. A failed acquisition exits 1, with the error on
    /// stderr and nothing on stdout.
    /// </summary>
    private static async Task<int> WriteServicePrincipalStatusAsync(
        AuthenticationService authService,
        bool asJson,
        bool compact,
        CancellationToken cancellationToken)
    {
        var mode = authService.SelectedModeName;
        AuthenticationResult token;
        try
        {
            token = (await authService.AcquireTokenSilentAsync(cancellationToken))
                ?? throw new InvalidOperationException("No access token was returned.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!ErrorWriter.TryWriteJson(Console.Error, compact => ErrorJson(mode, ex.Message, compact)))
            {
                ErrorWriter.WriteMessage($"Failed to acquire a token in '{mode}' mode: {TerminalText.Message(ex.Message)}", Console.Error);
            }

            return 1;
        }

        var claims = AccessTokenClaims.TryDecode(token.AccessToken);
        if (asJson)
        {
            Console.WriteLine(SerializeStatus(new
            {
                signedIn = true,
                authenticationMode = mode,
                principalType = claims?.PrincipalType ?? "unknown",
                tenantId = claims?.TenantId ?? token.TenantId,
                appId = claims?.AppId,
                objectId = claims?.ObjectId,
                audience = claims?.Audience,
                roles = claims?.Roles.ToArray() ?? [],
                tokenType = token.TokenType,
                tokenExpiresAt = token.ExpiresOn,
                scopes = token.Scopes?.ToArray(),
            }, compact));
            return 0;
        }

        WriteRows(
        [
            StatusRow.Field("Mode", mode),
            StatusRow.Field("Principal", claims?.PrincipalType ?? "unknown"),
            StatusRow.Field("App ID", OrMissing(claims?.AppId).In(StyleNames.GridValueSubject)),
            StatusRow.Field("Object ID", OrMissing(claims?.ObjectId)),
            StatusRow.Field("Tenant ID", OrMissing(claims?.TenantId ?? token.TenantId)),
            StatusRow.Field("Roles", claims is { Roles.Count: > 0 }
                ? Line.Join(claims.Roles.Select(role => (Line?)role))
                : TerminalValues.Missing),
            StatusRow.Field("Expires", Expires(token.ExpiresOn)),
        ]);
        return 0;
    }

    /// <summary>Writes <paramref name="rows"/> to stdout as a grid, for the auth commands' results.</summary>
    internal static void WriteRows(IEnumerable<StatusRow> rows) =>
        ResultWriter.WriteTerminal(new StatusGrid(rows).ToRenderable(ResultWriter.Unicode(Console.Out)), Console.Out);

    /// <summary>When a token expires, in UTC, as terminal output shows times.</summary>
    internal static Line Expires(DateTimeOffset expiresOn) =>
        TerminalValues.Time(JsonSerializer.SerializeToElement(expiresOn));

    private static Line OrMissing(string? value) =>
        string.IsNullOrEmpty(value) ? TerminalValues.Missing : Line.Plain(value);

    /// <summary>
    /// Serializes a status payload as JSON. <paramref name="compact"/> selects single-line output.
    /// </summary>
    private static string SerializeStatus(object payload, bool compact)
    {
        return JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            WriteIndented = !compact,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
    }
}
