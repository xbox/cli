// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Globalization;
using Microsoft.Extensions.Configuration;
using XboxDevCLI.Output;
using XboxDevCLI.Telemetry;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Services;

/// <summary>
/// Tells a person at a terminal, at most once a day, that a newer stable release is out. The check
/// runs while the command does, and what it found is shown after a command that succeeded.
/// </summary>
internal sealed class UpdateNotice
{
    /// <summary>How long a command that finished waits for a check still running.</summary>
    internal static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(1);

    private const string StateFileName = ".update-checked";
    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    private readonly Task<CliUpdateResult?> _check;

    private UpdateNotice(Task<CliUpdateResult?> check) => _check = check;

    /// <summary>
    /// Starts the check for <paramref name="parseResult"/>'s command when it applies and is due, or
    /// returns null.
    /// </summary>
    internal static UpdateNotice? Start(ParseResult parseResult, IConfiguration configuration) =>
        Applies(
            parseResult,
            configuration,
            Console.IsErrorRedirected,
            TelemetryInstrumentation.IsCi(Environment.GetEnvironmentVariable),
            CliUpdateChecker.CurrentVersion)
            ? Start(
                CliState.GetDefaultDirectory(),
                DateTimeOffset.UtcNow,
                CliUpdateChecker.CurrentVersion,
                () => new HttpClient { Timeout = CliUpdateChecker.CheckTimeout },
                PackageInstallation.DetectCurrent)
            : null;

    /// <summary>
    /// Whether the notice can be shown: at a terminal, outside CI, for a released build, with output
    /// for people, unless it's turned off. Not for <c>xbox upgrade</c>, which reports updates itself,
    /// or <c>xbox completion</c>, which shells run as they start.
    /// </summary>
    internal static bool Applies(
        ParseResult parseResult, IConfiguration configuration, bool errorRedirected, bool ci, string version) =>
        !errorRedirected
        && !ci
        // A value that isn't true or false turns the check off, rather than failing every command.
        && bool.TryParse(configuration["UpdateCheck:Enabled"] ?? bool.TrueString, out var enabled) && enabled
        // A build from source has its commit in its version, and isn't a release to update from.
        && !version.Contains('+', StringComparison.Ordinal)
        && !OutputOptions.IsJsonRequested(parseResult)
        && parseResult.CommandResult.Command.Name is not ("upgrade" or "completion");

    /// <summary>
    /// Starts the check unless one started in the last day. This one is recorded first, so a GitHub
    /// that can't be reached is asked only once a day.
    /// </summary>
    internal static UpdateNotice? Start(
        string stateDirectory,
        DateTimeOffset now,
        string currentVersion,
        Func<HttpClient> createClient,
        Func<PackageInstallation?> detectInstallation)
    {
        var path = Path.Combine(stateDirectory, StateFileName);
        try
        {
            if (File.Exists(path)
                && DateTimeOffset.TryParse(
                    File.ReadAllText(path), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var last)
                // A check recorded in the future, as when the clock was ahead, doesn't count.
                && last <= now
                && now - last < Interval)
            {
                return null;
            }

            Directory.CreateDirectory(stateDirectory);
            File.WriteAllText(path, now.ToString("O", CultureInfo.InvariantCulture));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        return new UpdateNotice(Task.Run<CliUpdateResult?>(async () =>
        {
            try
            {
                using var client = createClient();
                return await new CliUpdateChecker(client, detectInstallation())
                    .CheckAsync(currentVersion, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The notice is a courtesy, so a check that fails for any reason says nothing.
                return null;
            }
        }));
    }

    /// <summary>
    /// Writes the notice to <paramref name="log"/> when the check found a newer release, waiting at
    /// most <paramref name="wait"/> for a check still running.
    /// </summary>
    internal async Task WriteAsync(StepLog log, TimeSpan wait)
    {
        if (await Task.WhenAny(_check, Task.Delay(wait)).ConfigureAwait(false) != _check
            || await _check.ConfigureAwait(false) is not { UpdateAvailable: true } result)
        {
            return;
        }

        log.WriteLine();
        log.Write(StatusRow.Warning(
            "Update",
            Line.Range(result.CurrentVersion, result.LatestVersion),
            result.PackageManager is null ? "Run xbox upgrade" : "Run xbox upgrade --install"));
    }
}
