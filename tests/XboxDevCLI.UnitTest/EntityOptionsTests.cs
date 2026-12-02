// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using XboxDevCLI.PlayFab.Commands;
using XboxDevCLI.Services;
using Xunit;

namespace XboxDevCLI.UnitTest;

/// <summary>
/// Coverage for <see cref="EntityOptions"/>, the <c>--entity</c>, <c>--entity-type</c>, and
/// <c>--entity-id</c> options the PlayFab entity commands share.
/// </summary>
public class EntityOptionsTests
{
    private static string? Title() => "ABC123";

    [Theory]
    [InlineData("title_player_account/TITLEPLAYER123", "title_player_account", "TITLEPLAYER123")]
    [InlineData("character/a/b", "character", "a/b")]
    [InlineData("title", "title", "ABC123")]
    [InlineData("title/ABC123", "title", "ABC123")]
    [InlineData("Title/abc123", "title", "ABC123")]
    public void Resolve_Entity_ReturnsTheEntity(string value, string type, string id)
    {
        var resolution = EntityOptions.Resolve(value, null, null, EntityRequirement.Required, Title);

        Assert.Null(resolution.Error);
        Assert.Equal(new EntityRef(type, id), resolution.Entity);
    }

    [Fact]
    public void Resolve_Pair_ReturnsTheEntity()
    {
        var resolution = EntityOptions.Resolve(null, "title_player_account", "TITLEPLAYER123", EntityRequirement.Required, Title);

        Assert.Equal(new EntityRef("title_player_account", "TITLEPLAYER123"), resolution.Entity);
    }

    [Theory]
    [InlineData("title_player_account")]
    [InlineData("/TITLEPLAYER123")]
    [InlineData("title_player_account:TITLEPLAYER123")]
    [InlineData("title_player_account/")]
    [InlineData("  ")]
    public void Resolve_MalformedEntity_ReturnsTheFormatError(string value)
    {
        var resolution = EntityOptions.Resolve(value, null, null, EntityRequirement.Optional, Title);

        Assert.Null(resolution.Entity);
        Assert.Equal(EntityOptions.FormatError, resolution.Error);
    }

    [Theory]
    [InlineData("title_player_account", null, EntityOptions.BothFormsError)]
    [InlineData(null, "TITLEPLAYER123", EntityOptions.BothFormsError)]
    public void Resolve_EntityWithPair_ReturnsTheBothFormsError(string? type, string? id, string expected)
    {
        var resolution = EntityOptions.Resolve("title_player_account/TITLEPLAYER123", type, id, EntityRequirement.Required, Title);

        Assert.Equal(expected, resolution.Error);
    }

    [Theory]
    [InlineData("title_player_account", null, EntityOptions.PairError)]
    [InlineData(null, "TITLEPLAYER123", EntityOptions.PairError)]
    [InlineData(" ", "TITLEPLAYER123", EntityOptions.BlankPairError)]
    public void Resolve_IncompletePair_ReturnsAnError(string? type, string? id, string expected)
    {
        var resolution = EntityOptions.Resolve(null, type, id, EntityRequirement.Optional, Title);

        Assert.Equal(expected, resolution.Error);
    }

    [Fact]
    public void Resolve_OtherTitle_ReturnsTheMismatchError()
    {
        var resolution = EntityOptions.Resolve("title/XYZ789", null, null, EntityRequirement.Required, Title);

        Assert.Null(resolution.Entity);
        Assert.Equal(
            "--entity title/XYZ789 names a different title than the one this command runs against (ABC123).",
            resolution.Error);
    }

    [Fact]
    public void Resolve_TitleWithoutATitle_ReturnsTheMissingTitleMessage()
    {
        var resolution = EntityOptions.Resolve("title", null, null, EntityRequirement.Required, () => null);

        Assert.Equal(PlayFabApiClient.MissingTitleMessage, resolution.Error);
    }

    [Theory]
    [InlineData(nameof(EntityRequirement.Required), EntityOptions.RequiredError)]
    [InlineData(nameof(EntityRequirement.Optional), null)]
    public void Resolve_NoEntity_FollowsTheRequirement(string requirementName, string? error)
    {
        var resolution = EntityOptions.Resolve(null, null, null, Enum.Parse<EntityRequirement>(requirementName), Title);

        Assert.Equal(error, resolution.Error);
        Assert.Null(resolution.Entity);
    }

    [Theory]
    [InlineData("file list")]
    [InlineData("file download --name save.json")]
    [InlineData("file upload --file save.json")]
    [InlineData("file delete save.json --confirm")]
    [InlineData("experiment treatment get")]
    public void CommandsWithoutAnEntity_FailToParse(string command)
    {
        var result = Parse($"--playfab-title-id ABC123 playfab {command}");

        Assert.Contains(result.Errors, e => e.Message == EntityOptions.RequiredError);
    }

    [Theory]
    [InlineData("economy inventory list", false)]
    [InlineData("experiment treatment get", false)]
    [InlineData("file list", true)]
    public void EntityHelp_OffersTitleOnlyWhereItIsATarget(string command, bool offersTitle)
    {
        var leaf = (Command)Parse($"playfab {command}").CommandResult.Command;
        var description = leaf.Options.Single(o => o.Name == EntityOptions.Name).Description!;

        Assert.Equal(offersTitle, description.Contains("or title for this title", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("--entity title_player_account", EntityOptions.FormatError)]
    [InlineData("--entity title_player_account/P1 --entity-id P1", EntityOptions.BothFormsError)]
    [InlineData("--entity-id P1", EntityOptions.PairError)]
    public void Parse_MistakesInTheEntity_AreParseErrors(string entity, string expected)
    {
        var result = Parse($"playfab file list {entity}");

        Assert.Contains(result.Errors, e => e.Message == expected);
    }

    [Fact]
    public void TryResolve_ExplicitTitle_SendsItQuietly()
    {
        var (options, parseResult) = ParseWith(EntityRequirement.Optional, "probe --entity title --playfab-title-id ABC123");
        var stderr = new StringWriter();

        Assert.True(options.TryResolve(parseResult, stderr, out var entity));

        Assert.Equal(new EntityRef("title", "ABC123"), entity);
        Assert.Equal(string.Empty, stderr.ToString());
    }

    [Fact]
    public void TryResolve_OptionalAndOmitted_ReturnsNoEntity()
    {
        var (options, parseResult) = ParseWith(EntityRequirement.Optional, "probe --playfab-title-id ABC123");

        Assert.True(options.TryResolve(parseResult, new StringWriter(), out var entity));

        Assert.Null(entity);
    }

    [Fact]
    public void TryResolve_OtherTitle_WritesTheErrorAndFails()
    {
        var (options, parseResult) = ParseWith(EntityRequirement.Required, "probe --entity title/XYZ789 --playfab-title-id ABC123");
        var stderr = new StringWriter();

        Assert.False(options.TryResolve(parseResult, stderr, out var entity));

        Assert.Null(entity);
        Assert.Contains("names a different title", stderr.ToString());
    }

    private static ParseResult Parse(string args) =>
        Program.BuildRootCommand().Parse(args, Program.NoResponseFileConfig);

    private static (EntityOptions Options, ParseResult Result) ParseWith(EntityRequirement requirement, string args)
    {
        var root = Program.BuildRootCommand();
        var probe = new Command("probe");
        var options = EntityOptions.AddTo(probe, "The entity", requirement);
        probe.Options.Add(new Option<string?>("--playfab-title-id"));
        root.Subcommands.Add(probe);
        var result = root.Parse(args, Program.NoResponseFileConfig);
        Program.Prepare(result);
        return (options, result);
    }
}
