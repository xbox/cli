// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Diagnostics;
using Spectre.Console;
using Spectre.Console.Rendering;
using XboxDevCLI.Presentation;
using XboxDevCLI.Telemetry;

namespace XboxDevCLI.Terminal;

/// <summary>
/// A command's steps as rows on stderr: facts it used, steps that run, and questions it asks,
/// each settling into a row such as <c>✓ Readiness   Passed   Embargo date OK  [1s]</c>.
/// </summary>
/// <remarks>
/// On a terminal, a step shows a spinner and what it's doing until it settles, and its row is
/// redrawn in place. Anywhere else, such as a pipe, a file, or <c>TERM=dumb</c>, the same steps
/// write only their settled rows, in the same layout, with no animation. Every row uses the log's
/// <see cref="GridLayout"/>, so a result written later with the same layout lines up with them.
/// </remarks>
internal sealed class StepLog
{
    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(80);

    /// <summary>A step shows how long it took once it has taken at least this long.</summary>
    private static readonly TimeSpan ElapsedThreshold = TimeSpan.FromSeconds(1);

    private readonly TerminalStream _stream;

    internal StepLog(TerminalStream stream, GridLayout? layout = null)
    {
        _stream = stream;
        Layout = layout ?? GridLayout.Steps;
    }

    /// <summary>A step log on stderr.</summary>
    internal static StepLog Start(GridLayout? layout = null) => new(TerminalStream.Stderr, layout);

    internal GridLayout Layout { get; }

    /// <summary>Whether the log's stream can show glyphs such as <c>→</c>.</summary>
    internal bool Unicode => _stream.Unicode;

    /// <summary>Writes a settled row.</summary>
    internal void Write(StatusRow row) => _stream.Write(new StatusGrid([row], Layout).ToRenderable(_stream.Unicode));

    /// <summary>Writes a blank line, such as between a command's steps and its result.</summary>
    internal void WriteLine() => _stream.WriteLine();

    /// <summary>
    /// Writes guidance under the rows, aligned with their values, such as the command that checks
    /// on an operation still running.
    /// </summary>
    internal void Note(string text)
    {
        foreach (var line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            Write(StatusRow.Field(string.Empty, Line.Styled(line, StyleNames.GridDetail)));
        }
    }

    /// <summary>
    /// Runs <paramref name="work"/> as a step labeled <paramref name="label"/>, showing
    /// <paramref name="activity"/> while it runs, then writes the row <paramref name="settle"/>
    /// makes from its result, with how long it took. A step whose result the command writes
    /// next, such as the state an operation ended in, settles as <c>null</c> and writes no row.
    /// </summary>
    /// <remarks>
    /// When the work throws, the step settles as failed, unless it was canceled or
    /// <paramref name="settleFailure"/> is false, and the exception is rethrown for the command to
    /// report. A command that reports a failure with rows of its own passes false. When
    /// <paramref name="outcomeUnknown"/> says a failure leaves the step's outcome unknown, such as a
    /// change that was sent but never answered, the step settles as <c>Outcome unknown</c> instead,
    /// even when it was canceled. A row passed as <paramref name="waiting"/>, such as
    /// <c>· Wait  Up to 120 seconds  Job job-1</c>, is written before the work, so a step that waits
    /// can say for how long where no spinner shows it, such as when stderr can't redraw.
    /// </remarks>
    internal Task<T> RunAsync<T>(
        string label,
        string activity,
        Func<Task<T>> work,
        Func<T, StatusRow?> settle,
        bool settleFailure = true,
        Func<Exception, bool>? outcomeUnknown = null,
        StatusRow? waiting = null) =>
        RunAsync(label, () => activity, work, settle, settleFailure, outcomeUnknown, waiting);

