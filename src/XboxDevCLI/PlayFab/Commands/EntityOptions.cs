// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using System.CommandLine.Parsing;
using XboxDevCLI.Output;
using XboxDevCLI.Services;
using XboxDevCLI.Terminal;

namespace XboxDevCLI.PlayFab.Commands;

/// <summary>What a command does when it's given no entity.</summary>
internal enum EntityRequirement
{
    /// <summary>The command fails: it needs an entity.</summary>
    Required,

    /// <summary>The request omits the entity, which PlayFab reads as the title.</summary>
    Optional,
}

/// <summary>A PlayFab entity, as the type and ID every generated <c>EntityKey</c> carries.</summary>
internal readonly record struct EntityRef(string Type, string Id);

/// <summary>The entity a command resolved, or why it couldn't.</summary>
internal readonly record struct EntityResolution(EntityRef? Entity, string? Error);

/// <summary>
/// The options that name a PlayFab entity: <c>--entity type/id</c> (or <c>--entity title</c>),
/// or the explicit pair <c>--entity-type</c> and <c>--entity-id</c>. The two forms can't be
/// combined. Mistakes in how the entity is written are parse errors; the title's ID is resolved
/// when the command runs, from the same setting the request is sent to.
/// </summary>
internal sealed class EntityOptions
{
    internal const string Name = "--entity";
    internal const string TypeName = "--entity-type";
    internal const string IdName = "--entity-id";
    internal const string TitleType = "title";

    internal const string FormatError =
        "--entity takes type/id, such as title_player_account/TITLEPLAYER123, or title.";
    internal const string BothFormsError =
        "Pass the entity with --entity, or with --entity-type and --entity-id, not both.";
    internal const string PairError =
        "--entity-type and --entity-id go together. Or pass --entity type/id.";
    internal const string BlankPairError =
        "--entity-type and --entity-id must not be blank. Or pass --entity type/id.";
    internal const string RequiredError =
        "Pass the entity with --entity type/id, such as title_player_account/TITLEPLAYER123, or with --entity-type and --entity-id.";

    private readonly Option<string?> _entity;
    private readonly Option<string?> _type;
    private readonly Option<string?> _id;
    private readonly EntityRequirement _requirement;

    private EntityOptions(Option<string?> entity, Option<string?> type, Option<string?> id, EntityRequirement requirement)
    {
        _entity = entity;
        _type = type;
        _id = id;
        _requirement = requirement;
    }

    /// <summary>
    /// Adds <c>--entity</c>, <c>--entity-type</c>, and <c>--entity-id</c> to
    /// <paramref name="command"/>, with the checks they share.
    /// </summary>
    /// <param name="command">The command to add the options to.</param>
    /// <param name="purpose">What the entity is to the command, such as "The entity whose inventory to target".</param>
    /// <param name="requirement">What the command does when it's given no entity.</param>
    /// <param name="titleTarget">Whether Help offers <c>title</c>, for operations PlayFab accepts the title as the target of.</param>
    internal static EntityOptions AddTo(Command command, string purpose, EntityRequirement requirement, bool titleTarget = true)
    {
        var suffix = requirement switch
        {
            EntityRequirement.Required => " Required: --entity, or --entity-type and --entity-id.",
            _ => " Or pass --entity-type and --entity-id. Defaults to the title.",
        };

        var entity = new Option<string?>(Name)
        {
            Description = $"{purpose}, as type/id, such as title_player_account/TITLEPLAYER123{(titleTarget ? ", or title for this title" : "")}.{suffix}",
            HelpName = "type/id",
        };
        var type = new Option<string?>(TypeName)
        {
            Description = "The entity's type, with --entity-id. Or pass --entity.",
        };
        var id = new Option<string?>(IdName)
        {
            Description = "The entity's ID, with --entity-type. Or pass --entity.",
        };

        // First, so the entity leads the command's options in Help.
        command.Options.Insert(0, entity);
        command.Options.Insert(1, type);
        command.Options.Insert(2, id);
        command.Validators.Add(result =>
        {
            // Read the tokens rather than GetValue, which throws for a missing value. The parser
            // reports a missing value itself.
            Option<string?>[] options = [entity, type, id];
            if (options.Any(option => result.GetResult(option) is { Tokens.Count: 0 }))
            {
                return;
            }

            if (Validate(Token(result, entity), Token(result, type), Token(result, id), requirement) is { } error)
            {
                result.AddError(error);
            }
        });

        return new EntityOptions(entity, type, id, requirement);
    }

