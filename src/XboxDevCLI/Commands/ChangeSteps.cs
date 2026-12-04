// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using XboxDevCLI.Presentation;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.Commands;

/// <summary>
/// The steps a command that changes something writes around its change: what it changes and the question
/// that asks whether to go ahead, and then what to run next.
/// </summary>
internal static class ChangeSteps
{
    /// <summary>
    /// Asks whether to make a change, as steps: <paramref name="rows"/>, which say what the change is,
    /// where it happens, and what to review, and then <paramref name="question"/>, such as
    /// <c>Update "Nod Arena testers"?</c>. When <c>--confirm</c> was passed, the rows are written and
    /// the question becomes a <c>✓ Confirm</c> row.
    /// </summary>
    internal static async Task<bool> ConfirmAsync(
        bool confirmed,
        TerminalPrompt prompt,
        IEnumerable<StatusRow> rows,
        Line question,
        Line canceled,
        CancellationToken cancellationToken)
    {
        var log = StepLog.Start();
        foreach (var row in rows)
        {
            log.Write(row);
        }

        return await log.ConfirmAsync(
            confirmed,
            prompt,
            question,
            cancellationToken,
            canceled).ConfigureAwait(false);
    }

    /// <summary>
    /// A question that names its subject by name, in quotes, as in <c>Update "Nod Arena testers"?</c>. A
    /// question that names it by an ID writes the ID as it is, as in <c>Update playtest 11111111-…?</c>.
    /// </summary>
    internal static Line Question(string verb, string? name) => $"{verb} \"{name}\"?";

    /// <summary>
    /// What to run after a change, and what that command doesn't say for itself.
    /// </summary>
    internal sealed record NextStep(string Command, string? Note = null);

    /// <summary>Writes what to run next, as a <c>· Next</c> row, with what the command doesn't say for itself under it.</summary>
    internal static void WriteNext(StepLog log, NextStep next)
    {
        log.Write(StatusRow.Info("Next", next.Command));
        if (next.Note is { } note)
        {
            log.Note(note);
        }
    }
}
