// Copyright (c) Microsoft Corporation.
// Licensed under the MIT License.

using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using XboxDevCLI.Commands;
using XboxDevCLI.Presentation;
using XboxDevCLI.Terminal;
using Xunit;

namespace XboxDevCLI.UnitTest;

/// <summary>Tests <c>xbox xbl relying-party</c> and <c>xbox xbl business-partner</c>.</summary>
[Collection("ConsoleRedirect")]
public sealed class XboxLiveAccountCommandTests : IDisposable
{
    private const string Routes = "/xboxpartner/v1/xboxlive/";

    private const string Partner = "11111111-2222-3333-4444-555555555555";

    private const string Saved = "· Next | xbox xbl config publish --scope account";

    private static readonly Lazy<X509Certificate2> Certificate = new(() =>
    {
        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=api.nodpublishers.com", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 1, 19, 0, 0, 0, TimeSpan.Zero));
    });

    private readonly string _directory = Directory.CreateTempSubdirectory("xbox-account-").FullName;

    /// <summary>A public certificate in PEM, as a relying party's encryption certificate.</summary>
    internal static string CertificatePem => Certificate.Value.ExportCertificatePem();

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static string RelyingParty(string? notAfter = "2027-01-19T00:00:00+00:00") => JsonSerializer.Serialize(new
    {
        name = "rp://api.nodpublishers.com/",
        fileName = "relyingparty-22222222-3333-4444-5555-666666666666.xml",
        businessPartnerId = Partner,
        lifetimeInHours = 16,
        encryptionType = notAfter is null ? null : "PublicKeyEncryption",
        jkuEnabled = notAfter is not null,
        claims = new[] { "http://schemas.microsoft.com/xbox/2011/07/claims/user/agegroup" },
        encryptionCertificate = notAfter is null
            ? null
            : new { thumbprint = "9F1C", subject = "CN=api.nodpublishers.com", notBefore = "2026-01-01T00:00:00+00:00", notAfter },
    });

    private const string BusinessPartner =
        """{"businessPartnerId":"11111111-2222-3333-4444-555555555555","name":"Nod Arena services","type":"Partner","isDefault":false}""";

    private const string DefaultPartner =
        """{"businessPartnerId":"22222222-3333-4444-5555-666666666666","name":"","type":"Partner","isDefault":true}""";

    private static string BusinessPartners(params string[] partners) =>
        "{\"businessPartners\":[" + string.Join(',', partners) + "]}";

    /// <summary>Answers relying-party create's read of the business partners, and everything else with <c>respond</c>.</summary>
    private static RoutingHttpHandler WithPartners(Func<RecordedRequest, HttpResponseMessage> respond) =>
        new(request => request.Route == "businesspartners"
            ? RoutingHttpHandler.Json(BusinessPartners(DefaultPartner, BusinessPartner))
            : respond(request));

    private static RecordedRequest[] Writes(RoutingHttpHandler handler) =>
        [.. handler.Requests.Where(request => request.Route != "businesspartners")];