    /// <summary>
    /// <see cref="PlayFabCommandHelper.WithClientAsync"/>, with the entity resolved first. When it
    /// can't be, the command fails with exit code 1 and sends nothing.
    /// </summary>
    internal Task<int> WithClientAsync(
        ParseResult parseResult,
        CancellationToken cancellationToken,
        Func<PlayFabApiClient, EntityRef?, OutputOptions, TextWriter, TextWriter, CancellationToken, Task<int>> run) =>
        PlayFabCommandHelper.WithClientAsync(parseResult, cancellationToken, (client, output, stdout, stderr, cancellationToken) =>
            TryResolve(parseResult, stderr, out var entity)
                ? run(client, entity, output, stdout, stderr, cancellationToken)
                : Task.FromResult(1));

    /// <summary>
    /// Resolves the entity this invocation names. On failure, writes the reason to
    /// <paramref name="stderr"/> and returns <c>false</c>.
    /// </summary>
    internal bool TryResolve(ParseResult parseResult, TextWriter stderr, out EntityRef? entity)
    {
        var resolution = Resolve(
            parseResult.GetValue(_entity),
            parseResult.GetValue(_type),
            parseResult.GetValue(_id),
            _requirement,
            () => Program.GetConfiguration(parseResult)["PlayFab:TitleId"]);

        if (resolution.Error is { } error)
        {
            ErrorWriter.WriteMessage(error, stderr);
            entity = null;
            return false;
        }

        entity = resolution.Entity;
        return true;
    }

    /// <summary>
    /// The entity this invocation names, or <c>null</c> when it names none or can't be resolved,
    /// such as for a command's terminal view after it ran.
    /// </summary>
    internal EntityRef? Named(ParseResult parseResult) =>
        Resolve(
            parseResult.GetValue(_entity),
            parseResult.GetValue(_type),
            parseResult.GetValue(_id),
            _requirement,
            () => Program.GetConfiguration(parseResult)["PlayFab:TitleId"]).Entity;

    /// <summary>
    /// Checks how the entity is written, without the title's ID. Returns the error, or
    /// <c>null</c> when the values are usable.
    /// </summary>
    internal static string? Validate(string? entity, string? type, string? id, EntityRequirement requirement)
    {
        if (entity is not null)
        {
            if (type is not null || id is not null)
            {
                return BothFormsError;
            }

            return TrySplit(entity, out _, out _) ? null : FormatError;
        }

        if (type is not null || id is not null)
        {
            if (type is null || id is null)
            {
                return PairError;
            }

            return string.IsNullOrWhiteSpace(type) || string.IsNullOrWhiteSpace(id) ? BlankPairError : null;
        }

        return requirement == EntityRequirement.Required ? RequiredError : null;
    }

    /// <summary>
    /// Resolves the entity from the option values. <paramref name="titleId"/> supplies the
    /// PlayFab title the command runs against, and is read only when the entity is the title.
    /// </summary>
    internal static EntityResolution Resolve(
        string? entity, string? type, string? id, EntityRequirement requirement, Func<string?> titleId)
    {
        if (Validate(entity, type, id, requirement) is { } error)
        {
            return new EntityResolution(null, error);
        }

        if (entity is not null)
        {
            TrySplit(entity, out var entityType, out var entityId);
            if (!string.Equals(entityType, TitleType, StringComparison.OrdinalIgnoreCase))
            {
                return new EntityResolution(new EntityRef(entityType, entityId!), null);
            }

            return ResolveTitle(entity.Trim(), entityId, titleId);
        }

        return type is not null
            ? new EntityResolution(new EntityRef(type.Trim(), id!.Trim()), null)
            : new EntityResolution(null, null);
    }

    private static EntityResolution ResolveTitle(string written, string? namedId, Func<string?> titleId)
    {
        var current = titleId()?.Trim();
        if (string.IsNullOrEmpty(current))
        {
            return new EntityResolution(null, PlayFabApiClient.MissingTitleMessage);
        }

        if (namedId is not null && !string.Equals(namedId, current, StringComparison.OrdinalIgnoreCase))
        {
            return new EntityResolution(
                null,
                $"--entity {written} names a different title than the one this command runs against ({current}).");
        }

        return new EntityResolution(new EntityRef(TitleType, current), null);
    }

    /// <summary>
    /// Splits an <c>--entity</c> value on its first <c>/</c>. <c>title</c> alone has no ID.
    /// Returns <c>false</c> when the value isn't <c>title</c> or <c>type/id</c> with both parts filled in.
    /// </summary>
    private static bool TrySplit(string value, out string type, out string? id)
    {
        var trimmed = value.Trim();
        var separator = trimmed.IndexOf('/');
        if (separator < 0)
        {
            type = trimmed;
            id = null;
            return string.Equals(trimmed, TitleType, StringComparison.OrdinalIgnoreCase);
        }

        type = trimmed[..separator].Trim();
        id = trimmed[(separator + 1)..].Trim();
        return type.Length > 0 && id.Length > 0;
    }

    private static string? Token(CommandResult result, Option<string?> option) =>
        result.GetResult(option)?.Tokens[^1].Value;
}
