using Azure.Core;
using Azure.Health.Deidentification;
using Microsoft.CognitiveServices.Speech;

namespace PHIZero.Azure;

/// <summary>
/// Sign-in for the Azure parts. Microsoft Entra ID is the default: pass a TokenCredential
/// (<c>new DefaultAzureCredential()</c> on a developer PC with <c>az login</c>,
/// <c>new ManagedIdentityCredential(...)</c> in Azure). No key is stored or passed. A Speech key is
/// still accepted for setups that have not moved to Entra ID.
/// <code>
/// var cred = new DefaultAzureCredential();
/// var speech = AzureAuth.Speech(new Uri("https://my-speech.cognitiveservices.azure.com/"), cred);
/// var deid = new AzureDeidFinder(new Uri("https://xxxx.api.eus001.deid.azure.com"), cred);
/// </code>
/// What Azure needs first (docs/AZURE-ENTRA-ID.md): Speech: a custom subdomain on the Speech resource
/// (it cannot be undone) and the <i>Cognitive Services Speech User</i> role (or Speech Contributor)
/// for the identity; de-identification: the <i>DeID Real-time Data User</i> role (or DeID Data Owner).
/// </summary>
public static class AzureAuth
{
    /// <summary>The scope a Speech token is asked for.</summary>
    public const string SpeechScope = "https://cognitiveservices.azure.com/.default";

    /// <summary>The scope a de-identification token is asked for.</summary>
    public const string DeidScope = "https://deid.azure.com/.default";

    /// <summary>A SpeechConfig that signs in with Microsoft Entra ID. <paramref name="endpoint"/> is the
    /// resource's custom-subdomain endpoint (<c>https://NAME.cognitiveservices.azure.com/</c>); the
    /// regional endpoint (<c>https://REGION.api.cognitive.microsoft.com/</c>) does not take Entra ID
    /// tokens, so it is refused here rather than failing on the first call.</summary>
    public static SpeechConfig Speech(Uri endpoint, TokenCredential credential)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(credential);
        if (endpoint.Scheme != Uri.UriSchemeHttps) throw new ArgumentException("the Speech endpoint must be https", nameof(endpoint));
        if (endpoint.Host.EndsWith(".api.cognitive.microsoft.com", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Entra ID sign-in needs the Speech resource's custom subdomain endpoint " +
                                        "(https://NAME.cognitiveservices.azure.com/), not the regional one", nameof(endpoint));
        return SpeechConfig.FromEndpoint(endpoint, credential);
    }

    /// <summary>A SpeechConfig that signs in with a resource key (kept as an option; prefer
    /// <see cref="Speech(Uri, TokenCredential)"/>). Read the key from a secret store, never from code.</summary>
    public static SpeechConfig SpeechWithKey(string key, string region)
    {
        if (string.IsNullOrWhiteSpace(key)) throw new ArgumentException("key is empty", nameof(key));
        if (string.IsNullOrWhiteSpace(region)) throw new ArgumentException("region is empty", nameof(region));
        return SpeechConfig.FromSubscription(key, region);
    }

    /// <summary>A de-identification client that signs in with Microsoft Entra ID (the service has no keys).</summary>
    public static DeidentificationClient Deid(Uri endpoint, TokenCredential credential, DeidentificationClientOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(credential);
        if (endpoint.Scheme != Uri.UriSchemeHttps) throw new ArgumentException("the de-identification endpoint must be https", nameof(endpoint));
        return new DeidentificationClient(endpoint, credential, options ?? new DeidentificationClientOptions());
    }
}
