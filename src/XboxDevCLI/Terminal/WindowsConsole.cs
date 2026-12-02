// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Runtime.InteropServices;

namespace XboxDevCLI.Terminal;

/// <summary>
/// The Windows console on stdin and stdout, through kernel32. The terminal's answers arrive as
/// key events once the input handle is in virtual terminal input mode.
/// </summary>
internal sealed class WindowsConsole : IRawTerminal
{
    internal const uint ProcessedInput = 0x1;
    internal const uint LineInput = 0x2;
    internal const uint EchoInput = 0x4;
    internal const uint VirtualTerminalInput = 0x200;
    internal const uint ProcessedOutput = 0x1;
    internal const uint VirtualTerminalProcessing = 0x4;
    internal const ushort KeyEvent = 1;

    private const int StandardInputHandle = -10;
    private const int StandardOutputHandle = -11;
    private const uint WaitObject0 = 0;

    private readonly nint input;
    private readonly nint output;

    private WindowsConsole(nint input, nint output)
    {
        this.input = input;
        this.output = output;
    }

    /// <summary>This process's console.</summary>
    internal static WindowsConsole Open() =>
        new(GetStdHandle(StandardInputHandle), GetStdHandle(StandardOutputHandle));

    /// <summary>
    /// The input mode for reading the answers: escape sequences as typed, with no echo, no line
    /// editing, and Ctrl+C read as a character rather than ending the process.
    /// </summary>
    internal static uint RawInputMode(uint mode) =>
        (mode & ~(ProcessedInput | LineInput | EchoInput)) | VirtualTerminalInput;

    /// <summary>The output mode for writing the query: escape sequences interpreted, not shown.</summary>
    internal static uint QueryOutputMode(uint mode) => mode | ProcessedOutput | VirtualTerminalProcessing;

    /// <summary>The character a key press types, or -1 for any other input event.</summary>
    internal static int TypedCharacter(InputRecord record) =>
        record.EventType == KeyEvent && record.KeyDown != 0 && record.UnicodeChar != 0 ? record.UnicodeChar : -1;

    // A console has no background jobs.
    public bool IsForeground() => true;

    public IDisposable? EnterRawInput()
    {
        if (!GetConsoleMode(input, out var inputMode) || !GetConsoleMode(output, out var outputMode))
        {
            return null;
        }

        var restore = new Restore(input, inputMode, output, outputMode);
        if (!SetConsoleMode(input, RawInputMode(inputMode)) || !SetConsoleMode(output, QueryOutputMode(outputMode)))
        {
            restore.Dispose();
            return null;
        }

        return restore;
    }

    public bool Write(byte[] bytes) =>
        WriteFile(output, bytes, (uint)bytes.Length, out var written, 0) && written == bytes.Length;

    public int ReadByte(TimeSpan timeout)
    {
        var elapsed = Stopwatch.StartNew();
        var records = new InputRecord[1];
        TimeSpan remaining;
        while ((remaining = timeout - elapsed.Elapsed) > TimeSpan.Zero)
        {
            if (WaitForSingleObject(input, (uint)Math.Ceiling(remaining.TotalMilliseconds)) != WaitObject0
                || !ReadConsoleInputW(input, records, 1, out var read)
                || read == 0)
            {
                return -1;
            }

            // Focus, mouse, and resize events are read and passed over.
            if (TypedCharacter(records[0]) is var character and >= 0)
            {
                return character;
            }
        }

        return -1;
    }

    /// <summary>A console input event, laid out as <c>INPUT_RECORD</c> holding a <c>KEY_EVENT_RECORD</c>.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 20)]
    internal struct InputRecord
    {
        [FieldOffset(0)]
        public ushort EventType;

        [FieldOffset(4)]
        public int KeyDown;

        [FieldOffset(14)]
        public ushort UnicodeChar;
    }

    // Restores both modes exactly as they were, even when only one was changed.
    private sealed class Restore(nint input, uint inputMode, nint output, uint outputMode) : IDisposable
    {
        public void Dispose()
        {
            _ = SetConsoleMode(input, inputMode);
            _ = SetConsoleMode(output, outputMode);
        }
    }

#pragma warning disable SYSLIB1054 // DllImport keeps this free of unsafe code.
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint GetStdHandle(int handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetConsoleMode(nint handle, out uint mode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleMode(nint handle, uint mode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(nint handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadConsoleInputW(nint handle, [Out] InputRecord[] buffer, uint length, out uint read);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteFile(nint handle, byte[] buffer, uint length, out uint written, nint overlapped);
#pragma warning restore SYSLIB1054
}
