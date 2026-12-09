// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.CommandLine;
using XboxDevCLI.CommandLine;
using XboxDevCLI.Output;
using XboxDevCLI.PlayFab.Commands;
using XboxDevCLI.Terminal;
using Xunit;

namespace XboxDevCLI.UnitTest;

/// <summary>
/// What <c>xbox playfab mps</c> shows by default: each command's designed view of its response,
/// drawn through the command's own action.
/// </summary>
[Collection("ConsoleRedirect")]
public class MpsTerminalOutputTests
{
    [Fact]
    public async Task BuildGet_ShowsTheBuildsFields()
    {
        const string Build = """
            {"BuildId":"11111111-2222-3333-4444-555555555555","BuildName":"nod-arena-lobby","BuildStatus":"Deployed",
             "OsPlatform":"Windows","ContainerFlavor":"ManagedWindowsServerCore","VmSize":"Standard_D2as_v4",
             "MultiplayerServerCountPerVm":2,"CreationTime":"2026-04-26T22:15:16.7Z",
             "RegionConfigurations":[{"Region":"EastUs","MaxServers":10,"StandbyServers":2},{"Region":"WestUs","MaxServers":4,"StandbyServers":1}]}
            """;

        var (exitCode, stdout) = await RunAsync(Build, "build", "get", "--body", "{}");

        Assert.Equal(0, exitCode);
        Assert.Equal(
            StepRowText.Lines(
                "Name       nod-arena-lobby",
                "Build ID   11111111-2222-3333-4444-555555555555",
                "Status     Deployed",
                "Platform   Windows · ManagedWindowsServerCore",
                "VM size    Standard_D2as_v4   2 servers per VM",
                "Regions    EastUs · WestUs",
                "Created    Apr 26, 2026 22:15 UTC"),
            stdout);
    }

    [Fact]
    public async Task BuildList_ShowsARowPerBuild()
    {
        const string Builds = """
            {"BuildSummaries":[
              {"BuildId":"11111111-2222-3333-4444-555555555555","BuildName":"nod-arena-lobby","CreationTime":"2026-04-26T22:15:16.7Z","RegionConfigurations":[{"Region":"EastUs"}]},
              {"BuildId":"22222222-3333-4444-5555-666666666666","BuildName":"nod-rally","CreationTime":"2026-06-23T22:00:37.702Z","RegionConfigurations":[]}],
             "PageSize":10}
            """;

        var (exitCode, stdout) = await RunAsync(Builds, "build", "list");

        Assert.Equal(0, exitCode);
        Assert.Equal(
            StepRowText.Lines(
                "NAME             BUILD ID                              REGIONS  CREATED",
                "nod-arena-lobby  11111111-2222-3333-4444-555555555555  EastUs   Apr 26, 2026 22:15 UTC",
                "nod-rally        22222222-3333-4444-5555-666666666666  -        Jun 23, 2026 22:00 UTC",
                string.Empty,
                "2 builds"),
            stdout);
    }

    [Fact]
    public async Task BuildAliasGet_ShowsARowPerBuildItSelects()
    {
        const string Alias = """
            {"AliasId":"33333333-4444-5555-6666-777777777777","AliasName":"nod-arena-live","BuildSelectionCriteria":[
              {"BuildWeightDistribution":{"11111111-2222-3333-4444-555555555555":3,"22222222-3333-4444-5555-666666666666":1}}]}
            """;

        var (exitCode, stdout) = await RunAsync(Alias, "build", "alias", "get", "--body", "{}");

        Assert.Equal(0, exitCode);
        Assert.Equal(
            StepRowText.Lines(
                "Name       nod-arena-live",
                "Alias ID   33333333-4444-5555-6666-777777777777",
                "Builds     11111111-2222-3333-4444-555555555555   weight 3",
                "           22222222-3333-4444-5555-666666666666   weight 1"),
            stdout);
    }

    [Fact]
    public async Task CredentialsGet_MasksThePassword()
    {
        const string Credentials = """{"DnsName":"nodpublishers.azurecr.io","Username":"nodarena","Password":"nod-private-password"}""";

        var (exitCode, stdout) = await RunAsync(Credentials, "container-registry", "credentials", "get");

        Assert.Equal(0, exitCode);
        Assert.Equal(
            StepRowText.Lines(
                "DNS name   nodpublishers.azurecr.io",
                "Username   nodarena",
                "Password   ********   Shown with --output json"),
            stdout);
    }

    [Fact]
    public async Task QuotaGet_ShowsARowPerRegionAndVmFamily()
    {
        const string Quotas = """
            {"Quotas":{"CoreCapacities":[
              {"Region":"EastUs","VmFamily":"Dasv4","Available":40,"Total":100},
              {"Region":"WestUs","VmFamily":"Dasv4","Available":8,"Total":8}]}}
            """;

        var (exitCode, stdout) = await RunAsync(Quotas, "quota", "get");

        Assert.Equal(0, exitCode);
        Assert.Equal(
            StepRowText.Lines(
                "EastUs   Dasv4   40 of 100 cores available",
                "WestUs   Dasv4   8 of 8 cores available"),
            stdout);
    }

    [Fact]
    public async Task AChangeWithAnEmptyResponse_SaysWhatChanged()
    {
        var (exitCode, stdout) = await RunAsync("{}", "build", "delete", "--body", "{}", "--confirm");

        Assert.Equal(0, exitCode);
        Assert.Equal(StepRowText.Lines("● Deleted     Build"), stdout);
    }

    [Fact]
    public async Task JsonOutputIsTheResponse()
    {
        var (exitCode, stdout) = await RunAsync("""{"Status":"Enabled"}""", "title", "status", "--output", "json-compact");

        Assert.Equal(0, exitCode);
        Assert.Equal("""{"code":200,"status":"OK","data":{"Status":"Enabled"}}""" + Environment.NewLine, stdout);
    }

    [Fact]
    public void AssetUpload_NamesTheUploadedAsset()
    {
        using var stdout = new StringWriter();
        using var _ = TestEnvironment.SimulateTerminal();
        var output = new OutputOptions("terminal", DataOnly: false, Terminal: GetLeafTerminal("asset", "upload"));

        ResultWriter.Write("""{"AssetName":"gameserver.zip","Status":"Uploaded"}""", output, stdout, TextWriter.Null, envelope: false);

        Assert.Equal(StepRowText.Lines("↑ Uploaded    gameserver.zip"), stdout.ToString());
    }

    private static TerminalView GetLeafTerminal(params string[] path)
    {
        Command command = MpsCommandFactory.CreateMpsCommand();
        foreach (var name in path)
        {
            command = command.Subcommands.Single(subcommand => subcommand.Name == name);
        }

        return CommandMetadataRegistry.GetMetadata(command).Terminal!;
    }

    private static async Task<(int ExitCode, string Stdout)> RunAsync(string data, params string[] command)
    {
        using var _ = TestEnvironment.SimulateTerminal();
        var result = await PlayFabCommandRunner.InvokeAsync(
            ["playfab", "mps", .. command], responseBody: $$"""{"code":200,"status":"OK","data":{{data}}}""");
        Assert.Empty(result.ParseResult.Errors);
        return (result.ExitCode, result.Stdout);
    }
}
