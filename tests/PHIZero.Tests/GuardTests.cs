using System.Text.Json;
using System.Text.RegularExpressions;

namespace PHIZero.Tests;

/// <summary>The same checks as the Python tests for the LLM, TTS and tool hops, transit and vendors.</summary>
public class GuardTests
{
    [Fact]
    public void NoPhiReachesTheLlmInAnyScript()
    {
        // The golden scripts in spec/cases/patients.yaml cover each answer; here the whole call, joined.
        var guard = TestPaths.Guard();
        foreach (var p in Evals.FakePatients(3))
        {
            var s = guard.Session(p.Name);
            var answers = new[] { $"Hi, this is {p.Name}.", $"It's {p.DobSpoken}." };
            s.NoteAgentTurn("Who am I speaking with?");
            var a = s.Mask(answers[0]);
            s.NoteAgentTurn("Can you confirm your date of birth?");
            var b = s.Mask(answers[1]);
            Assert.Empty(LeakScan.ScanText(a + "\n" + b, p.SecretList()));
        }
    }

    [Fact]
    public void TokensAreStableAndReversible()
    {
        var s = TestPaths.Guard().Session("c1");
        s.NoteAgentTurn("Who am I speaking with?");
        var a = s.Mask("Hi, this is Marisol Quentaro.");
        s.NoteAgentTurn("What is the best number to call you back on?");
        var b = s.Mask("Five five five, two one zero, four four nine one.");
        var c = s.Mask("Marisol again, the number is 555 210 4491.");
        Assert.Contains("[NAME_1]", a);
        Assert.Contains("[PHONE_1]", b);
        Assert.Contains("[NAME_1]", c);
        Assert.Contains("[PHONE_1]", c);
        var back = s.Unmask("Thanks [NAME_1], I will call [PHONE_1].");
        Assert.Contains("Marisol Quentaro", back);
    }

    [Fact]
    public void QuestionForSeveralItemsDoesNotLabelTheWholeAnswer()
    {
        // Found by the clinic chat example: a model asked for three items at once and every answer
        // was masked whole as a date of birth, so the model never saw a name or a phone token.
        const string ask = "Could you please provide your full name, date of birth, and record number?";
        Assert.Null(PHIZero.Detection.Detector.ExpectedLabel(ask));
        Assert.Equal("DOB", PHIZero.Detection.Detector.ExpectedLabel("Can you confirm your date of birth?"));
        var s = TestPaths.Guard().Session("multi-ask");
        s.NoteAgentTurn(ask);
        Assert.Equal("My name is [NAME_1].", s.Mask("My name is Marisol Quentaro."));
        s.NoteAgentTurn(ask);
        var phone = s.Mask("Also text me a reminder at 555-301-6613.");
        Assert.StartsWith("Also text me a reminder at [PHONE_", phone);
    }

