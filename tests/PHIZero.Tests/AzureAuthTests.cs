using System.Net;
using System.Text;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Health.Deidentification;
using Azure.Identity;
using PHIZero.Azure;

namespace PHIZero.Tests;

/// <summary>Microsoft Entra ID sign-in for the Azure parts (no network unless the live check is turned on).</summary>
public class AzureAuthTests
{
    sealed class FakeCredential : TokenCredential
    {
        public readonly List<string[]> Scopes = [];
        public override AccessToken GetToken(TokenRequestContext ctx, CancellationToken ct)
        {
            lock (Scopes) Scopes.Add(ctx.Scopes);
            return new AccessToken("fake-entra-token", DateTimeOffset.UtcNow.AddHours(1));
        }
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext ctx, CancellationToken ct) => new(GetToken(ctx, ct));
    }

    sealed class Capture : HttpMessageHandler
    {
        public HttpRequestMessage? Last;
        protected override HttpResponseMessage Send(HttpRequestMessage req, CancellationToken ct)
        {
            Last = req;
            return new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent("""{"taggerResult":{"entities":[]}}""", Encoding.UTF8, "application/json") };
        }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct) => Task.FromResult(Send(req, ct));
    }

    [Fact]
    public void DeidSendsAnEntraBearerToken()
    {
        var cred = new FakeCredential();
        var http = new Capture();
        var finder = new AzureDeidFinder(new Uri("https://fake.api.eus001.deid.azure.com"), cred,
            new DeidentificationClientOptions { Transport = new HttpClientTransport(new HttpClient(http)), Retry = { MaxRetries = 0 } });
        Assert.Empty(finder.Find("A fake line with no PHI.", null).ToList());
        Assert.Equal("Bearer", http.Last!.Headers.Authorization!.Scheme);
        Assert.Equal("fake-entra-token", http.Last.Headers.Authorization.Parameter);
        Assert.Equal("fake.api.eus001.deid.azure.com", http.Last.RequestUri!.Host);
        Assert.Contains(cred.Scopes, s => s.Contains(AzureAuth.DeidScope));
    }

    [Fact]
    public void DeidRefusesPlainHttp() =>
        Assert.Throws<ArgumentException>(() => AzureAuth.Deid(new Uri("http://fake.api.eus001.deid.azure.com"), new FakeCredential()));

    [Fact]
    public void SpeechTakesACredentialOnTheCustomSubdomain()
    {
        var c = AzureAuth.Speech(new Uri("https://fake-speech.cognitiveservices.azure.com/"), new FakeCredential());
        Assert.NotNull(c);
        Assert.True(string.IsNullOrEmpty(c.SubscriptionKey));  // no key anywhere
    }

    [Fact]
    public void SpeechRefusesTheRegionalEndpointForEntra()
    {
        var e = Assert.Throws<ArgumentException>(() =>
            AzureAuth.Speech(new Uri("https://eastus.api.cognitive.microsoft.com/"), new FakeCredential()));
        Assert.Contains("custom subdomain", e.Message);
    }

    [Fact]
    public void SpeechKeyIsStillAnOption()
    {
        var c = AzureAuth.SpeechWithKey("not-a-real-key", "eastus");
        Assert.Equal("eastus", c.Region);
        Assert.Throws<ArgumentException>(() => AzureAuth.SpeechWithKey("", "eastus"));
    }

    /// <summary>Live check (one small call, free tier): with PHIZERO_AZURE_ENTRA_DEID_ENDPOINT set, sign in
    /// with DefaultAzureCredential (e.g. az login) and tag one fake sentence. Unset: nothing is sent.</summary>
    [Fact]
    public void LiveDeidWithDefaultAzureCredential()
    {
        if (Environment.GetEnvironmentVariable("PHIZERO_AZURE_ENTRA_DEID_ENDPOINT") is not { Length: > 0 } ep) return;
        var finder = new AzureDeidFinder(new Uri(ep), new DefaultAzureCredential());
        var found = finder.Find("Patient Marisol Quentaro called from 555-301-6613.", null).ToList();
        Assert.Contains(found, f => f.Entity == "PERSON");
    }
}
