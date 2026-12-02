// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Text;
using System.Text.Json.Nodes;
using XboxDevCLI.PlayFab.Commands;
using XboxDevCLI.Safety;
using Xunit;

namespace XboxDevCLI.UnitTest;

/// <summary>
/// Named options such as <c>--build</c> set one request field each, alone or alongside
/// <c>--body</c> and <c>--body-file</c>, which may not set the same field.
/// </summary>
[Collection("ConsoleRedirect")]
public class MpsNamedOptionsTests
{
    private const string BuildId = "11111111-2222-3333-4444-555555555555";

    public static TheoryData<string> NamedFieldPaths() => [.. MpsCommandFactory.NamedFields.Keys];

    [Theory]
    [MemberData(nameof(NamedFieldPaths))]
    public async Task EachCommandsNamedOptions_SetTheirFields(string apiPath)
    {
        var command = MpsCommandFactory.ApiCommands.Single(c => c.ApiPath == apiPath);
        var fields = MpsCommandFactory.NamedFields[apiPath];
        string[] arguments = [.. command.Path, .. fields.SelectMany(f => new[] { f.Option, $"value-{f.Field}" }), "--output", "json"];
        if (DestructiveOperations.IsDestructive(apiPath))
        {
            arguments = [.. arguments, "--confirm"];
        }

        var result = await InvokeAsync(arguments);

        Assert.Equal(0, result.ExitCode);
        var sent = JsonNode.Parse(result.Handler.LastRequestBody!)!.AsObject();
        Assert.Equal(fields.Length, sent.Count);
        Assert.All(fields, f => Assert.Equal($"value-{f.Field}", (string?)sent[f.Field]));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task EmptyBody_WithNamedOption_IsRefused(string stdinText)
    {
        using var stdin = new MemoryStream(Encoding.UTF8.GetBytes(stdinText));

        var result = await InvokeAsync(["build", "update-name", "--build", BuildId, "--body-file", "-"], stdin);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("isn't valid JSON", result.Stderr, StringComparison.Ordinal);
        Assert.Null(result.Handler.LastRequest);
    }

    [Fact]
    public async Task NamedOption_SendsOnlyItsField()
    {
        var result = await InvokeAsync(["server", "get-logs", "--server-id", "SERVER123"]);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal("""{"ServerId":"SERVER123"}""", result.Handler.LastRequestBody);
    }

    [Fact]
    public async Task NamedOptions_CombineWithBodyFields()
    {
        using var stdin = new MemoryStream(Encoding.UTF8.GetBytes("""{"Username":"nod-dev"}"""));

        var result = await InvokeAsync(
            ["remote-user", "create", "--build", BuildId, "--region", "EastUs", "--vm-id", "VM123", "--body-file", "-"],
            stdin);

        Assert.Equal(0, result.ExitCode);
        var sent = JsonNode.Parse(result.Handler.LastRequestBody!)!.AsObject();
        Assert.Equal("nod-dev", (string?)sent["Username"]);
        Assert.Equal(BuildId, (string?)sent["BuildId"]);
        Assert.Equal("EastUs", (string?)sent["Region"]);
        Assert.Equal("VM123", (string?)sent["VmId"]);
    }

    [Theory]
    [InlineData("BuildId")]
    [InlineData("buildId")]
    public async Task SameFieldInBody_IsRefusedAndSendsNothing(string bodyField)
    {
        var result = await InvokeAsync(["build", "get", "--build", BuildId, "--body", $$"""{"{{bodyField}}":"other"}"""]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("--build sets BuildId, which the --body request body also sets", result.Stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("other", result.Stderr, StringComparison.Ordinal);
        Assert.Null(result.Handler.LastRequest);
    }

    [Theory]
    [InlineData("[]", "must be a JSON object")]
    [InlineData("{", "isn't valid JSON")]
    [InlineData("""{"BuildName":"a","BuildName":"b"}""", "isn't valid JSON or repeats a field")]
    public async Task BodyThatIsNotAnObject_IsRefused(string body, string error)
    {
        var result = await InvokeAsync(["build", "get", "--build", BuildId, "--body", body]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains(error, result.Stderr, StringComparison.Ordinal);
        Assert.Null(result.Handler.LastRequest);
    }

    [Fact]
    public async Task DestructiveCommand_WithNamedOption_StillNeedsConfirm()
    {
        var originalIn = Console.In;
        Console.SetIn(new StringReader("no\n"));
        try
        {
            var refused = await InvokeAsync(["build", "delete", "--build", BuildId]);
            Assert.Equal(1, refused.ExitCode);
            Assert.Null(refused.Handler.LastRequest);
        }
        finally
        {
            Console.SetIn(originalIn);
        }

        var confirmed = await InvokeAsync(["build", "delete", "--build", BuildId, "--confirm"]);
        Assert.Equal(0, confirmed.ExitCode);
        Assert.Equal($$"""{"BuildId":"{{BuildId}}"}""", confirmed.Handler.LastRequestBody);
    }

    private static Task<PlayFabInvocation> InvokeAsync(string[] arguments, Stream? stdin = null) =>
        PlayFabCommandRunner.InvokeAsync(["playfab", "mps", .. arguments], stdin);
}
