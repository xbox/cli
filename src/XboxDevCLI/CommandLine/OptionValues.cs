// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Parsing;

namespace XboxDevCLI.CommandLine;

/// <summary>
/// Creates options that take a value each time they're repeated, and validates option values
/// before the parser has reported its errors.
/// </summary>
internal static class OptionValues
{
    /// <summary>
    /// Creates an option that takes one value each time it's repeated, as in
    /// <c>--key A --key B</c>. Values are never split, so one can hold a comma.
    /// </summary>
    internal static Option<string[]> RepeatableOption(
        string name, string description, string? helpName = null, bool required = false)
    {
        var option = new Option<string[]>(name)
        {
            Description = description,
            HelpName = helpName,
            Required = required,
            AllowMultipleArgumentsPerToken = false,
        };
        option.Validators.Add(result => RequireNonBlankValues(result, name));
        return option;
    }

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
