// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using XboxDevCLI.Commands;
using XboxDevCLI.Terminal;
using Xunit;

namespace XboxDevCLI.UnitTest;

public class XboxPartnerGameDetailsFormatterTests
{
    private static readonly TerminalCapabilities Plain = new(IsTerminal: true, Color: false, Live: false, Unicode: true, Width: 100);

    [Fact]
    public void Write_ShowsEveryFieldOfEachGame_OrderedByTitleIdAndName_AndCountsThem()
    {
        var output = Render(
            """
            {
              "games": [
                {
                  "productId": "def",
                  "storeId": "9N0000000001",
                  "xboxTitleId": "12345678",
                  "name": "Nod Rally",
                  "packageIdentityName": "Nod.Rally",
                  "packageIdentityPublisher": "CN=Nod Publishers",
                  "packageFamilyName": "Nod.Rally_def456",
                  "msaAppId": "0000000040ABCDF0"
                },
                {
                  "productId": "abc",
                  "storeId": "9N0000000000",
                  "xboxTitleId": "12345678",
                  "SCID": "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
                  "primaryDevelopmentSandbox": "TESTSB.42",
                  "name": "Nod Arena",
                  "packageIdentityName": "Nod.Arena",
                  "packageIdentityPublisher": "CN=Nod Publishers",
                  "packageFamilyName": "Nod.Arena_abc123",
                  "msaAppId": "0000000040ABCDEF"
                }
              ]
            }
            """);

        Assert.Equal(
            Lines(
                "Name           Nod Arena",
                "Title ID       12345678",
                "Store ID       9N0000000000",
                "SCID           aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee",
                "Dev sandbox    TESTSB.42",
                "Package name   Nod.Arena",
                "Publisher      CN=Nod Publishers",
                "Family name    Nod.Arena_abc123",
                "MSA app ID     0000000040ABCDEF",
                string.Empty,
                "Name           Nod Rally",
                "Title ID       12345678",
                "Store ID       9N0000000001",
                "SCID           -",
                "Dev sandbox    -",
                "Package name   Nod.Rally",
                "Publisher      CN=Nod Publishers",
                "Family name    Nod.Rally_def456",
                "MSA app ID     0000000040ABCDF0",
                string.Empty,
                "2 games"),
            output);
    }

    [Fact]
    public void Write_SanitizesValuesThatCouldBreakTheLayout()
    {
        var output = Render(
            """
            {"games":[{"storeId":"9N0000000000","xboxTitleId":"12345678","name":"Nod\r\nArena","packageIdentityName":"Nod\u2028Rally"}]}
            """);

        Assert.Contains("Name           Nod  Arena", output, StringComparison.Ordinal);
        Assert.Contains("Package name   Nod Rally", output, StringComparison.Ordinal);
        Assert.DoesNotContain('\u2028', output);
    }

    [Fact]
    public void Write_SaysWhenThereAreNoGames()
    {
        Assert.Equal(Lines("No games found."), Render("""{"games":[]}"""));
    }

    private static string Render(string response)
    {
        using var stdout = new StringWriter();
        using var _ = TerminalStream.Simulate(Plain);
        XboxPartnerGameDetailsFormatter.Write(response, stdout);
        return stdout.ToString();
    }

    private static string Lines(params string[] lines) =>
        string.Concat(lines.Select(line => line + Environment.NewLine));
}
