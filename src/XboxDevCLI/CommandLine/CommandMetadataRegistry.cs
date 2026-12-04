// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.Runtime.CompilerServices;
using XboxDevCLI.Safety;
using XboxDevCLI.Services;

namespace XboxDevCLI.CommandLine;

/// <summary>
/// Side-table associating <see cref="CommandMetadata"/> and <see cref="OptionAudience"/> with the
/// symbols in the command tree.
/// </summary>
/// <remarks>
/// A side table rather than a <see cref="Command"/> subclass: every command factory constructs
/// plain <see cref="Command"/> instances, and the metadata is presentation concern that the
/// factories should be able to opt into without changing how they build commands. Using
/// <see cref="ConditionalWeakTable{TKey,TValue}"/> keeps the registry from pinning command
/// instances alive, which matters for tests that build many disposable root commands.
/// </remarks>
internal static class CommandMetadataRegistry
{
    private static readonly ConditionalWeakTable<Command, CommandMetadata> Metadata = new();
    private static readonly ConditionalWeakTable<Option, object> Audiences = new();

    /// <summary>Attaches metadata to <paramref name="command"/> and returns it for chaining.</summary>
    internal static Command WithMetadata(this Command command, CommandMetadata metadata)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(metadata);

        Metadata.AddOrUpdate(command, metadata);
        return command;
    }

    /// <summary>Marks the audience an option is meaningful for, and returns it for chaining.</summary>
    internal static TOption WithAudience<TOption>(this TOption option, OptionAudience audience)
        where TOption : Option
    {
        ArgumentNullException.ThrowIfNull(option);

        Audiences.AddOrUpdate(option, audience);
        return option;
    }

    /// <summary>Gets the metadata for <paramref name="command"/>, or an empty instance.</summary>
    internal static CommandMetadata GetMetadata(Command command)
    {
        ArgumentNullException.ThrowIfNull(command);

        return Metadata.TryGetValue(command, out var metadata) ? metadata : new CommandMetadata();
    }

    /// <summary>Gets the audience for <paramref name="option"/>, defaulting to universal.</summary>
    internal static OptionAudience GetAudience(Option option)
    {
        ArgumentNullException.ThrowIfNull(option);

        return Audiences.TryGetValue(option, out var audience) && audience is OptionAudience value
            ? value
            : OptionAudience.Universal;
    }

    /// <summary>
    /// Returns whether <paramref name="command"/> calls PlayFab for a title: it records a PlayFab
    /// path it calls, or takes one at run time, that isn't a studio API (<c>/Studio/*</c>), which
    /// isn't sent for a title. <paramref name="apiPath"/> is the path for a command that takes it at
    /// run time. <c>CommandSafetyMetadataTests</c> makes every command that does work record its
    /// paths, or list why it can't, as <c>context get</c> does.
    /// </summary>
    internal static bool CallsPlayFabTitle(Command command, string? apiPath = null)
    {
        ArgumentNullException.ThrowIfNull(command);

        var metadata = GetMetadata(command);
        if (metadata.Safety == CommandSafety.DependsOnApiPath)
        {
            return apiPath is null || !PlayFabApiClient.IsStudioPath(apiPath);
        }

        return (metadata.ApiPaths ?? []).Any(path => !PlayFabApiClient.IsStudioPath(path));
    }

    /// <summary>
    /// Returns whether running <paramref name="command"/> can change remote state: it can call a
    /// destructive operation, its explicit classification says so, or, without one, any of its
    /// PlayFab paths isn't a read. <paramref name="apiPath"/> is the PlayFab path
    /// for a command that takes it at run time. A command that declares neither a path nor a
    /// classification isn't counted as a change.
    /// </summary>
    internal static bool IsMutation(Command command, string? apiPath = null)
    {
        ArgumentNullException.ThrowIfNull(command);

        var metadata = GetMetadata(command);
        IReadOnlyList<string> paths = apiPath is null ? metadata.ApiPaths ?? [] : [apiPath];
        if (paths.Any(DestructiveOperations.IsDestructive))
        {
            return true;
        }

        return metadata.Safety switch
        {
            // MachineState changes this PC, never remote state, so it is not counted here.
            CommandSafety.ReadOnly or CommandSafety.LocalState or CommandSafety.MachineState => false,
            CommandSafety.Mutates or CommandSafety.RemoteMutation => true,
            _ => paths.Any(path => !DestructiveOperations.IsReadOnly(path)),
        };
    }
}
