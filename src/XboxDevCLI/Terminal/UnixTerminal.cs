// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Runtime.InteropServices;

namespace XboxDevCLI.Terminal;

/// <summary>
/// The terminal on stdin and stdout of a Linux or macOS process, through libc.
/// </summary>
internal sealed class UnixTerminal : IRawTerminal
{
    private const int StandardInput = 0;
    private const int StandardOutput = 1;
    private const int SetNow = 0;
    private const short PollIn = 1;
    private const int Interrupted = 4;

    // Larger than termios on any supported system, so its layout matters only for the fields
    // changed.
    private const int TermiosBufferSize = 256;

    private readonly TermiosLayout layout;

    private UnixTerminal(TermiosLayout layout) => this.layout = layout;

    /// <summary>This process's terminal, or <c>null</c> on a system whose termios layout isn't known.</summary>
    internal static UnixTerminal? Current { get; } =
        RuntimeInformation.ProcessArchitecture is not (Architecture.X64 or Architecture.Arm64)
            ? null
            : OperatingSystem.IsLinux()
                ? new(new(LocalFlagsOffset: 12, Echo: 0x8, Canonical: 0x2, Signals: 0x1, ControlCharsOffset: 17, Min: 6, Time: 5))
                : OperatingSystem.IsMacOS()
                    ? new(new(LocalFlagsOffset: 24, Echo: 0x8, Canonical: 0x100, Signals: 0x80, ControlCharsOffset: 32, Min: 16, Time: 17))
                    : null;

    public bool IsForeground() => tcgetpgrp(StandardInput) == getpgrp();

    public IDisposable? EnterRawInput()
    {
        var original = new byte[TermiosBufferSize];
        if (tcgetattr(StandardInput, original) != 0)
        {
            return null;
        }

        var raw = (byte[])original.Clone();
        layout.MakeRaw(raw);
        return tcsetattr(StandardInput, SetNow, raw) == 0
            ? new Restore(() => tcsetattr(StandardInput, SetNow, original))
            : null;
    }

    public bool Write(byte[] bytes)
    {
        var written = 0;
        while (written < bytes.Length)
        {
            var count = write(StandardOutput, bytes[written..], bytes.Length - written);
            if (count <= 0 && Marshal.GetLastPInvokeError() != Interrupted)
            {
                return false;
            }

            written += (int)Math.Max(count, 0);
        }

        return true;
    }

    public int ReadByte(TimeSpan timeout)
    {
        var fd = new PollFd { Fd = StandardInput, Events = PollIn };
        int ready;
        // A signal ends the wait early; the caller asks again with what's left of its timeout.
        while ((ready = poll(ref fd, 1, (int)Math.Ceiling(timeout.TotalMilliseconds))) < 0
            && Marshal.GetLastPInvokeError() == Interrupted)
        {
        }

        var buffer = new byte[1];
        return ready > 0 && (fd.Revents & PollIn) != 0 && read(StandardInput, buffer, 1) == 1 ? buffer[0] : -1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PollFd
    {
        public int Fd;
        public short Events;
        public short Revents;
    }

    /// <summary>Where termios keeps the fields raw input changes, which differs by system.</summary>
    private sealed record TermiosLayout(int LocalFlagsOffset, uint Echo, uint Canonical, uint Signals, int ControlCharsOffset, int Min, int Time)
    {
        // No echo, no line editing, and no signals from keys, so a Ctrl+C in this moment is read
        // and dropped rather than ending the process with echo off; each read returns a byte.
        internal void MakeRaw(byte[] termios)
        {
            var flags = BitConverter.ToUInt32(termios, LocalFlagsOffset) & ~(Echo | Canonical | Signals);
            BitConverter.GetBytes(flags).CopyTo(termios, LocalFlagsOffset);
            termios[ControlCharsOffset + Min] = 1;
            termios[ControlCharsOffset + Time] = 0;
        }
    }

    private sealed class Restore(Action restore) : IDisposable
    {
        public void Dispose() => restore();
    }

#pragma warning disable SYSLIB1054 // DllImport keeps this free of unsafe code.
    [DllImport("libc", SetLastError = true)]
    private static extern int tcgetattr(int fd, byte[] termios);

    [DllImport("libc", SetLastError = true)]
    private static extern int tcsetattr(int fd, int optionalActions, byte[] termios);

    [DllImport("libc", SetLastError = true)]
    private static extern int tcgetpgrp(int fd);

    [DllImport("libc")]
    private static extern int getpgrp();

    [DllImport("libc", SetLastError = true)]
    private static extern int poll(ref PollFd fds, nuint count, int timeout);

    [DllImport("libc", SetLastError = true)]
    private static extern nint read(int fd, byte[] buffer, nint count);

    [DllImport("libc", SetLastError = true)]
    private static extern nint write(int fd, byte[] buffer, nint count);
#pragma warning restore SYSLIB1054
}
