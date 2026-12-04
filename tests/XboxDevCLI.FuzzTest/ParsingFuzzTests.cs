// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using XboxDevCLI;
using XboxDevCLI.PlayFab.Commands;

namespace XboxDevCLI.FuzzTest;

/// <summary>
/// Fuzz properties for command-line argument parsing and option-value parsing helpers.
/// Parsing untrusted argv must never throw an unhandled exception — parse errors must
/// surface through <see cref="ParseResult"/>, not as a crash.
/// </summary>
public class ParsingFuzzTests
{
    [FuzzProperty]
    public bool BuildRootCommand_Parse_NeverThrows(ArgList args)
    {
        // System.CommandLine must classify any argv as a valid parse or a parse error;
        // it must never throw for the caller.
        var root = Program.BuildRootCommand();
        var result = root.Parse(args.Value, Program.NoResponseFileConfig);
        return result is not null;
    }

    [FuzzProperty]
    public bool TryParseEnum_NeverThrows_AndRoundTrips(AdversarialText text)
    {
        var ok = PlayFabCommandHelper.TryParseEnum<SampleEnum>(
            "--sample", text.Value, out var result, out var error);

        // On success either the value was absent (null result) or it maps to a real
        // enum name; on failure an error message is produced and no value is returned.
        if (ok)
        {
            return result is null || Enum.IsDefined(result.Value);
        }

        return result is null && !string.IsNullOrEmpty(error);
    }

    [FuzzProperty]
    public bool EntityOptionsResolve_NeverThrows_AndReturnsAnEntityOrAnError(AdversarialText entity)
    {
        // The parser refuses what Validate refuses, so Resolve only sees what it accepts.
        if (EntityOptions.Validate(entity.Value, null, null, EntityRequirement.Required) is { } error)
        {
            return error.Length > 0;
        }

        var resolution = EntityOptions.Resolve(entity.Value, null, null, () => "ABC123");

        // A required entity always resolves to a usable entity or explains why it can't.
        return resolution.Error is { Length: > 0 }
            ? resolution.Entity is null
            : resolution.Entity is { Type.Length: > 0, Id.Length: > 0 };
    }

    private enum SampleEnum
    {
        Alpha,
        Beta,
        Gamma,
    }
}
