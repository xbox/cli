// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text.Json;
using XboxDevCLI.PlayFab.Commands;
using Xunit;

namespace XboxDevCLI.UnitTest;

/// <summary>
/// Coverage for the read-only <c>playfab economy catalog</c> and <c>playfab matchmaking</c>
/// command groups: the request each verb sends, how an item is selected, and what the terminal
/// view shows.
/// </summary>
[Collection("ConsoleRedirect")]
public class CatalogAndMatchmakingCommandTests
{
    private const string ItemId = "11111111-2222-3333-4444-555555555555";

    #region Requests

    [Fact]
    public async Task ItemGet_ById_SendsTheId()
    {
        var result = await PlayFabCommandRunner.InvokeAsync(
            ["playfab", "economy", "catalog", "item", "get", "--item-id", ItemId, "-o", "json"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(EconomyCatalogCommandFactory.GetItemPath, result.Handler.LastRequestUri);
        using var doc = JsonDocument.Parse(result.Handler.LastRequestBody!);
        Assert.Equal(ItemId, doc.RootElement.GetProperty("Id").GetString());
        Assert.False(doc.RootElement.TryGetProperty("AlternateId", out _));
    }

    [Fact]
    public async Task ItemStatus_ById_SendsTheId()
    {
        var result = await PlayFabCommandRunner.InvokeAsync(
            ["playfab", "economy", "catalog", "item", "status", "--item-id", ItemId, "-o", "json"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(EconomyCatalogCommandFactory.GetItemPublishStatusPath, result.Handler.LastRequestUri);
        using var doc = JsonDocument.Parse(result.Handler.LastRequestBody!);
        Assert.Equal(ItemId, doc.RootElement.GetProperty("Id").GetString());
    }

    [Fact]
    public async Task DraftGet_ByAlternateId_SendsTypeAndValue()
    {
        var result = await PlayFabCommandRunner.InvokeAsync(
            ["playfab", "economy", "catalog", "draft", "get", "--alternate-id-type", "FriendlyId", "--alternate-id-value", "nod-arena-bundle", "-o", "json"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(EconomyCatalogCommandFactory.GetDraftItemPath, result.Handler.LastRequestUri);
        using var doc = JsonDocument.Parse(result.Handler.LastRequestBody!);
        var alternateId = doc.RootElement.GetProperty("AlternateId");
        Assert.Equal("FriendlyId", alternateId.GetProperty("Type").GetString());
        Assert.Equal("nod-arena-bundle", alternateId.GetProperty("Value").GetString());
        Assert.False(doc.RootElement.TryGetProperty("Id", out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("--item-id| ")]
    [InlineData("--item-id|" + ItemId + "|--alternate-id-type|FriendlyId|--alternate-id-value|nod-arena-bundle")]
    [InlineData("--alternate-id-type|FriendlyId")]
    public async Task ItemStatus_WithoutOneSelector_FailsWithoutCalling(string selector)
    {
        var result = await PlayFabCommandRunner.InvokeAsync(
            ["playfab", "economy", "catalog", "item", "status", .. selector.Split('|', StringSplitOptions.RemoveEmptyEntries), "-o", "json"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Null(result.Handler.LastRequestUri);
        Assert.Contains("Pass --item-id, or --alternate-id-type and --alternate-id-value.", result.Stderr);
    }

    [Fact]
    public async Task ItemSearch_SendsSearchFilterOrderAndPage()
    {
        var result = await PlayFabCommandRunner.InvokeAsync(
            ["playfab", "economy", "catalog", "item", "search", "--search", "sword", "--filter", "type eq 'bundle'",
             "--order-by", "lastModifiedDate desc", "--limit", "50", "--continuation-token", "tok", "-o", "json"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(EconomyCatalogCommandFactory.SearchItemsPath, result.Handler.LastRequestUri);
        using var doc = JsonDocument.Parse(result.Handler.LastRequestBody!);
        var root = doc.RootElement;
        Assert.Equal("sword", root.GetProperty("Search").GetString());
        Assert.Equal("type eq 'bundle'", root.GetProperty("Filter").GetString());
        Assert.Equal("lastModifiedDate desc", root.GetProperty("OrderBy").GetString());
        Assert.Equal(50, root.GetProperty("Count").GetDouble());
        Assert.Equal("tok", root.GetProperty("ContinuationToken").GetString());
    }

    [Fact]
    public async Task DraftList_SendsFilterAndPage()
    {
        var result = await PlayFabCommandRunner.InvokeAsync(
            ["playfab", "economy", "catalog", "draft", "list", "--filter", "type eq 'bundle'", "--limit", "50", "-o", "json"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(EconomyCatalogCommandFactory.GetEntityDraftItemsPath, result.Handler.LastRequestUri);
        using var doc = JsonDocument.Parse(result.Handler.LastRequestBody!);
        Assert.Equal("type eq 'bundle'", doc.RootElement.GetProperty("Filter").GetString());
        Assert.Equal(50, doc.RootElement.GetProperty("Count").GetDouble());
    }

    [Fact]
    public async Task QueueList_CallsListMatchmakingQueues()
    {
        var result = await PlayFabCommandRunner.InvokeAsync(
            ["playfab", "matchmaking", "queue", "list", "-o", "json"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(MatchmakingCommandFactory.ListMatchmakingQueuesPath, result.Handler.LastRequestUri);
    }

    [Fact]
    public async Task QueueGet_SendsTheName()
    {
        var result = await PlayFabCommandRunner.InvokeAsync(
            ["playfab", "matchmaking", "queue", "get", "--queue-name", "NodArenaRanked", "-o", "json"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains(MatchmakingCommandFactory.GetMatchmakingQueuePath, result.Handler.LastRequestUri);
        using var doc = JsonDocument.Parse(result.Handler.LastRequestBody!);
        Assert.Equal("NodArenaRanked", doc.RootElement.GetProperty("QueueName").GetString());
    }

    #endregion

    #region Terminal views

    [Fact]
    public async Task ItemSearch_ShowsEachItemsNeutralTitle()
    {
        const string response = """
            {"code":200,"status":"OK","data":{"Items":[
              {"Id":"11111111-2222-3333-4444-555555555555","Type":"bundle","Title":{"fr-FR":"Pack Nod Arena","NEUTRAL":"Nod Arena Bundle"},"LastModifiedDate":"2026-12-04T00:00:00Z"},
              {"Id":"22222222-3333-4444-5555-666666666666","Type":"catalogItem","Title":{"NEUTRAL":"Nod Sword"}}
            ]}}
            """;
        using var _ = TestEnvironment.SimulateLiveTerminal();

        var result = await PlayFabCommandRunner.InvokeAsync(
            ["playfab", "economy", "catalog", "item", "search"], responseBody: response);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Nod Arena Bundle", result.Stdout);
        Assert.DoesNotContain("Pack Nod Arena", result.Stdout);
        Assert.Contains("Nod Sword", result.Stdout);
        Assert.Contains("2 items", result.Stdout);
    }

    [Fact]
    public async Task ItemGet_ShowsAlternateIds()
    {
        const string response = """
            {"code":200,"status":"OK","data":{"Item":
              {"Id":"11111111-2222-3333-4444-555555555555","Type":"bundle","Title":{"NEUTRAL":"Nod Arena Bundle"},"AlternateIds":[{"Type":"FriendlyId","Value":"nod-arena-bundle"}]}
            }}
            """;
        using var _ = TestEnvironment.SimulateLiveTerminal();

        var result = await PlayFabCommandRunner.InvokeAsync(
            ["playfab", "economy", "catalog", "item", "get", "--item-id", ItemId], responseBody: response);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Nod Arena Bundle", result.Stdout);
        Assert.Contains("FriendlyId: nod-arena-bundle", result.Stdout);
    }

    #endregion
}
