// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using Spectre.Console;

namespace XboxDevCLI.Terminal;

/// <summary>
/// The names of the styles terminal output uses. Code names a style by what it's for, never by
/// its color, and <see cref="TerminalTheme"/> decides how each one looks.
/// </summary>
/// <remarks>
/// The names follow Rich's theme convention: lowercase, dotted, and scoped to the component that
/// uses them. Where Rich has a style for the same purpose, such as <c>table.header</c> or
/// <c>progress.elapsed</c>, the name is Rich's.
/// </remarks>
internal static class StyleNames
{
    /// <summary>The brand word, such as XBOX in the tagline.</summary>
    internal const string Brand = "brand";

    /// <summary>A link, such as a Partner Center URL.</summary>
    internal const string Link = "link";

    /// <summary>The <c>$</c> before an example command, as in Help's examples.</summary>
    internal const string CommandPrompt = "command.prompt";

    /// <summary>A note beside the steps.</summary>
    internal const string StatusInfo = "status.info";

    /// <summary>A step that passed, or a part of the change that's settled.</summary>
    internal const string StatusDone = "status.done";

    /// <summary>A question waiting for an answer.</summary>
    internal const string StatusAsk = "status.ask";

    /// <summary>The state an operation ended in, which heads its result.</summary>
    internal const string StatusOutcome = "status.outcome";

    /// <summary>A step that passed with something to review.</summary>
    internal const string StatusWarning = "status.warning";

    /// <summary>A step that failed.</summary>
    internal const string StatusFailed = "status.failed";

    /// <summary>The spinner of a step in progress.</summary>
    internal const string StatusSpinner = "status.spinner";

    /// <summary>A row's label.</summary>
    internal const string GridLabel = "grid.label";

    /// <summary>The label of the row that heads a result, such as <c>Live</c>.</summary>
    internal const string GridLabelOutcome = "grid.label.outcome";

    /// <summary>A row's value.</summary>
    internal const string GridValue = "grid.value";

    /// <summary>The value naming what a command acted on, or what it ended as.</summary>
    internal const string GridValueSubject = "grid.value.subject";

    /// <summary>A row's detail: where a value came from, or the evidence for it.</summary>
    internal const string GridDetail = "grid.detail";

    /// <summary>What a step in progress is doing, such as <c>Reading playtest...</c>.</summary>
    internal const string GridActivity = "grid.activity";

    /// <summary>How long a step took, such as <c>[12s]</c>.</summary>
    internal const string ProgressElapsed = "progress.elapsed";

    /// <summary>A list's column headings.</summary>
    internal const string TableHeader = "table.header";

    /// <summary>A list's cells.</summary>
    internal const string TableCell = "table.cell";

    /// <summary>The line under a list: its count, or that it's empty.</summary>
    internal const string TableCaption = "table.caption";

    /// <summary>A question's choices, such as <c>[y/N]</c>.</summary>
    internal const string PromptChoices = "prompt.choices";

    /// <summary>The answer typed to a question.</summary>
    internal const string PromptAnswer = "prompt.answer";

    /// <summary>The message of an error.</summary>
    internal const string ErrorMessage = "error.message";

    /// <summary>Supporting lines of an error, such as its code or request ID.</summary>
    internal const string ErrorDetail = "error.detail";
}

/// <summary>The colors the theme draws with, chosen for a dark or a light background.</summary>
/// <param name="Accent">XBOX green, the accent.</param>
/// <param name="Muted">The gray of labels, details, and other secondary text.</param>
/// <param name="Warning">Something to review.</param>
/// <param name="Failure">Something that failed.</param>
/// <param name="Logo">The greens of the XBOX logo.</param>
internal sealed record TerminalPalette(Color Accent, Color Muted, Color Warning, Color Failure, LogoShades Logo)
{
    /// <summary>
    /// The design lead's palette, for a dark background: the CLI's look. Its gray is lightened just
    /// enough for 4.5:1 contrast on Windows Terminal's default background.
    /// </summary>
    internal static TerminalPalette Dark { get; } = new(
        Accent: new(139, 240, 0),
        Muted: new(119, 123, 120),
        Warning: new(255, 185, 0),
        Failure: new(255, 99, 99),
        Logo: new(
            Darkest: new(6, 58, 6),
            Darker: new(11, 90, 11),
            Dark: new(16, 124, 16),
            Middle: new(82, 176, 0),
            Light: new(139, 240, 0),
            Lighter: new(199, 255, 0),
            Lightest: new(239, 255, 197),
            Highlight: new(239, 255, 197),
            Unlit: new(12, 12, 12)));

    /// <summary>
    /// The palette for a light background, and the only place its colors are set. Every color of
    /// a style is at least 4.5:1 on white. The accent and the logo are the greens of the XBOX
    /// logo for light backgrounds, darkest to lightest; the logo's highlight is its brightest
    /// green, never white.
    /// </summary>
    internal static TerminalPalette Light { get; } = new(
        Accent: new(49, 114, 10),
        Muted: new(102, 106, 103),
        Warning: new(138, 90, 0),
        Failure: new(196, 43, 28),
        Logo: new(
            Darkest: new(49, 114, 10),
            Darker: new(57, 143, 12),
            Dark: new(84, 160, 0),
            Middle: new(94, 188, 0),
            Light: new(132, 226, 37),
            Lighter: new(164, 249, 0),
            Lightest: new(164, 249, 0),
            Highlight: new(164, 249, 0),
            Unlit: new(255, 255, 255)));
}