    /// <summary>
    /// Runs a step whose description changes as it goes, such as the states an operation passes
    /// through on the way to finishing.
    /// </summary>
    internal async Task<T> RunAsync<T>(
        string label,
        Func<string> activity,
        Func<Task<T>> work,
        Func<T, StatusRow?> settle,
        bool settleFailure = true,
        Func<Exception, bool>? outcomeUnknown = null,
        StatusRow? waiting = null)
    {
        if (waiting is not null)
        {
            Write(waiting);
        }

        var clock = Stopwatch.StartNew();
        T result;
        try
        {
            result = _stream.Capabilities.Live
                ? await RunLiveAsync(label, activity, work, clock).ConfigureAwait(false)
                : await work().ConfigureAwait(false);
        }
        catch (Exception exception) when (outcomeUnknown?.Invoke(exception) == true)
        {
            Write(WithElapsed(StatusRow.Warning(label, "Outcome unknown"), clock.Elapsed));
            throw;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch when (settleFailure)
        {
            Write(WithElapsed(StatusRow.Failed(label, "Failed"), clock.Elapsed));
            throw;
        }

        if (settle(result) is { } row)
        {
            Write(WithElapsed(row, clock.Elapsed));
        }

        return result;
    }

    /// <summary>Runs <paramref name="work"/> as a step that settles as <paramref name="settled"/>.</summary>
    internal Task RunAsync(string label, string activity, Func<Task> work, StatusRow settled) =>
        RunAsync<bool>(label, activity, async () =>
        {
            await work().ConfigureAwait(false);
            return true;
        }, _ => settled);

    /// <summary>
    /// Asks <paramref name="question"/> as a row, such as
    /// <c>? Confirm   Publish "First Look"?   [y/N]</c>, and returns whether the answer was yes.
    /// </summary>
    /// <param name="confirmed">Whether <c>--confirm</c> answered it already, so nothing is asked.</param>
    /// <param name="prompt">Reads the answer, and says whether a person can give one.</param>
    /// <param name="question">The question, naming what will change.</param>
    /// <param name="cancellationToken">Stops waiting for the answer.</param>
    /// <param name="canceled">What didn't happen when the answer is no, such as <c>Game 9N0000000000 wasn't bound</c>.</param>
    /// <param name="word">A word to type to go ahead, such as <c>yes</c>, for a change that can't be undone; <c>y</c> doesn't count.</param>
    /// <returns>
    /// <c>true</c> to go ahead. Without <c>--confirm</c>, with <c>--no-input</c>, or without a
    /// terminal to ask at, nothing is asked and the answer is no, with a row saying how to confirm.
    /// </returns>
    internal async Task<bool> ConfirmAsync(
        bool confirmed,
        TerminalPrompt prompt,
        Line question,
        CancellationToken cancellationToken,
        Line? canceled = null,
        string? word = null)
    {
        const string Label = "Confirm";
        if (confirmed)
        {
            Write(StatusRow.Done(Label, question, "--confirm"));
            return true;
        }

        if (!prompt.IsInteractive)
        {
            WriteLine();
            Write(StatusRow.Failed(Label, question, "Not confirmed"));
            Write(StatusRow.Field(string.Empty, Line.Styled(
                "Run again with --confirm (--yes, -y) to proceed without an interactive prompt.",
                StyleNames.GridDetail)));
            TelemetryRecorder.RecordError(TelemetryErrorTypes.NotConfirmed);
            return false;
        }

        if (await (word is null
                ? prompt.ConfirmAsync(this, question, cancellationToken)
                : prompt.ConfirmTypedAsync(this, question, word, cancellationToken)).ConfigureAwait(false))
        {
            return true;
        }

        Write(StatusRow.Failed(Label, "Canceled", canceled));
        TelemetryRecorder.RecordError(TelemetryErrorTypes.NotConfirmed);
        return false;
    }

    /// <summary><paramref name="row"/> with how long it took, when that's long enough to be worth showing.</summary>
    internal static StatusRow WithElapsed(StatusRow row, TimeSpan elapsed) =>
        elapsed >= ElapsedThreshold ? row.WithElapsed(elapsed) : row;

    /// <summary>
    /// Writes a question as a row, such as <c>? Confirm   Delete "First Look"?   [y/N]</c>, and
    /// leaves the cursor after it, for the answer to be typed on the same line.
    /// <see cref="TerminalPrompt"/> asks through it and reads the answer; nothing else calls it.
    /// </summary>
    internal void Ask(Line question, string choices, string label = "Confirm")
    {
        var prompt = new StatusRow(
            Glyph.Ask,
            Line.Styled(label, StyleNames.GridLabel),
            question,
            choices.Length == 0 ? null : Line.Styled(choices, StyleNames.PromptChoices));
        _stream.Write(_stream.Render(new StatusGrid([prompt], Layout).ToRenderable(_stream.Unicode)).TrimEnd('\r', '\n') + " ");
    }

    private async Task<T> RunLiveAsync<T>(string label, Func<string> activity, Func<Task<T>> work, Stopwatch clock)
    {
        var frame = 0;
        IRenderable Pending()
        {
            var spinner = Glyph.Spinner[frame++ % Glyph.Spinner.Count];
            var row = StatusRow.Of(spinner, label, Line.Styled(activity() + Symbols.Ellipsis.Text(_stream.Unicode), StyleNames.GridActivity));
            return new StatusGrid([WithElapsed(row, clock.Elapsed)], Layout).ToRenderable(_stream.Unicode);
        }

        var display = new LiveDisplay(_stream.Console, Pending()).AutoClear(true);
        return await display.StartAsync(async context =>
        {
            using var stop = new CancellationTokenSource();
            var animate = Task.Run(async () =>
            {
                try
                {
                    while (!stop.IsCancellationRequested)
                    {
                        await Task.Delay(FrameInterval, stop.Token).ConfigureAwait(false);
                        context.UpdateTarget(Pending());
                    }
                }
                catch (OperationCanceledException)
                {
                    // The step settled.
                }
            });

            try
            {
                return await work().ConfigureAwait(false);
            }
            finally
            {
                await stop.CancelAsync().ConfigureAwait(false);
                await animate.ConfigureAwait(false);
            }
        }).ConfigureAwait(false);
    }
}
