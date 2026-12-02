// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Collections.Concurrent;
using System.CommandLine;
using System.CommandLine.Parsing;
using System.Runtime.CompilerServices;
using XboxDevCLI.Services;

namespace XboxDevCLI.CommandLine;

/// <summary>
/// Attaches each shared option to the commands it does something for, from its
/// <see cref="OptionAudience"/>. A shared option, such as <c>--playfab-title-id</c>, is defined
/// once and added to every command that uses it, so the parser rejects it anywhere else and each
/// command's Help lists it only where it applies.
/// </summary>
internal static class OptionScope
{
    private static readonly ConditionalWeakTable<Command, object> ProfileReaders = new();
    private static readonly ConcurrentDictionary<string, bool> SharedNames = new(StringComparer.Ordinal);

    /// <summary>
    /// Declares that <paramref name="command"/> reads <c>--profile</c> itself, though it takes no
    /// context value, as <c>context get</c> does.
    /// </summary>
    internal static TCommand ReadsProfile<TCommand>(this TCommand command)
        where TCommand : Command
    {
        ProfileReaders.AddOrUpdate(command, new object());
        return command;
    }

    /// <summary>
    /// Returns whether <paramref name="name"/>, such as <c>--profile</c>, names an option
    /// <see cref="Attach"/> attaches to only some commands.
    /// </summary>
    internal static bool IsShared(string name) => SharedNames.ContainsKey(name);

    /// <summary>
    /// Adds an option from each of <paramref name="factories"/> to every command under
    /// <paramref name="root"/> that runs and uses it. Each call creates its own instance of each
    /// option, because an option keeps a list of every command it's added to, so an instance shared
    /// across command trees would grow with every tree built. Options are attached in order, so an
    /// option that depends on another, as <c>--profile</c> depends on the context values a command
    /// takes, comes after it.
    /// </summary>
    internal static void Attach(Command root, IReadOnlyList<Func<Option>> factories)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(factories);

        var leaves = Leaves(root).ToList();
        foreach (var factory in factories)
        {
            var template = factory();
            SharedNames.TryAdd(template.Name, true);
            foreach (var command in leaves)
            {
                if (AppliesTo(template, command))
                {
                    command.Options.Add(template);
                }
            }
        }
    }

    /// <summary>
    /// The value of the shared option named like <paramref name="option"/> on the parsed command,
    /// or the default when the command doesn't take it.
    /// </summary>
    internal static T? GetSharedValue<T>(this ParseResult parseResult, Option<T> option) =>
        Find(parseResult, option) is Option<T> attached ? parseResult.GetValue(attached) : default;

    /// <summary>
    /// The result of the shared option named like <paramref name="option"/> on the parsed command,
    /// or <c>null</c> when the command doesn't take it.
    /// </summary>
    internal static OptionResult? GetSharedResult(this ParseResult parseResult, Option option) =>
        Find(parseResult, option) is { } attached ? parseResult.GetResult(attached) : null;

    private static Option? Find(ParseResult parseResult, Option option)
    {
        for (var result = parseResult.CommandResult as SymbolResult; result is not null; result = result.Parent)
        {
            if (result is CommandResult { Command: var command }
                && command.Options.FirstOrDefault(candidate => candidate.Name == option.Name) is { } attached)
            {
                return attached;
            }
        }

        return null;
    }

    /// <summary>Returns whether <paramref name="option"/> does something for <paramref name="command"/>.</summary>
    internal static bool AppliesTo(Option option, Command command) =>
        CommandMetadataRegistry.GetAudience(option) switch
        {
            OptionAudience.SignIn =>
                CommandRequirements.MayRequire(command, CommandRequirement.Authentication),
            OptionAudience.PlayFabTitle => CommandMetadataRegistry.CallsPlayFabTitle(command),
            OptionAudience.SavedContext =>
                ProfileReaders.TryGetValue(command, out _) || ContextResolver.TakesContextValue(command),
            _ => true,
        };

    private static IEnumerable<Command> Leaves(Command command) =>
        command.Subcommands.Count == 0
            ? [command]
            : command.Subcommands.SelectMany(Leaves);
}
