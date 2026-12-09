// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Net;
using XboxDevCLI.PlayFab.Commands;
using Xunit;

namespace XboxDevCLI.UnitTest;

[Collection("ConsoleRedirect")]
public class PlayFabFileTransferRedactionTests
{
    private const string ProfileVersionOkJson = """{"code":200,"status":"OK","data":{"ProfileVersion":8}}""";

    private static Task<HttpResponseMessage> OkAsync(string json) =>
        Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });

    [Theory]
    [InlineData("download", false)]
    [InlineData("download", true)]
    [InlineData("upload", false)]
    [InlineData("upload", true)]
    public async Task FileTransfers_DontPrintTheSignedStorageUrl(string operation, bool verbose)
    {
        const string Url = "https://nodpublishers.blob.core.windows.net/files/save.json?sv=2025-01-05&sig=SASSECRET123&sp=rw";
        var directory = Directory.CreateTempSubdirectory();
        var file = Path.Combine(directory.FullName, "save.json");
        await File.WriteAllTextAsync(file, "{}");
        var api = new AsyncRoutingHandler((request, _) => OkAsync(
            request.RequestUri!.AbsolutePath switch
            {
                FileCommandFactory.GetFilesPath =>
                    """{"code":200,"status":"OK","data":{"Metadata":{"save.json":{"FileName":"save.json","DownloadUrl":"__URL__"}}}}""".Replace("__URL__", Url),
                FileCommandFactory.InitiateFileUploadsPath =>
                    """{"code":200,"status":"OK","data":{"ProfileVersion":7,"UploadDetails":[{"FileName":"save.json","UploadUrl":"__URL__"}]}}""".Replace("__URL__", Url),
                _ => ProfileVersionOkJson,
            }));
        var blob = new AsyncRoutingHandler((_, _) => OkAsync("{}"));
        var originalOut = Console.Out;
        var originalError = Console.Error;
        var originalApiFactory = Program.ApiClientFactory;
        var originalBlobFactory = FileCommandFactory.BlobClientFactory;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            Program.ApiClientFactory = _ => PlayFabTestClient.Create(api);
            FileCommandFactory.BlobClientFactory = () => new HttpClient(blob);
            string[] target = ["playfab", "file", operation, "--playfab-title-id", "ABC123",
                "--entity-id", "TITLEPLAYER123", "--entity-type", "title_player_account"];
            string[] options = operation == "upload"
                ? ["--file", file, "--name", "save.json"]
                : ["--name", "save.json", "--dest", file];

            var exit = await Program.Main([.. target, .. options, .. verbose ? new[] { "--verbose" } : []]);

            Assert.Equal(0, exit);
            Assert.Empty(stdout.ToString());
            Assert.DoesNotContain("SASSECRET123", stderr.ToString(), StringComparison.Ordinal);
            Assert.Contains(operation == "upload" ? "Uploaded" : "Downloaded", stderr.ToString(), StringComparison.Ordinal);
            var transfer = Assert.Single(blob.Requests);
            Assert.Equal(Url, transfer.Uri);
        }
        finally
        {
            Program.ApiClientFactory = originalApiFactory;
            FileCommandFactory.BlobClientFactory = originalBlobFactory;
            Console.SetOut(originalOut);
            Console.SetError(originalError);
            directory.Delete(recursive: true);
        }
    }
}