    [Fact]
    public void VaultIsEncryptedAtRest()
    {
        var v = new Vault();
        v.TokenFor("PHONE", "555 210 4491");
        var key = Crypto.DecodeKey(Crypto.GenerateKey());
        var p = Path.Combine(Directory.CreateTempSubdirectory("phz-v").FullName, "vault.phz");
        v.Save(p, key);
        Assert.DoesNotContain("4491", System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(p)));
        Assert.Equal("555 210 4491", Vault.Load(p, key).Rehydrate("[PHONE_1]"));
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => Vault.Load(p, Crypto.DecodeKey(Crypto.GenerateKey())));
    }

    [Fact]
    public void ToolsGetOnlyAllowedLabels()
    {
        var s = TestPaths.Guard().Session("t1");
        s.NoteAgentTurn("Who am I speaking with?");
        s.Mask("Hi, this is Marisol Quentaro.");
        s.NoteAgentTurn("What is the best number to call you back on?");
        s.Mask("five five five, two one zero, four four nine one.");
        var args = s.ToolArgs("book_appointment", new Dictionary<string, object?> { ["name"] = "[NAME_1]", ["phone"] = "[PHONE_1]", ["n"] = 2 });
        Assert.Equal("Marisol Quentaro", args["name"]);
        Assert.Equal("[PHONE_1]", args["phone"]);  // PHONE is not on book_appointment's list
        Assert.Equal(2, args["n"]);
        var e = Assert.Throws<PHIBlockedException>(() => s.ToolArgs("send_sms", new Dictionary<string, object?> { ["to"] = "555 210 4491" }));
        Assert.Contains("PHONE", e.Labels);
        Assert.Equal("Booked [NAME_1] on Tuesday at 10am.", s.ToolResult("book_appointment", "Booked Marisol Quentaro on Tuesday at 10am."));
    }

    [Fact]
    public void AssertCleanBlocksRawPhi()
    {
        var guard = TestPaths.Guard();
        var s = guard.Session("b1");
        Assert.Throws<PHIBlockedException>(() => s.AssertClean("Call Marisol Quentaro on 555-210-4491.", "cloud-llm"));
        Assert.Equal(1, guard.Ledger.Count("llm", "blocked"));
        // whatever the final check found is now known, so a later log line is scrubbed too
        Assert.DoesNotContain("Quentaro", guard.Scrub("trace: Quentaro"));
        s.AssertClean("Thank you [NAME_1].", "cloud-llm");
    }

    [Fact]
    public void TtsBlockModeSpeaksNeutralWords()
    {
        var pol = TestPaths.TestPolicy();
        pol.TtsOnPhi = "block";
        var s = new PHIGuard(pol, TestPaths.Detector).Session("n1");
        s.Mask("Hi, this is Marisol Quentaro.", "Who am I speaking with?");
        var r = s.ForTts("Thank you [NAME_1].", "cloud-tts");
        Assert.Equal(("blocked", "Thank you you."), (r.Action, r.Text));
    }

    [Fact]
    public void TransitRefusesPlainHops()
    {
        var pol = TestPaths.TestPolicy();
        pol.Engines.Add(new Engine { Name = "plain", Kind = "llm", Endpoint = "http://x.example.com" });
        pol.Engines.Add(new Engine { Name = "rtp", Kind = "stt", PhiAllowed = true, Endpoint = "rtp://media.example.com:5004" });
        pol.Engines.Add(new Engine { Name = "srtp", Kind = "stt", PhiAllowed = true, Endpoint = "srtp://media.example.com:5004" });
        var hops = Transit.CheckAll(pol.Engines, pol.Transit).ToDictionary(h => h.Engine);
        Assert.True(hops["cloud-llm"].Ok);
        Assert.False(hops["plain"].Ok);
        Assert.False(hops["rtp"].Ok);
        Assert.True(hops["srtp"].Ok);
        Assert.StartsWith("SRTP", hops["srtp"].Lock);
        pol.Transit.RequireMtls = true;
        Assert.False(Transit.CheckEngine(pol.Engine("cloud-llm"), pol.Transit).Ok);
    }

    [Fact]
    public async Task TransitProbeReadsTheRealTlsVersion()
    {
        // a local TLS 1.2+ server with a throwaway self-signed cert; the probe trusts it as the CA
        using var rsa = System.Security.Cryptography.RSA.Create(2048);
        var req = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=localhost", rsa,
            System.Security.Cryptography.HashAlgorithmName.SHA256, System.Security.Cryptography.RSASignaturePadding.Pkcs1);
        var san = new System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder();
        san.AddDnsName("localhost");
        req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(new System.Security.Cryptography.X509Certificates.X509BasicConstraintsExtension(true, false, 0, true));
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        using var pfx = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadPkcs12(cert.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pfx), null);
        var dir = Directory.CreateTempSubdirectory("phz-tls").FullName;
        var ca = Path.Combine(dir, "ca.pem");
        File.WriteAllText(ca, cert.ExportCertificatePem());
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            using var c = await listener.AcceptTcpClientAsync();
            using var ssl = new System.Net.Security.SslStream(c.GetStream());
            await ssl.AuthenticateAsServerAsync(pfx, false, System.Security.Authentication.SslProtocols.Tls12 | System.Security.Authentication.SslProtocols.Tls13, false);
            await Task.Delay(200);
        });
        var hop = Transit.CheckEngine(new Engine { Name = "llm", Kind = "llm", Endpoint = $"https://localhost:{port}/v1", CaFile = ca },
                                      new TransitSettings(), probe: true);
        await server;
        listener.Stop();
        Assert.True(hop.Ok, hop.Problem);
        Assert.Matches("^TLS TLSv1\\.[23]$", hop.Lock);
    }

    [Fact]
    public void VendorTrapsAreFound()
    {
        var pol = TestPaths.TestPolicy();
        Assert.Empty(Vendors.CheckAll(pol.Engines));
        pol.Engines.Add(new Engine { Name = "az", Kind = "stt", PhiAllowed = true, Endpoint = "wss://eastus.stt.speech.microsoft.com", Vendor = "azure_speech",
                                     Settings = new() { ["baa_or_dpa"] = "true", ["enable_audio_logging"] = "true", ["batch_output_storage"] = "customer" } });
        pol.Engines.Add(new Engine { Name = "el", Kind = "tts", Endpoint = "wss://api.elevenlabs.io", Vendor = "elevenlabs" });
        var f = Vendors.CheckAll(pol.Engines);
        Assert.Contains(f, x => x.Engine == "az" && x.Setting == "enable_audio_logging" && x.Severity == "fail" && x.Value == "True");
        Assert.Contains(f, x => x.Engine == "el" && x.Setting == "enable_logging" && x.Value == "True");
        Assert.Throws<PHIBlockedException>(() => SpeechEngines.Require(pol, "az", "stt"));
        Assert.Throws<PHIBlockedException>(() => SpeechEngines.Require(pol, "not-there", "tts"));
        Assert.Throws<PHIBlockedException>(() => SpeechEngines.Require(pol, "cloud-tts", "stt"));
        Assert.Equal("local-piper", SpeechEngines.Require(pol, "local-piper", "tts").Name);
        // a PHI-allowed service on the network needs a BAA/DPA, unless you run it yourself
        var own = new Engine { Name = "own", Kind = "tts", PhiAllowed = true, Endpoint = "https://localtts:8443/tts" };
        Assert.Contains(Vendors.CheckEngine(own), x => x.Setting == "baa_or_dpa");
        own.Settings["self_hosted"] = "true";
        Assert.Empty(Vendors.CheckEngine(own));
    }

    [Fact]
    public void PolicyRefusesUnknownKeysAndChecksConsistency()
    {
        Assert.ThrowsAny<Exception>(() => Policy.Parse("version: 1\nengnes: []\n"));
        Assert.ThrowsAny<Exception>(() => Policy.Parse("engines:\n  - {name: a, kind: tts, phi_alowed: true}\n"));
        var p = Policy.Parse("engines:\n  - {name: w, kind: stt}\ntts_on_phi: route_local\n");
        var problems = p.CheckConsistency();
        Assert.Contains(problems, x => x.Contains("local_tts is not set"));
        Assert.Contains(problems, x => x.Contains("hears raw audio"));
        Assert.Empty(Policy.Load(Path.Combine(TestPaths.Root, "demo-dotnet", "policy.yaml")).CheckConsistency());
    }

    [Fact]
    public void LedgerJsonlMatchesPythonFields()
    {
        var led = new Ledger();
        led.Add("llm", "masked", labels: ["NAME", "NAME", "DOB"], session: "c");
        var p = Path.GetTempFileName();
        led.WriteJsonl(p);
        var line = JsonDocument.Parse(File.ReadAllLines(p)[0]).RootElement;
        Assert.Equal(["hop", "action", "engine", "labels", "reason", "session", "t"], line.EnumerateObject().Select(x => x.Name).ToArray());
        Assert.Equal(2, line.GetProperty("labels").GetProperty("NAME").GetInt32());
        Assert.Equal(new Dictionary<string, int> { ["llm/masked"] = 1 }, Ledger.ReadJsonl(p).Totals());
    }

    [Fact]
    public void NerFinderFindsNamesAndPlaces()
    {
        var finds = TestPaths.Detector.Find("Thanks, Marisol Quentaro moved to Dayton.");
        Assert.Contains(finds, f => f.Label == "NAME");
        Assert.Matches(new Regex("Marisol"), string.Join(" ", finds.Select(f => "Thanks, Marisol Quentaro moved to Dayton."[f.Start..f.End])));
    }
}
