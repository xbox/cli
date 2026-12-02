// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using XboxDevCLI.Services;

namespace XboxDevCLI.CommandLine;

/// <summary>
/// The options a suggested follow-up command repeats so it reaches the same account and profile as
/// this invocation. They go after the command, because each is attached only to the commands that
/// use it.
/// </summary>
internal static class RecoveryCommandArguments
{
    /// <summary><c>xbox</c>, then <paramref name="command"/>, then the options it repeats.</summary>
    public static string Build(ParseResult result, IEnumerable<string> command) =>
        string.Join(' ', [CliIdentity.CommandName, .. command, .. Options(result)]);

    /// <summary>
    /// The options, each with a leading space, to append to a suggested command, or an empty string.
    /// </summary>
    public static string Suffix(ParseResult result) =>
        string.Concat(Options(result).Select(argument => " " + argument));

    private static List<string> Options(ParseResult result)
    {
        var arguments = new List<string>();
        foreach (var (name, value) in new (string, string?)[]
        {
            ("--client-id", result.GetSharedValue(Program.ClientIdOption)),
            ("--tenant-id", result.GetSharedValue(Program.TenantIdOption)),
            ("--scopes", result.GetSharedValue(Program.ScopesOption)),
        })
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                arguments.Add(name);
                arguments.Add(ShellQuoting.Quote(value));
            }
        }

        string profile = ContextProfiles.From(result);
        if (profile != ContextProfiles.Default ||
            result.GetSharedResult(ContextProfiles.Option) is { Implicit: false })
        {
            arguments.Add("--profile");
            arguments.Add(ShellQuoting.Quote(profile));
        }

        return arguments;
    }
}
