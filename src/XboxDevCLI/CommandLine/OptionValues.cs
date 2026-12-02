// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine.Parsing;

namespace XboxDevCLI.CommandLine;

/// <summary>
/// Validates the values of an option before the parser has reported its errors.
/// </summary>
internal static class OptionValues
{
    /// <summary>
    /// Reports an error unless each occurrence of a repeatable option, as in <c>--tag A --tag B</c>,
    /// has a value that isn't blank.
    /// </summary>
    internal static void RequireNonBlankValues(OptionResult result, string name)
    {
        // Collection arity applies across occurrences, so a bare repeat would otherwise pass.
        if (result.Tokens.Count != result.IdentifierTokenCount ||
            result.Tokens.Any(token => string.IsNullOrWhiteSpace(token.Value)))
        {
            result.AddError($"Each {name} requires a non-empty value.");
        }
    }
}
