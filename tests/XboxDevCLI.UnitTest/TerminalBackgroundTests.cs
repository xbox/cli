// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Spectre.Console;
using XboxDevCLI.Terminal;
using Xunit;

namespace XboxDevCLI.UnitTest;

/// <summary>
/// How the terminal's background is decided, from <c>COLORFGBG</c> or the terminal's answer, and
/// that the light palette is readable on white.
/// </summary>
public class TerminalBackgroundTests
{
    private const string Escape = "\u001b";
    private const string Da1Reply = Escape + "[?62;22c";

    [Theory]
    [InlineData("0;15", "Light")]
    [InlineData("0;7", "Light")]
    [InlineData("0;default;15", "Light")]
    [InlineData("15;0", "Dark")]
    [InlineData("7;6", "Dark")]
    [InlineData("15;8", "Dark")]
    [InlineData("0;12", null)]
    [InlineData("15;default", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void ColorFgBgNamesTheBackgroundByItsLastField(string? value, string? expected) =>
        Assert.Equal(expected, TerminalBackgroundDetector.FromColorFgBg(value)?.ToString());

    [Theory]
    [InlineData("rgb:ffff/ffff/ffff", "Light")]
    [InlineData("rgb:fd/f6/e3", "Light")]
    [InlineData("rgba:ffff/ffff/ffff/ffff", "Light")]
    [InlineData("rgb:0000/0000/0000", "Dark")]
    [InlineData("rgb:0000/2b2b/3636", "Dark")]
    [InlineData("rgb:3/3/3", "Dark")]
    [InlineData("rgb:zz/00/00", null)]
    [InlineData("rgb:ffff/ffff", null)]
    [InlineData("cmyk:0/0/0/0", null)]
    public void AnOsc11ReplyNamesTheBackgroundByItsLuminance(string color, string? expected)
    {
        var parsed = TerminalBackgroundDetector.ParseColor($"{Escape}]11;{color}");

        Assert.Equal(expected, parsed is { } rgb ? TerminalBackgroundDetector.FromColor(rgb.Red, rgb.Green, rgb.Blue).ToString() : null);
    }

    [Theory]
    [InlineData(Escape + "]11;rgb:ffff/ffff/ffff" + Escape + "\\" + Da1Reply, "Light")]
    [InlineData(Escape + "]11;rgb:1e1e/1e1e/1e1e\a" + Da1Reply, "Dark")]
    [InlineData("ls" + Escape + "]11;rgb:ffff/ffff/ffff\a" + Da1Reply, "Light")]
    [InlineData(Da1Reply, null)]
    public void TheRepliesAreReadThroughTheDa1ReplyAndNoFurther(string replies, string? expected)
    {
        var input = new Queue<int>((replies + "typed").Select(character => (int)character));

        var background = TerminalBackgroundDetector.ReadReplies(_ => input.Count > 0 ? input.Dequeue() : -1, TimeSpan.FromSeconds(1));

        Assert.Equal(expected, background?.ToString());
        Assert.Equal("typed", string.Concat(input.Select(value => (char)value)));
    }

    [Theory]
    [InlineData(Escape + "]11;rgb:ffff/ffff/ffff\a", "Light")]
    [InlineData(Escape + "]11;rgb:ffff", null)]
    [InlineData(Escape + "x" + Da1Reply, null)]
    [InlineData(Escape + "]11;rgb:ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff\a" + Da1Reply, null)]
    public void RepliesThatEndEarlyOrAreNotOsc11GiveOnlyWhatWasAnswered(string replies, string? expected)
    {
        var input = new Queue<int>(replies.Select(character => (int)character));

        var background = TerminalBackgroundDetector.ReadReplies(_ => input.Count > 0 ? input.Dequeue() : -1, TimeSpan.FromSeconds(1));

        Assert.Equal(expected, background?.ToString());
    }

    [Fact]
    public void ATerminalThatDoesNotAnswerLeavesTheBackgroundUndecided()
    {
        var waits = new List<TimeSpan>();

        var background = TerminalBackgroundDetector.ReadReplies(
            remaining =>
            {
                waits.Add(remaining);
                return -1;
            },
            TimeSpan.FromMilliseconds(200));

        Assert.Null(background);
        Assert.Single(waits);
        Assert.True(waits[0] <= TimeSpan.FromMilliseconds(200));
    }

    [Theory]
    [InlineData("0;15", true, "Dark", "Light", false)]
    [InlineData(null, true, "Light", "Light", true)]
    [InlineData(null, true, null, "Dark", true)]
    [InlineData(null, false, "Light", "Dark", false)]
    public void ColorFgBgWinsAndTheTerminalIsAskedOnlyWhenItCanBe(string? colorFgBg, bool canAsk, string? answer, string expected, bool asked)
    {
        var wasAsked = false;

        var background = TerminalBackgroundDetector.Detect(colorFgBg, canAsk, () =>
        {
            wasAsked = true;
            return answer is null ? null : Enum.Parse<TerminalBackground>(answer);
        });

        Assert.Equal(expected, background.ToString());
        Assert.Equal(asked, wasAsked);
    }

    [Fact]
    public void AskingWritesTheQueryAndRestoresTheTerminalOnceTheRepliesAreRead()
    {
        var terminal = new FakeTerminal(Escape + "]11;rgb:ffff/ffff/ffff\a" + Da1Reply);

        var background = TerminalBackgroundDetector.Ask(terminal, TimeSpan.FromSeconds(1));

        Assert.Equal(TerminalBackground.Light, background);
        Assert.Equal(TerminalBackgroundDetector.Query, terminal.Written);
        Assert.EndsWith(Escape + "[c", terminal.Written, StringComparison.Ordinal);
        Assert.Equal(["raw", "write", "restore"], terminal.Events.Where(e => e != "read").ToArray());
        Assert.Equal("restore", terminal.Events[^1]);
    }

    [Fact]
    public void AProcessInTheBackgroundDoesNotTouchTheTerminal()
    {
        var terminal = new FakeTerminal(Da1Reply) { Foreground = false };

        Assert.Null(TerminalBackgroundDetector.Ask(terminal, TimeSpan.FromSeconds(1)));
        Assert.Empty(terminal.Events);
    }

    [Fact]
    public void AFailedWriteRestoresTheTerminalWithoutReading()
    {
        var terminal = new FakeTerminal(Da1Reply) { WriteSucceeds = false };

        Assert.Null(TerminalBackgroundDetector.Ask(terminal, TimeSpan.FromSeconds(1)));
        Assert.Equal(["raw", "write", "restore"], terminal.Events);
    }

    [Fact]
    public void AWindowsConsoleReadsTheAnswersAsTypedAndInterpretsTheQuery()
    {
        // A console's usual input mode: processed, line, echo, window, mouse, insert, quick edit, and extended flags.
        Assert.Equal(0x3F0u, WindowsConsole.RawInputMode(0x1F7));
        Assert.Equal(0x7u, WindowsConsole.QueryOutputMode(0x3));
    }

    [Theory]
    [InlineData(WindowsConsole.KeyEvent, 1, 0x1b, 0x1b)]
    [InlineData(WindowsConsole.KeyEvent, 0, 0x1b, -1)]
    [InlineData(WindowsConsole.KeyEvent, 1, 0, -1)]
    [InlineData(0x10, 1, 0x1b, -1)]
    public void OnlyAKeyPressTypesACharacter(ushort eventType, int keyDown, ushort character, int expected)
    {
        var record = new WindowsConsole.InputRecord { EventType = eventType, KeyDown = keyDown, UnicodeChar = character };

        Assert.Equal(expected, WindowsConsole.TypedCharacter(record));
    }

    [Fact]
    public void AConsoleThatAlreadyInterpretsEscapesIsLeftAsItIs()
    {
        Assert.True(WindowsConsole.EnableEscapes(0x7, _ => throw new InvalidOperationException("The mode was set.")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AConsoleInterpretsEscapesOnlyWhenTurningOnVirtualTerminalProcessingSucceeds(bool succeeds)
    {
        uint? requested = null;

        var interprets = WindowsConsole.EnableEscapes(0x3, mode =>
        {
            requested = mode;
            return succeeds;
        });

        Assert.Equal(succeeds, interprets);
        Assert.Equal(0x7u, requested);
    }

    [Fact]
    public void AStreamThatIsntAConsoleInterpretsEscapes()
    {
        Assert.True(WindowsConsole.EnableEscapes(null, _ => throw new InvalidOperationException("The mode was set.")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARedirectedStreamInterpretsEscapes(bool stderr)
    {
        // The test host's stdout and stderr are redirected, so neither has a console mode to set.
        Assert.True(WindowsConsole.InterpretsEscapes(stderr));
    }

    [Fact]
    public void TheLightLogoKeepsTheOrderOfTheDarkLogosShadesAndIsNeverWhite()
    {
        static double Luminance((int R, int G, int B) rgb) =>
            TerminalBackgroundDetector.RelativeLuminance(rgb.R / 255.0, rgb.G / 255.0, rgb.B / 255.0);

        var light = TerminalPalette.Light.Logo;
        var shades = "-=+*#%@".Select(character => Luminance(light.For(character)!.Value)).ToList();

        Assert.Equal(shades.Order(), shades);
        Assert.True(Luminance(LogoShades.Rgb(light.Highlight)) < 1);
        Assert.Equal(light.Lightest, light.Highlight);
    }

    // White, and Windows Terminal's default background, #0C0C0C, the lightest common dark one.
    [Theory]
    [InlineData("Light", 255)]
    [InlineData("Dark", 12)]
    public void EveryColoredStyleHasAtLeast4Point5To1ContrastOnItsBackground(string background, int gray)
    {
        var colored = TerminalTheme.For(Enum.Parse<TerminalBackground>(background))
            .Where(style => style.Value.Foreground != Color.Default)
            .ToList();
        var backgroundLuminance = TerminalBackgroundDetector.RelativeLuminance(gray / 255.0, gray / 255.0, gray / 255.0);

        Assert.NotEmpty(colored);
        Assert.All(colored, style =>
        {
            var color = style.Value.Foreground;
            var luminance = TerminalBackgroundDetector.RelativeLuminance(color.R / 255.0, color.G / 255.0, color.B / 255.0);
            var contrast = TerminalBackgroundDetector.Contrast(luminance, backgroundLuminance);
            Assert.True(contrast >= 4.5, $"{style.Key} has {contrast:F2}:1 on {background.ToLowerInvariant()}.");
        });
    }

    private sealed class FakeTerminal(string replies) : IRawTerminal
    {
        private readonly Queue<int> input = new(replies.Select(character => (int)character));

        public bool Foreground { get; init; } = true;

        public bool WriteSucceeds { get; init; } = true;

        public List<string> Events { get; } = [];

        public string Written { get; private set; } = string.Empty;

        public bool IsForeground() => Foreground;

        public IDisposable? EnterRawInput()
        {
            Events.Add("raw");
            return new Restore(() => Events.Add("restore"));
        }

        public bool Write(byte[] bytes)
        {
            Events.Add("write");
            Written += System.Text.Encoding.ASCII.GetString(bytes);
            return WriteSucceeds;
        }

        public int ReadByte(TimeSpan timeout)
        {
            Events.Add("read");
            return input.Count > 0 ? input.Dequeue() : -1;
        }

        private sealed class Restore(Action restore) : IDisposable
        {
            public void Dispose() => restore();
        }
    }
}