    [Theory]
    [InlineData("relyingparties/get", """{"name":"api.nodpublishers.com"}""", "relying-party", "get", " api.nodpublishers.com ")]
    [InlineData("businesspartners/get", """{"businessPartnerId":"11111111-2222-3333-4444-555555555555"}""", "business-partner", "get", Partner)]
    [InlineData("businesspartners/get", """{"businessPartnerId":"11111111-2222-3333-4444-555555555555"}""", "business-partner", "get", " nod arena SERVICES ")]
    [InlineData(
        "relyingparties/create",
        """{"name":"rp://api.nodpublishers.com/","encryptionCertificate":"{der}","businessPartnerId":"11111111-2222-3333-4444-555555555555"}""",
        "relying-party", "create", "api.nodpublishers.com", "--certificate-file", "{cer}", "--business-partner", "Nod Arena services", "-y")]
    [InlineData(
        "relyingparties/create",
        """{"sellerId":1234567,"name":"rp://api.nodpublishers.com/","encryptionCertificate":"{der}","businessPartnerId":"11111111-2222-3333-4444-555555555555","lifetimeInHours":4,"jkuEnabled":false,"claims":["urn:a","urn:b"]}""",
        "relying-party", "create", "api.nodpublishers.com", "--certificate-file", "{pem}", "--business-partner", Partner,
        "--lifetime-hours", "4", "--jku-enabled", "false", "--claim", "urn:a", "--claim", "urn:b", "--seller-id", "1234567", "--confirm")]
    [InlineData(
        "relyingparties/create",
        """{"name":"rp://api.nodpublishers.com/","encryptionCertificate":"{der}","businessPartnerId":"11111111-2222-3333-4444-555555555555"}""",
        "relying-party", "create", "rp://api.nodpublishers.com", "--certificate-file", "{cer}", "--business-partner", Partner, "-y")]
    [InlineData(
        "relyingparties/update",
        """{"name":"rp://api.nodpublishers.com/","encryptionCertificate":"{der}","lifetimeInHours":8,"jkuEnabled":true}""",
        "relying-party", "save", "rp://api.nodpublishers.com/", "--certificate-file", "{pem}", "--lifetime-hours", "8", "--jku-enabled")]
    [InlineData(
        "businesspartners/create",
        """{"sellerId":1234567,"name":"Nod Arena services","type":"Partner"}""",
        "business-partner", "create", "--name", " Nod Arena services ", "--type", "Partner", "--seller-id", "1234567", "--confirm")]
    [InlineData(
        "businesspartners/update",
        """{"businessPartnerId":"11111111-2222-3333-4444-555555555555","name":"Nod Arena services"}""",
        "business-partner", "save", Partner, "--name", "Nod Arena services")]
    [InlineData(
        "businesspartners/update",
        """{"businessPartnerId":"11111111-2222-3333-4444-555555555555","name":"Nod Arena backend"}""",
        "business-partner", "save", "Nod Arena services", "--name", "Nod Arena backend")]
    public async Task EachCommand_SendsTheRequestTheServiceExpects_AndWritesItsResponse(
        string route, string body, params string[] arguments)
    {
        const string Response = """{"name":"rp://api.nodpublishers.com/"}""";
        var handler = WithPartners(_ => RoutingHttpHandler.Json(Response));

        var run = await InvokeAsync(handler, [.. Prepare(arguments), "--output", "json-compact"]);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(Response, run.Stdout.Trim());
        var request = Assert.Single(Writes(handler));
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(Routes + route, request.Path);
        Assert.Equal(Normalize(body.Replace("{der}", Convert.ToBase64String(Certificate.Value.RawData))), Normalize(request.Text));
        Assert.Equal(
            route.Contains('/', StringComparison.Ordinal) && !route.EndsWith("/get", StringComparison.Ordinal),
            StepRowText.Flat(run.Stderr).Contains(Saved, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("relyingparties", "relyingParties", """{"sellerId":1234567}""", "relying-party", "list", "--seller-id", "1234567")]
    [InlineData("businesspartners", "businessPartners", "{}", "business-partner", "list")]
    public async Task List_WritesABareArray_AsTheOtherXblListsDo(
        string route, string collection, string body, params string[] arguments)
    {
        const string Items = """[{"name":"rp://api.nodpublishers.com/"},{"name":"Nod Arena services"}]""";
        var handler = new RoutingHttpHandler(_ => RoutingHttpHandler.Json("{\"" + collection + "\":" + Items + "}"));

        var run = await InvokeAsync(handler, [.. arguments, "--output", "json-compact"]);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(Items, run.Stdout.Trim());
        var request = Assert.Single(handler.Requests);
        Assert.Equal(Routes + route, request.Path);
        Assert.Equal(body, request.Text);
    }

    [Fact]
    public async Task RelyingPartyCreate_WithoutClaim_NamesTheDefaultClaimsOnStderr()
    {
        string created = JsonSerializer.Serialize(new
        {
            name = "rp://api.nodpublishers.com/",
            claims = new[] { RelyingPartyClaims.Named("agg").Uri, RelyingPartyClaims.Named("gtg").Uri, "urn:a" },
        });
        var handler = new RoutingHttpHandler(_ => RoutingHttpHandler.Json(created));

        var run = await InvokeAsync(handler, [.. Prepare(["relying-party", "create", "api.nodpublishers.com", "--certificate-file", "{pem}", "--business-partner", Partner, "-y"])]);

        Assert.Equal(0, run.ExitCode);
        Assert.Contains(
            "has the default claims for its business partner's type: gtg, urn:a, plus the ones every relying party carries.",
            run.Stderr,
            StringComparison.Ordinal);
        Assert.Contains(Saved, StepRowText.Flat(run.Stderr), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RelyingPartyCreate_WithClaim_DoesntAnnounceDefaults()
    {
        var handler = new RoutingHttpHandler(_ => RoutingHttpHandler.Json(RelyingParty()));

        var run = await InvokeAsync(
            handler, [.. Prepare(["relying-party", "create", "api.nodpublishers.com", "--certificate-file", "{pem}", "--business-partner", Partner, "-y", "--claim", "GTG"])]);

        Assert.Equal(0, run.ExitCode);
        Assert.DoesNotContain("default claims", run.Stderr, StringComparison.Ordinal);
        Assert.Contains(RelyingPartyClaims.Named("gtg").Uri, Assert.Single(handler.Requests).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RelyingPartySave_NoLongerAcceptsClaim()
    {
        var handler = new RoutingHttpHandler(_ => RoutingHttpHandler.Json(RelyingParty()));

        var run = await InvokeAsync(handler, "relying-party", "save", "api.nodpublishers.com", "--claim", "gtg");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("create", "--claim")]
    [InlineData("save", "--add-claim")]
    [InlineData("save", "--remove-claim")]
    public void ClaimOptions_CompleteTheShortNames(string subcommand, string option)
    {
        var command = RelyingPartyCommandFactory.Create().Subcommands.Single(command => command.Name == subcommand);

        var parse = command.Parse(["rp://api.nodpublishers.com/", option, "g"]);

        Assert.Contains("gtg", parse.GetCompletions().Select(completion => completion.Label));
    }

    [Fact]
    public async Task RelyingPartySave_AddAndRemoveClaim_SendsOnlyTheChange_WithoutReadingItsClaims()
    {
        var handler = new RoutingHttpHandler(_ => RoutingHttpHandler.Json(RelyingParty()));

        var run = await InvokeAsync(
            handler, "relying-party", "save", "rp://api.nodpublishers.com/", "--add-claim", "PTX", "--add-claim", "urn:a",
            "--add-claim", "ptx", "--remove-claim", "upi", "--seller-id", "1234567");

        Assert.Equal(0, run.ExitCode);
        var request = Assert.Single(handler.Requests);
        Assert.Equal(Routes + "relyingparties/update", request.Path);
        Assert.Equal(
            Normalize(JsonSerializer.Serialize(new
            {
                sellerId = 1234567,
                name = "rp://api.nodpublishers.com/",
                addClaims = new[] { RelyingPartyClaims.Named("ptx").Uri, "urn:a" },
                removeClaims = new[] { RelyingPartyClaims.Named("upi").Uri },
            })),
            Normalize(request.Text));
    }

    [Fact]
    public void TheRelyingPartyDocs_ListEveryClaimShortName_WithItsUri()
    {
        string directory = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(directory, "XboxDevCLI.sln")))
        {
            directory = Path.GetDirectoryName(directory)!;
        }

        string docs = Path.Combine(directory, "docs", "public");
        string page = Path.Combine(Directory.Exists(docs) ? docs : Path.Combine(directory, "docs"), "commands", "xbl", "relying-party.md");
        var documented = File.ReadAllLines(page)
            .Select(line => System.Text.RegularExpressions.Regex.Match(line, @"^\| `([a-z]{3})` \| [^|]+ \| `([^`]+)` \| (Yes|No) \|$"))
            .Where(match => match.Success)
            .Select(match => (match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value == "Yes"));

        Assert.Equal(RelyingPartyClaims.All.Select(claim => (claim.ShortName, claim.Uri, claim.Mandatory)), documented);
    }

    [Theory]
    [InlineData("PublicKeyEncryption", false, "http://schemas.microsoft.com/xbox/2011/07/claims/user/gamertag",
        "! JKU is strongly recommended.", "relying-party", "save", "api.nodpublishers.com", "--jku-enabled", "false")]
    [InlineData("PublicKeyEncryption", true, "http://schemas.microsoft.com/xbox/2013/03/claims/user/pwid",
        "! The User Pairwise ID (upi) claim", "relying-party", "create", "api.nodpublishers.com", "--certificate-file", "{pem}", "--business-partner", Partner, "-y")]
    [InlineData("SharedKeyEncryption", false, "http://schemas.microsoft.com/xbox/2011/07/claims/user/gamertag",
        null, "relying-party", "save", "api.nodpublishers.com", "--lifetime-hours", "4")]
    public async Task RelyingPartyWrites_WarnAsPartnerCenterDoes(
        string encryptionType, bool jkuEnabled, string claim, string? warning, params string[] arguments)
    {
        string response = JsonSerializer.Serialize(
            new { name = "rp://api.nodpublishers.com/", encryptionType, jkuEnabled, claims = new[] { claim } });

        var run = await InvokeAsync(WithPartners(_ => RoutingHttpHandler.Json(response)), Prepare(arguments));

        Assert.Equal(0, run.ExitCode);
        string[] warnings =
            [
                .. run.Stderr.Split(Environment.NewLine).Where(line =>
                    line.StartsWith("! ", StringComparison.Ordinal) && !line.StartsWith("! Create ", StringComparison.Ordinal)),
            ];
        Assert.Equal(warning is null ? 0 : 1, warnings.Length);
        Assert.All(warnings, line => Assert.StartsWith(warning!, line, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(
        "relying-party",
        "^NAME +BUSINESS PARTNER ID +LIFETIME HOURS +CERTIFICATE EXPIRES *$",
        "^rp://api.nodpublishers.com/ +11111111-2222-3333-4444-555555555555 +16 +2027-01-19 *$",
        "^rp://api.nodpublishers.com/ +11111111-2222-3333-4444-555555555555 +16 +- *$")]
    [InlineData(
        "business-partner",
        "^ID +NAME +TYPE +DEFAULT *$",
        "^11111111-2222-3333-4444-555555555555 +Nod Arena services +Partner +false *$",
        "^11111111-2222-3333-4444-555555555555 +Nod Arena services +Partner +false *$")]
    public async Task List_TableOutput_ShowsTheDeclaredColumns(string group, string header, string first, string second)
    {
        string list = group == "relying-party"
            ? $$"""{"relyingParties":[{{RelyingParty()}},{{RelyingParty(notAfter: null)}}]}"""
            : $$"""{"businessPartners":[{{BusinessPartner}},{{BusinessPartner}}]}""";

        var run = await InvokeAsync(new RoutingHttpHandler(_ => RoutingHttpHandler.Json(list)), group, "list", "--output", "table");

        Assert.Equal(0, run.ExitCode);
        var lines = run.Stdout.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Matches(header, lines[0]);
        Assert.Matches(first, lines[^2]);
        Assert.Matches(second, lines[^1]);
    }

    [Fact]
    public async Task RelyingPartyGet_ListsEveryClaim_SoSaveCanBeGivenThemAll()
    {
        string party = RelyingParty().Replace(
            "\"claims\":[\"http://schemas.microsoft.com/xbox/2011/07/claims/user/agegroup\"]",
            "\"claims\":[\"urn:nod:a\",\"urn:nod:b\"]",
            StringComparison.Ordinal);

        var run = await InvokeAsync(new RoutingHttpHandler(_ => RoutingHttpHandler.Json(party)), "relying-party", "get", "api.nodpublishers.com");

        Assert.Equal(0, run.ExitCode);
        var lines = run.Stdout.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains(lines, line => System.Text.RegularExpressions.Regex.IsMatch(line, "^Claims +urn:nod:a$"));
        Assert.Contains(lines, line => System.Text.RegularExpressions.Regex.IsMatch(line, "^ +urn:nod:b$"));
    }

    [Theory]
    [InlineData("2027-01-19T00:00:00+00:00", "^Encryption +PublicKeyEncryption +CN=api.nodpublishers.com · expires Jan 19, 2027$")]
    [InlineData(null, "^Encryption +-$")]
    public async Task RelyingPartyGet_ShowsTheEncryptionAndItsCertificate(string? notAfter, string row)
    {
        using var terminal = TerminalStream.Simulate(new TerminalCapabilities(true, false, false, true, 120));

        var run = await InvokeAsync(
            new RoutingHttpHandler(_ => RoutingHttpHandler.Json(RelyingParty(notAfter))), "relying-party", "get", "api.nodpublishers.com");

        Assert.Equal(0, run.ExitCode);
        Assert.Contains(
            run.Stdout.Split(Environment.NewLine),
            line => System.Text.RegularExpressions.Regex.IsMatch(line, row));
    }

    [Theory]
    [InlineData("missing", "could not be read")]
    [InlineData("empty", "isn't an X.509 certificate (.cer) in DER or PEM.")]
    [InlineData("pfx", "holds a private key, so nothing was sent. Pass only the public certificate (.cer)")]
    [InlineData("pem-with-key", "holds a private key, so nothing was sent. Pass only the public certificate (.cer)")]
    [InlineData("text", "isn't an X.509 certificate (.cer) in DER or PEM.")]
    public async Task RelyingPartyCreate_RefusesAFileThatIsntOnlyAPublicCertificate_BeforeSendingAnything(
        string kind, string expected)
    {
        string path = Path.Combine(_directory, "rp.pfx");
        using (RSA key = Certificate.Value.GetRSAPrivateKey()!)
        {
            if (kind != "missing")
            {
                await File.WriteAllBytesAsync(path, kind switch
                {
                    "empty" => Array.Empty<byte>(),
                    "pfx" => Certificate.Value.Export(X509ContentType.Pkcs12),
                    "pem-with-key" => System.Text.Encoding.ASCII.GetBytes(CertificatePem + key.ExportPkcs8PrivateKeyPem()),
                    _ => "not a certificate"u8.ToArray(),
                });
            }
        }

        var handler = new RoutingHttpHandler(_ => RoutingHttpHandler.Json(RelyingParty()));

        var run = await InvokeAsync(
            handler, "relying-party", "create", "api.nodpublishers.com", "--certificate-file", path, "--confirm");

        Assert.Equal(1, run.ExitCode);
        Assert.Empty(handler.Requests);
        Assert.Empty(run.Stdout);
        Assert.Contains(expected, run.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "relying-party",
        new[] { "relying-party", "create", "api.nodpublishers.com", "--certificate-file", "{pem}", "--seller-id", "1234567" })]
    [InlineData("business-partner", new[] { "business-partner", "create", "--name", "Nod Arena services" })]
    [InlineData(
        "business-partner-typed",
        new[] { "business-partner", "create", "--name", "Nod Arena services", "--type", "Legacy", "--seller-id", "1234567" })]
    public async Task Create_WithoutATerminal_SaysWhatItWouldCreateAndIsRefusedUnlessConfirmed(
        string name, string[] arguments)
    {
        var handler = new RoutingHttpHandler(request => RoutingHttpHandler.Json(
            request.Path == Routes + "businesspartners" ? BusinessPartners(BusinessPartner) : BusinessPartner));
        using var terminal = TerminalStream.Simulate(new TerminalCapabilities(true, false, false, true, 100));

        var run = await InvokeAsync(handler, Prepare(arguments));

        Assert.Equal(1, run.ExitCode);
        Assert.DoesNotContain(handler.Requests, request => request.Route != "businesspartners");
        Assert.Empty(run.Stdout);
        string[] expected = name switch
        {
            "relying-party" =>
            [
                "✓ Relying party  rp://api.nodpublishers.com/  Account draft · seller 1234567",
                "✓ Owner       Nod Arena services          11111111-2222-3333-4444-555555555555",
                $"✓ Encrypt to  CN=api.nodpublishers.com    thumbprint {Certificate.Value.Thumbprint} ·",
                "                                          expires 2027-01-19",
                "! Create      Can't be undone             Its name is unique across XBOX services: nobody can",
                "                                          rename, delete, or reuse it, and its business partner",
                "                                          can't be changed",
                string.Empty,
                "✗ Confirm     Create \"rp://api.nodpublishers.com/\"?  Not confirmed",
            ],
            "business-partner" =>
            [
                "✓ Business partner  Nod Arena services          Account draft",
                "✓ Type        Least privileged            Of the types the account's business partners have",
                "! Create      Can't be undone             It can't be deleted, and its type can't be changed",
                string.Empty,
                "✗ Confirm     Create \"Nod Arena services\"?  Not confirmed",
            ],
            _ =>
            [
                "✓ Business partner  Nod Arena services          Account draft · seller 1234567",
                "✓ Type        Legacy",
                "! Create      Can't be undone             It can't be deleted, and its type can't be changed",
                string.Empty,
                "✗ Confirm     Create \"Nod Arena services\"?  Not confirmed",
            ],
        };
        Assert.Equal(
            string.Concat(expected.Select(line => line + Environment.NewLine))
                + "              Run again with --confirm (--yes, -y) to proceed without an interactive prompt."
                + Environment.NewLine,
            run.Stderr);
    }

    [Theory]
    [InlineData("22222222-3333-4444-5555-666666666666")]
    [InlineData(Partner)]
    public async Task RelyingPartyCreate_BusinessPartnerId_SendsItWithoutReadingTheBusinessPartners_AndNamesIt(string id)
    {
        var handler = new RoutingHttpHandler(request => request.Route == "businesspartners"
            ? RoutingHttpHandler.Json("{\"code\":\"xbox_permission_denied\"}", System.Net.HttpStatusCode.Forbidden)
            : RoutingHttpHandler.Json(RelyingParty()));

        var run = await InvokeAsync(
            handler,
            interactive: true,
            "y\n",
            Prepare(["relying-party", "create", "api.nodpublishers.com", "--certificate-file", "{pem}", "--business-partner", id]));

        Assert.Equal(0, run.ExitCode);
        Assert.Contains($"✓ Owner | Business partner {id}", StepRowText.Flat(run.Stderr), StringComparison.Ordinal);
        JsonElement body = JsonDocument.Parse(Assert.Single(handler.Requests).Text).RootElement;
        Assert.Equal(id, body.GetProperty("businessPartnerId").GetString());
    }

    [Theory]
    [InlineData("business-partner", "get", "Nod Rally services")]
    [InlineData("business-partner", "save", "Nod Rally services", "--name", "Nod Rally backend")]
    [InlineData("relying-party", "create", "api.nodpublishers.com", "--certificate-file", "{pem}", "--business-partner", "Nod Rally services", "-y")]
    public async Task ANameNoBusinessPartnerHas_ChangesNothing_AndSaysHowToListThem(params string[] arguments)
    {
        var handler = WithPartners(_ => RoutingHttpHandler.Json(RelyingParty()));

        var run = await InvokeAsync(handler, [.. Prepare(arguments), "--seller-id", "1234567"]);

        Assert.Equal(1, run.ExitCode);
        Assert.Empty(Writes(handler));
        Assert.Empty(run.Stdout);
        Assert.Contains("no business partner named \"Nod Rally services\"", run.Stderr, StringComparison.Ordinal);
        Assert.Contains("xbox xbl business-partner list --seller-id 1234567", run.Stderr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANameSeveralBusinessPartnersHave_ChangesNothing_AndListsThem()
    {
        const string Other =
            """{"businessPartnerId":"33333333-4444-5555-6666-777777777777","name":"NOD ARENA SERVICES","type":"Partner","isDefault":false}""";
        var handler = new RoutingHttpHandler(_ => RoutingHttpHandler.Json(BusinessPartners(DefaultPartner, BusinessPartner, Other)));

        var run = await InvokeAsync(handler, "business-partner", "save", "Nod Arena services", "--name", "Nod Arena backend");

        Assert.Equal(1, run.ExitCode);
        Assert.Equal(Routes + "businesspartners", Assert.Single(handler.Requests).Path);
        string stderr = StepRowText.Flat(run.Stderr);
        Assert.Contains("2 business partners are named \"Nod Arena services\". Pass the ID of the one you want.", stderr, StringComparison.Ordinal);
        Assert.Matches($"Business partner \\| {Partner} \\| Partner\n", stderr);
        Assert.Matches("Business partner \\| 33333333-4444-5555-6666-777777777777 \\| NOD ARENA SERVICES .*Partner", stderr);
    }

    [Fact]
    public async Task BusinessPartnerSave_ByName_SaysWhichBusinessPartnerItRenames()
    {
        var handler = WithPartners(_ => RoutingHttpHandler.Json(BusinessPartner));

        var run = await InvokeAsync(handler, "business-partner", "save", "nod arena services", "--name", "Nod Arena backend");

        Assert.Equal(0, run.ExitCode);
        Assert.Contains($"✓ Business partner | Nod Arena services | {Partner}", StepRowText.Flat(run.Stderr), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, "-y")]
    [InlineData(true, "-y")]
    [InlineData(true, "--no-input")]
    [InlineData(false)]
    public async Task RelyingPartyCreate_WithMoreThanOneBusinessPartner_FailsAndListsThem_UnlessChosenAtATerminal(
        bool interactive, params string[] extra)
    {
        var handler = new RoutingHttpHandler(_ => RoutingHttpHandler.Json(BusinessPartners(DefaultPartner, BusinessPartner)));

        var run = await InvokeAsync(
            handler,
            interactive,
            input: null,
            [.. Prepare(["relying-party", "create", "api.nodpublishers.com", "--certificate-file", "{pem}"]), .. extra,
                "--seller-id", "1234567"]);

        Assert.Equal(1, run.ExitCode);
        Assert.Equal(Routes + "businesspartners", Assert.Single(handler.Requests).Path);
        Assert.Empty(run.Stdout);
        Assert.Matches("✗ +Choose +Not chosen +Seller 1234567 has 2 business partners", run.Stderr);
        Assert.Matches("(?m)^ +Nod Arena services +11111111-2222-3333-4444-555555555555  Partner\r?$", run.Stderr);
        Assert.Matches(
            "(?m)^ +\\(no name\\) +22222222-3333-4444-5555-666666666666  Partner  Default\r?$", run.Stderr);
        Assert.Contains(
            "Choose the one that owns the relying party with --business-partner. It can't be changed later.",
            run.Stderr,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("2\ny\n", "\"businessPartnerId\":\"11111111-2222-3333-4444-555555555555\"",
        "✓ Owner | Nod Arena services | 11111111-2222-3333-4444-555555555555")]
    [InlineData("1\ny\n", null, "✓ Owner | Business partner 22222222-3333-4444-5555-666666666666")]
    public async Task RelyingPartyCreate_AtATerminal_AsksWhichBusinessPartner_AndConfirmsWithItsName(
        string input, string? sent, string summary)
    {
        var handler = new RoutingHttpHandler(request => RoutingHttpHandler.Json(
            request.Route == "businesspartners" ? BusinessPartners(DefaultPartner, BusinessPartner) : RelyingParty()));

        var run = await InvokeAsync(
            handler,
            interactive: true,
            input,
            Prepare(["relying-party", "create", "api.nodpublishers.com", "--certificate-file", "{pem}"]));

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("Which business partner owns it?  [1-2] ", run.Stderr, StringComparison.Ordinal);
        Assert.Matches("(?m)^ +2\\. Nod Arena services +11111111-2222-3333-4444-555555555555  Partner\r?$", run.Stderr);
        Assert.Contains(summary, StepRowText.Flat(run.Stderr), StringComparison.Ordinal);
        Assert.Equal(2, handler.Requests.Count);
        string body = handler.Requests[1].Text;
        Assert.Equal(Routes + "relyingparties/create", handler.Requests[1].Path);
        if (sent is null)
        {
            Assert.DoesNotContain("businessPartnerId", body, StringComparison.Ordinal);
        }
        else
        {
            Assert.Contains(sent, body, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("3")]
    [InlineData("Nod Arena services")]
    public async Task RelyingPartyCreate_AtATerminal_AnAnswerThatIsntABusinessPartner_AsksAgain(string input)
    {
        var handler = new RoutingHttpHandler(request => RoutingHttpHandler.Json(
            request.Route == "businesspartners" ? BusinessPartners(DefaultPartner, BusinessPartner) : RelyingParty()));

        var run = await InvokeAsync(
            handler,
            interactive: true,
            input + "\n2\ny\n",
            Prepare(["relying-party", "create", "api.nodpublishers.com", "--certificate-file", "{pem}"]));

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("Enter a number from 1 to 2, or press Enter to cancel.", run.Stderr, StringComparison.Ordinal);
        Assert.Contains("\"businessPartnerId\":\"" + Partner + "\"", Assert.Single(Writes(handler)).Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RelyingPartyCreate_AtATerminal_AnEmptyAnswer_Cancels()
    {
        var handler = new RoutingHttpHandler(_ => RoutingHttpHandler.Json(BusinessPartners(DefaultPartner, BusinessPartner)));

        var run = await InvokeAsync(
            handler,
            interactive: true,
            "\ny\n",
            Prepare(["relying-party", "create", "api.nodpublishers.com", "--certificate-file", "{pem}"]));

        Assert.Equal(1, run.ExitCode);
        Assert.Single(handler.Requests);
        Assert.Matches("✗ +Choose +Canceled +No relying party was created", run.Stderr);
    }

    [Fact]
    public async Task RelyingPartyCreate_AtATerminal_CtrlCAtTheBusinessPartnerPromptExitsQuietlyWith130AndCreatesNothing()
    {
        using var cancellation = new CancellationTokenSource();
        var handler = new RoutingHttpHandler(_ => RoutingHttpHandler.Json(BusinessPartners(DefaultPartner, BusinessPartner)));
        int reads = 0;
        var dependencies = new XboxPartnerJobDependencies(
            (_, _) => Task.CompletedTask,
            () => DateTimeOffset.UtcNow,
            TerminalPrompt.Default with
            {
                IsTerminal = () => true,
                ReadLine = () =>
                {
                    reads++;
                    cancellation.Cancel();
                    return "2";
                },
            });

        var run = await XboxLiveWebServiceCommandTests.InvokeXblAsync(
            handler,
            [RelyingPartyCommandFactory.Create(dependencies)],
            Prepare(["relying-party", "create", "api.nodpublishers.com", "--certificate-file", "{pem}"]),
            cancellationToken: cancellation.Token);

        Assert.Equal(130, run.ExitCode);
        Assert.Equal(1, reads);
        Assert.Empty(run.Stdout);
        Assert.EndsWith(
            "Which business partner owns it?  [1-2] " + Environment.NewLine, run.Stderr, StringComparison.Ordinal);
        Assert.Equal(Routes + "businesspartners", Assert.Single(handler.Requests).Path);
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(true, Partner)]
    public async Task RelyingPartyCreate_WithNoneOrOneBusinessPartner_SendsItsIdUnlessItsTheDefault(
        bool hasOne, string? sent)
    {
        string partners = !hasOne ? BusinessPartners() : BusinessPartners(sent is null ? DefaultPartner : BusinessPartner);
        var handler = new RoutingHttpHandler(request => RoutingHttpHandler.Json(
            request.Route == "businesspartners" ? partners : RelyingParty()));

        var run = await InvokeAsync(
            handler, Prepare(["relying-party", "create", "api.nodpublishers.com", "--certificate-file", "{pem}", "-y"]));

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(2, handler.Requests.Count);
        JsonElement body = JsonDocument.Parse(handler.Requests[1].Text).RootElement;
        Assert.Equal(sent, body.TryGetProperty("businessPartnerId", out JsonElement value) ? value.GetString() : null);
    }

    [Theory]
    [InlineData(404, "relying_party_not_found", "relying-party", "get", "rp://api.nodpublishers.com/")]
    [InlineData(403, "identity_override_not_authorized", "business-partner", "list", "--seller-id", "7654321")]
    public async Task AReadTheServiceRefuses_ExitsWithOneAndItsError(int status, string code, params string[] arguments)
    {
        var handler = new RoutingHttpHandler(_ => RoutingHttpHandler.Json(
            $$"""{"status":{{status}},"title":"Refused.","detail":"The service's detail.","code":"{{code}}"}""",
            (HttpStatusCode)status));

        var run = await InvokeAsync(handler, [.. arguments, "--output", "json-compact"]);

        Assert.Equal(1, run.ExitCode);
        Assert.Empty(run.Stdout);
        using JsonDocument error = JsonDocument.Parse(run.Stderr);
        Assert.Equal(status, error.RootElement.GetProperty("status").GetInt32());
        Assert.Equal(code, error.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task ARefusal_IsTheServicesJsonError_ForJsonOutput()
    {
        var handler = new RoutingHttpHandler(_ => RoutingHttpHandler.Json(
            """{"status":400,"title":"Refused.","detail":"The name is too long.","code":"invalid_request","errors":{"name":["Too long."]},"traceId":"private"}""",
            HttpStatusCode.BadRequest));

        var run = await InvokeAsync(handler, ["relying-party", "get", "rp://api.nodpublishers.com/", "--output", "json"]);

        Assert.Equal(1, run.ExitCode);
        Assert.Empty(run.Stdout);
        Assert.Equal(
            """
            {
              "status": 400,
              "title": "Refused.",
              "detail": "The name is too long.",
              "code": "invalid_request",
              "correlationId": "response-correlation",
              "errors": {
                "name": [
                  "Too long."
                ]
              }
            }

            """.ReplaceLineEndings(),
            run.Stderr);
    }

    [Theory]
    [InlineData(409, "relying_party_exists", "To change its settings, run 'xbox xbl relying-party save'.",
        "relying-party", "create", "api.nodpublishers.com", "--certificate-file", "{pem}", "--business-partner", Partner, "-y")]
    [InlineData(503, "relying_party_settings_not_saved",
        "To save them, run 'xbox xbl relying-party create' again with the same name and business partner.",
        "relying-party", "create", "api.nodpublishers.com", "--certificate-file", "{pem}", "--business-partner", Partner, "-y")]
    [InlineData(409, "no_business_partners",
        "Run 'xbox xbl relying-party create' to create the account's first relying party.",
        "business-partner", "create", "--name", "Nod Arena services", "-y")]
    public async Task Create_KnownRefusals_SayWhatToDoNext(int status, string code, string next, params string[] arguments)
    {
        var handler = WithPartners(_ => RoutingHttpHandler.Json(
            $$"""{"status":{{status}},"title":"Refused.","detail":"The service's detail.","code":"{{code}}"}""",
            (HttpStatusCode)status));

        var run = await InvokeAsync(handler, Prepare(arguments));

        Assert.Equal(1, run.ExitCode);
        Assert.Single(Writes(handler));
        Assert.Empty(run.Stdout);
        Assert.Equal(code, TestAccountCommandTests.Row(run.Stderr, "Code"));
        Assert.StartsWith(
            $"The service's detail. {next}", TestAccountCommandTests.Row(run.Stderr, "Detail"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        HttpStatusCode.BadGateway, """{"status":502}""",
        "! Request | Outcome unknown | It is unknown whether relying party rp://api.nodpublishers.com/ was created\nCheck with: xbox xbl relying-party "
            + "get rp://api.nodpublishers.com/ --seller-id 1234567. Running the same create again is safe",
        "relying-party", "create", "api.nodpublishers.com", "--certificate-file", "{pem}", "--business-partner", Partner, "-y")]
    [InlineData(
        HttpStatusCode.OK, "not json",
        "! Request | Outcome unknown | It is unknown whether relying party api.nodpublishers.com was changed\nCheck with: xbox xbl relying-party get "
            + "api.nodpublishers.com --seller-id 1234567. Running the same save again is safe.",
        "relying-party", "save", "api.nodpublishers.com", "--lifetime-hours", "4")]
    [InlineData(
        HttpStatusCode.GatewayTimeout, """{"status":504}""",
        "! Request | Outcome unknown | It is unknown whether business partner 'Nod Arena services' was created\nCheck with: xbox xbl business-partner "
            + "list --seller-id 1234567. Don't run the create again until you've checked: another create adds a second "
            + "business partner.",
        "business-partner", "create", "--name", "Nod Arena services", "-y")]
    public async Task AFailureAfterSending_ExitsWithOutcomeUnknownAndHowToCheck(
        HttpStatusCode status, string response, string expected, params string[] arguments)
    {
        var handler = WithPartners(_ => RoutingHttpHandler.Json(response, status));

        var run = await InvokeAsync(handler, [.. Prepare(arguments), "--seller-id", "1234567"]);

        Assert.Equal(XboxPartnerCommandSupport.OutcomeUnknownExitCode, run.ExitCode);
        Assert.Single(Writes(handler));
        Assert.Empty(run.Stdout);
        Assert.Contains(expected, StepRowText.Flat(run.Stderr), StringComparison.Ordinal);
        Assert.Contains("response-correlation", run.Stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Pass --certificate-file, --lifetime-hours, --jku-enabled, --add-claim, or --remove-claim: there's nothing to change.",
        "relying-party", "save", "api.nodpublishers.com")]
    [InlineData("Each --claim requires a claim short name or claim type URI.",
        "relying-party", "create", "api.nodpublishers.com", "--certificate-file", "{pem}", "-y", "--claim", "urn:a", "--claim")]
    [InlineData("Invalid --claim 'gamertag': pass a claim short name, such as gtg, or a claim type URI. Short names: dlt, ddm,",
        "relying-party", "create", "api.nodpublishers.com", "--certificate-file", "{pem}", "-y", "--claim", "gamertag")]
    [InlineData("Invalid --add-claim '/claims/gtg'",
        "relying-party", "save", "api.nodpublishers.com", "--add-claim", "/claims/gtg")]
    [InlineData("Every relying party carries the Age group (agg) claim, so it can't be removed.",
        "relying-party", "save", "api.nodpublishers.com", "--remove-claim", "http://schemas.microsoft.com/xbox/2011/07/claims/user/agegroup")]
    [InlineData("--add-claim and --remove-claim both name 'GTG'. Pass each claim to only one of them.",
        "relying-party", "save", "api.nodpublishers.com", "--add-claim", "gtg", "--remove-claim", "GTG")]
    [InlineData("--business-partner can't be empty.",
        "relying-party", "create", "api.nodpublishers.com", "--certificate-file", "{pem}", "--business-partner", " ", "-y")]
    [InlineData("The business partner can't be empty.", "business-partner", "get", " ")]
    [InlineData("Invalid --name: it can't be empty.", "business-partner", "create", "--name", " ", "-y")]
    public async Task InvalidInvocations_AreRefusedWithoutARequest(string expected, params string[] arguments)
    {
        var handler = new RoutingHttpHandler(_ => RoutingHttpHandler.Json(BusinessPartner));

        var run = await InvokeAsync(handler, Prepare(arguments));

        Assert.Equal(1, run.ExitCode);
        Assert.Empty(handler.Requests);
        Assert.Contains(expected, run.Stderr, StringComparison.Ordinal);
    }

    // The same JSON, property order included, whichever characters its strings escape.
    private static string Normalize(string json) =>
        JsonNode.Parse(json)!.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });

    /// <summary>Writes the certificate files the arguments name: {pem} in PEM, and {cer} in DER.</summary>
    private string[] Prepare(string[] arguments)
    {
        string pem = Path.Combine(_directory, "rp.pem");
        string cer = Path.Combine(_directory, "rp.cer");
        File.WriteAllText(pem, CertificatePem);
        File.WriteAllBytes(cer, Certificate.Value.RawData);
        return [.. arguments.Select(argument => argument.Replace("{pem}", pem).Replace("{cer}", cer))];
    }

    private static Task<XboxLiveWebServiceCommandTests.Run> InvokeAsync(HttpMessageHandler handler, params string[] arguments) =>
        InvokeAsync(handler, interactive: false, input: null, arguments);

    private static async Task<XboxLiveWebServiceCommandTests.Run> InvokeAsync(
        HttpMessageHandler handler, bool interactive, string? input, string[] arguments)
    {
        var reader = new StringReader(input ?? string.Empty);
        var dependencies = new XboxPartnerJobDependencies(
            (_, _) => Task.CompletedTask,
            () => DateTimeOffset.UtcNow,
            TerminalPrompt.Default with { IsTerminal = () => interactive, ReadLine = reader.ReadLine });
        return await XboxLiveWebServiceCommandTests.InvokeXblAsync(
            handler,
            [RelyingPartyCommandFactory.Create(dependencies), BusinessPartnerCommandFactory.Create(dependencies)],
            arguments);
    }
}
