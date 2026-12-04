// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Text.Json;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.Services;
using XboxDevCLI.Telemetry;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

internal static class UpgradeCommandFactory
{
    internal static Command Create(
        Func<HttpClient>? createClient = null,
        Func<string>? currentVersion = null,
        Func<PackageInstallation?>? detectInstallation = null,
        PackageUpgrader? upgrader = null)
    {
        var command = new Command("upgrade", "Check for a newer CLI release, and install it through WinGet or Homebrew");
        var check = new Option<bool>("--check")
        {
            Description = "Check without installing. This is the default.",
        };
        var install = new Option<bool>("--install")
        {
            Description = "Install a newer release through WinGet or Homebrew, whichever installed the CLI.",
        };
        command.Options.Add(check);
        command.Options.Add(install);
        command.Validators.Add(result =>
        {
            if (result.GetFlag(check) && result.GetFlag(install))
            {
                result.AddError("--check never installs, so it can't be used with --install.");
            }
        });
        command.WithMetadata(new CommandMetadata(
            Category: HelpCategory.Support,
            Safety: CommandSafety.LocalState,
            Details: "A copy installed another way is never changed. WinGet's update starts once the CLI exits.",
            Output:
                "Whether a newer release is available and, when one is, its release notes and how to update. "
                + "--output json writes schemaVersion, currentVersion, latestVersion, updateAvailable, releaseNotesUrl, "
                + "message, instructions, and packageManager, and with --install, install: the command and its "
                + "status (upToDate, started, or updated).",
            Examples:
            [
                new("Check for a newer release", "xbox upgrade"),
                new("Install a newer release", "xbox upgrade --install"),
                new("Check, and write the result on one line", "xbox upgrade --output json-compact"),
            ],
            LearnMore: [ProjectLinks.Releases, ProjectLinks.InstallationGuide],
            Terminal: TerminalView.Rows(context => Rows(context.Payload))));
        command.SetAction(async (ParseResult parseResult, CancellationToken cancellationToken) =>
        {
            var output = OutputOptions.From(parseResult);
            if (output.IsTable)
            {
                ErrorWriter.WriteMessage(Program.TableUnavailableMessage, Console.Error);
                return 1;
            }
            if (parseResult.GetValue(Program.ConfirmOption))
            {
                ErrorWriter.WriteMessage(
                    "This command doesn't take --confirm/--yes/-y. It installs an update only with --install, and doesn't ask first.",
                    Console.Error);
                return 1;
            }

            var installing = parseResult.GetValue(install);
            var installation = (detectInstallation ?? PackageInstallation.DetectCurrent)();
            if (installing && installation is null)
            {
                ErrorWriter.WriteMessage(
                    "--install updates only a copy in WinGet's or Homebrew's own folders, and this copy isn't in one. "
                        + $"To update it, follow {ProjectLinks.InstallationGuide}",
                    Console.Error);
                return 1;
            }

            CliUpdateResult result;
            try
            {
                using var client = createClient?.Invoke() ?? new HttpClient
                {
                    Timeout = CliUpdateChecker.CheckTimeout,
                };
                result = await new CliUpdateChecker(client, installation).CheckAsync(
                    currentVersion?.Invoke() ?? CliUpdateChecker.CurrentVersion, cancellationToken);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                ErrorWriter.WriteMessage("Update check timed out. Try again later; no installation changes were made.", Console.Error);
                return 1;
            }
            // JsonDocument.Parse(byte[]) accepts a well-formed JSON document even when a
            // string value contains invalid UTF-8 bytes; GetString() on that value is what
            // throws (InvalidOperationException), not the earlier parse call. ArgumentException
            // is included defensively, matching PlayFabApiClient's string-based JsonDocument.Parse
            // call, though the byte-array overload used here does not raise it in practice.
            catch (Exception exception) when (exception is HttpRequestException or IOException or JsonException
                or ArgumentException or InvalidOperationException or InvalidDataException)
            {
                ErrorWriter.WriteMessage($"Update check failed: {NetworkErrors.Describe(exception)}", Console.Error);
                return 1;
            }

            if (installation is null || !installing)
            {
                WriteResult(result, output);
                return 0;
            }

            if (!result.UpdateAvailable)
            {
                WriteResult(result with { Install = new CliInstallResult(installation.UpgradeCommand, "upToDate") }, output);
                return 0;
            }

            return await InstallAsync(result, installation, upgrader ?? PackageUpgrader.Default, output, cancellationToken);
        });
        return command.Requires(CommandRequirement.None);
    }

