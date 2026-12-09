// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Runtime.InteropServices;

namespace XboxDevCLI.Terminal;

/// <summary>
/// Shows the cursor again when a signal ends the CLI while a spinner or animation has it hidden,
/// since the code that would show it never runs.
/// </summary>
internal static class CursorGuard
{
    internal const string HideCursor = "\u001b[?25l";
    internal const string ShowCursor = "\u001b[?25h";

    internal static readonly PosixSignal[] TerminatingSignals =
        [PosixSignal.SIGINT, PosixSignal.SIGQUIT, PosixSignal.SIGTERM, PosixSignal.SIGHUP];

    private static PosixSignalRegistration[]? registrations;

    /// <summary>
    /// For the rest of the process, writes the escape that shows the cursor to stderr on each
    /// terminating signal, when stderr is a terminal that redraws. Showing a cursor that's already
    /// shown changes nothing.
    /// </summary>
    internal static void Install()
    {
        if (registrations is not null || !TerminalStream.For(Console.Error).Capabilities.Live)
        {
            return;
        }

        registrations = [.. TerminatingSignals.Select(signal => PosixSignalRegistration.Create(signal, _ => Show()))];
    }

    private static void Show()
    {
        try
        {
            Console.Error.Write(ShowCursor);
            Console.Error.Flush();
        }
        catch (IOException)
        {
        }
    }
}