/// <summary>
/// The shades of the ASCII XBOX logo, darkest to lightest, one for each of its characters, and
/// the two its animation blends with.
/// </summary>
/// <param name="Darkest">The shade of <c>-</c>.</param>
/// <param name="Darker">The shade of <c>=</c>.</param>
/// <param name="Dark">The shade of <c>+</c>.</param>
/// <param name="Middle">The shade of <c>*</c>.</param>
/// <param name="Light">The shade of <c>#</c>.</param>
/// <param name="Lighter">The shade of <c>%</c>.</param>
/// <param name="Lightest">The shade of <c>@</c>.</param>
/// <param name="Highlight">The band of light that sweeps across the logo.</param>
/// <param name="Unlit">What the logo fades to where the band hasn't reached: the background.</param>
internal sealed record LogoShades(
    Color Darkest,
    Color Darker,
    Color Dark,
    Color Middle,
    Color Light,
    Color Lighter,
    Color Lightest,
    Color Highlight,
    Color Unlit)
{
    /// <summary>The shade of a logo character, or <c>null</c> for one that isn't shaded.</summary>
    internal (int R, int G, int B)? For(char character) => character switch
    {
        '-' => Rgb(Darkest),
        '=' => Rgb(Darker),
        '+' => Rgb(Dark),
        '*' => Rgb(Middle),
        '#' => Rgb(Light),
        '%' => Rgb(Lighter),
        '@' => Rgb(Lightest),
        _ => null,
    };

    internal static (int R, int G, int B) Rgb(Color color) => (color.R, color.G, color.B);
}

/// <summary>
/// Maps each of the <see cref="StyleNames"/> to how it looks: the XBOX CLI's visual style in one
/// place.
/// </summary>
/// <remarks>
/// The palette is the design lead's, in a dark and a light version; the terminal's background,
/// chosen once per process by <see cref="TerminalBackgroundDetector"/>, picks one. Values keep the
/// terminal's own foreground color; color carries status and emphasis. Spectre.Console lowers
/// each color to what the terminal supports, and drops it when color is off.
/// </remarks>
internal static class TerminalTheme
{
    private static readonly IReadOnlyDictionary<string, Style> DarkStyles = Build(TerminalPalette.Dark);

    private static readonly IReadOnlyDictionary<string, Style> LightStyles = Build(TerminalPalette.Light);

    /// <summary>
    /// Decides the terminal's background. Tests replace it before anything is drawn, so they never
    /// query a real terminal.
    /// </summary>
    internal static Func<TerminalBackground> DetectBackground { get; set; } = TerminalBackgroundDetector.Detect;

    private static readonly Lazy<TerminalBackground> Chosen = new(() => DetectBackground());

    /// <summary>
    /// The terminal's background, decided the first time a style is drawn, so a command that
    /// writes nothing styled never asks the terminal. A prompt draws its question before reading,
    /// so the terminal's answer can't mix with what's typed.
    /// </summary>
    internal static TerminalBackground Background => Chosen.Value;

    /// <summary>Every style name the theme defines.</summary>
    internal static IEnumerable<string> Names => DarkStyles.Keys;

    /// <summary>The style named <paramref name="name"/>, for the terminal's background.</summary>
    /// <exception cref="KeyNotFoundException">The theme has no style by that name.</exception>
    internal static Style Get(string name) => For(Background)[name];

    /// <summary>The logo's shades, for the terminal's background.</summary>
    internal static LogoShades Logo =>
        (Background == TerminalBackground.Light ? TerminalPalette.Light : TerminalPalette.Dark).Logo;

    /// <summary>Every style, for <paramref name="background"/>.</summary>
    internal static IReadOnlyDictionary<string, Style> For(TerminalBackground background) =>
        background == TerminalBackground.Light ? LightStyles : DarkStyles;

    private static Dictionary<string, Style> Build(TerminalPalette palette) => new(StringComparer.Ordinal)
    {
        [StyleNames.Brand] = new(palette.Accent, decoration: Decoration.Bold),
        [StyleNames.Link] = new(palette.Accent),
        [StyleNames.CommandPrompt] = new(palette.Muted),
        [StyleNames.StatusInfo] = new(palette.Muted),
        [StyleNames.StatusDone] = new(palette.Accent),
        [StyleNames.StatusAsk] = new(palette.Accent, decoration: Decoration.Bold),
        [StyleNames.StatusOutcome] = new(palette.Accent),
        [StyleNames.StatusWarning] = new(palette.Warning, decoration: Decoration.Bold),
        [StyleNames.StatusFailed] = new(palette.Failure, decoration: Decoration.Bold),
        [StyleNames.StatusSpinner] = new(palette.Accent),
        [StyleNames.GridLabel] = new(palette.Muted),
        [StyleNames.GridLabelOutcome] = new(palette.Accent, decoration: Decoration.Bold),
        [StyleNames.GridValue] = Style.Plain,
        [StyleNames.GridValueSubject] = new(decoration: Decoration.Bold),
        [StyleNames.GridDetail] = new(palette.Muted),
        [StyleNames.GridActivity] = new(palette.Muted),
        [StyleNames.ProgressElapsed] = new(palette.Muted),
        [StyleNames.TableHeader] = new(palette.Muted),
        [StyleNames.TableCell] = Style.Plain,
        [StyleNames.TableCaption] = new(palette.Muted),
        [StyleNames.PromptChoices] = new(palette.Muted),
        [StyleNames.PromptAnswer] = new(decoration: Decoration.Bold),
        [StyleNames.ErrorMessage] = Style.Plain,
        [StyleNames.ErrorDetail] = new(palette.Muted),
    };
}