    /// <summary>
    /// Has <paramref name="installation"/>'s package manager install the newer release
    /// <paramref name="result"/> found, and writes the outcome.
    /// </summary>
    private static async Task<int> InstallAsync(
        CliUpdateResult result,
        PackageInstallation installation,
        PackageUpgrader upgrader,
        OutputOptions output,
        CancellationToken cancellationToken)
    {
        var manager = installation.Manager;
        var log = StepLog.Start();
        log.Write(StatusRow.Warning("Update", Line.Range(result.CurrentVersion, result.LatestVersion), "Newer release available"));

        // WinGet can't replace a running copy, and still records the new version when it fails to.
        // Homebrew deletes the running version's file, which other copies load assemblies from.
        var others = upgrader.OtherRunningCopies();
        if (others.Count > 0)
        {
            ErrorWriter.WriteMessage(
                $"{manager} can't update the CLI while another copy of it runs, and copies with process IDs "
                    + $"{string.Join(", ", others)} are running. Close them, then run 'xbox upgrade --install' again.",
                Console.Error);
            return 1;
        }

        // A package manager started after Ctrl+C would miss it, and run on after the CLI exits.
        cancellationToken.ThrowIfCancellationRequested();
        if (installation.UpgradeAfterExit)
        {
            upgrader.StartAfterExit(installation);
            const string Wait = "Wait for it to finish before you use this terminal or run xbox again.";
            var lag = $"{manager} can get a release hours after GitHub, so it might not have {result.LatestVersion} yet.";
            WriteResult(
                result with
                {
                    Message = $"Started {manager}, which updates the XBOX CLI once this command exits. {Wait} {lag}",
                    Instructions = [],
                    Install = new CliInstallResult(installation.UpgradeCommand, "started"),
                },
                output,
                () =>
                [
                    StatusRow.Outcome("Started", manager, "Updates the CLI once this command exits"),
                    StatusRow.Field(string.Empty, Line.Styled(Wait, StyleNames.GridDetail)),
                    StatusRow.Field(string.Empty, Line.Styled(lag, StyleNames.GridDetail)),
                ]);
            return 0;
        }

        log.Write(StatusRow.Info("Updating", installation.UpgradeCommand));
        int exitCode;
        try
        {
            exitCode = await upgrader.RunAsync(installation, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            log.Write(StatusRow.Warning("Updating", "Canceled"));
            log.Note($"{manager} might still finish or undo the update. Run 'xbox --version' to see which version runs.");
            throw;
        }

        if (exitCode != 0)
        {
            TelemetryRecorder.RecordError(TelemetryErrorTypes.LocalTool);
            ErrorWriter.WriteMessage(
                $"{manager} failed with exit code {exitCode}, and its output is above. To try again, run 'xbox upgrade --install'.",
                Console.Error);
            return 1;
        }

        var installed = upgrader.NewestInstalledVersion(installation);
        if (installed is null || !CliUpdateChecker.IsNewer(installed, result.CurrentVersion))
        {
            TelemetryRecorder.RecordError(TelemetryErrorTypes.LocalTool);
            ErrorWriter.WriteMessage(
                $"{manager} didn't install a newer version. It might not have {result.LatestVersion} yet: a release can reach "
                    + $"{manager} hours after GitHub. Try again later.",
                Console.Error);
            return 1;
        }

        WriteResult(
            result with
            {
                Message = $"{manager} updated the XBOX CLI to {installed}.",
                Instructions = [],
                Install = new CliInstallResult(installation.UpgradeCommand, "updated"),
            },
            output,
            () => [StatusRow.Outcome("Updated", Line.Range(result.CurrentVersion, installed), $"with {manager}")]);
        return 0;
    }

    /// <summary>
    /// Writes <paramref name="result"/> as JSON, or by default as the command's terminal view, or
    /// as <paramref name="rows"/> under the steps the command wrote.
    /// </summary>
    private static void WriteResult(CliUpdateResult result, OutputOptions output, Func<IEnumerable<StatusRow>>? rows = null)
    {
        var json = JsonSerializer.Serialize(result, new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = !output.IsCompact,
        });
        if (!output.IsTerminal)
        {
            Console.Out.WriteLine(json);
        }
        else if (rows is null)
        {
            ResultWriter.Write(json, output, Console.Out, Console.Error, envelope: false);
        }
        else
        {
            ResultWriter.WriteAfterSteps(json, output, rows, Console.Out, Console.Error, envelope: false);
        }
    }

    /// <summary>
    /// The check's result: the version running, and, when a newer one is out, the version, its
    /// release notes, and how to update.
    /// </summary>
    private static IEnumerable<StatusRow> Rows(JsonElement result)
    {
        var current = Text(result, "currentVersion");
        var latest = Text(result, "latestVersion");
        if (TerminalValues.Read(result, "updateAvailable") is not { ValueKind: JsonValueKind.True })
        {
            yield return StatusRow.Done("Up to date", current, Line.Plain("Latest release ").Then(latest));
            yield break;
        }

        yield return StatusRow.Warning("Update", Line.Range(current, latest), "Newer release available");
        yield return StatusRow.Field("Release", Line.Styled(Text(result, "releaseNotesUrl").ToPlainText(), StyleNames.Link));
        yield return TerminalValues.Read(result, "packageManager") is { ValueKind: JsonValueKind.String } manager
            ? StatusRow.Field("Install", "xbox upgrade --install", Line.Plain("with ").Then(TerminalValues.Text(manager)))
            : StatusRow.Field("Manual", Line.Styled(ProjectLinks.InstallationGuide, StyleNames.Link));
    }

    private static Line Text(JsonElement element, string property) =>
        TerminalValues.Read(element, property) is { ValueKind: JsonValueKind.String } value
            ? TerminalValues.Text(value)
            : TerminalValues.Missing;
}
