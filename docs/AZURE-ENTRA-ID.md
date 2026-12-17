# Signing in to Azure with Microsoft Entra ID

PHIZero.Azure signs in with Microsoft Entra ID by default. You pass a `TokenCredential` from
[Azure.Identity](https://learn.microsoft.com/dotnet/api/overview/azure/identity-readme); PHIZero
stores no key and passes none. A Speech resource key still works, for setups that have not moved.

| Service | Entra ID (default) | Key (option) |
|---|---|---|
| Azure AI Speech | `AzureAuth.Speech(endpoint, credential)` | `AzureAuth.SpeechWithKey(key, region)` |
| Azure Health Data Services de-identification | `new AzureDeidFinder(endpoint, credential)` or `AzureAuth.Deid(endpoint, credential)` | none: the service takes Entra ID only |

```csharp
using Azure.Identity;
using PHIZero.Azure;

// A developer PC: az login. In Azure: a managed identity.
TokenCredential cred = Environment.GetEnvironmentVariable("AZURE_CLIENT_ID") is { Length: > 0 } id
    ? new ManagedIdentityCredential(ManagedIdentityId.FromUserAssignedClientId(id))
    : new DefaultAzureCredential();

var speech = AzureAuth.Speech(new Uri("https://my-speech.cognitiveservices.azure.com/"), cred);
var deid = new AzureDeidFinder(new Uri("https://xxxx.api.eus001.deid.azure.com"), cred);
var detector = new Detector(policy.Detection, extra: [deid]);   // de-id stays OFF unless you add it
```

## What Azure needs first

| Service | On the resource | Role for the identity | Token scope |
|---|---|---|---|
| Speech | a **custom subdomain** (`https://NAME.cognitiveservices.azure.com/`) | Cognitive Services Speech User (or Speech Contributor) | `https://cognitiveservices.azure.com/.default` |
| De-identification | nothing | DeID Real-time Data User (or DeID Data Owner) | `https://deid.azure.com/.default` |

- The regional Speech endpoint (`https://REGION.api.cognitive.microsoft.com/`) does not take Entra ID
  tokens. `AzureAuth.Speech` refuses it with a clear message instead of failing on the first call.
- Turning on a custom subdomain **cannot be undone** on that resource
  ([Microsoft Learn](https://learn.microsoft.com/azure/ai-services/speech-service/how-to-configure-azure-ad-auth)).
  Try it on a test resource first.
- To stop key sign-in altogether once Entra ID works, set `disableLocalAuth` on the Speech resource.

## Checked

- Unit tests (`tests/PHIZero.Tests/AzureAuthTests.cs`, no network): the de-id client sends
  `Authorization: Bearer <token>` from the credential and asks for the de-id scope; the Speech config
  takes a credential with no key; the regional endpoint and plain `http` are refused; the key option
  still works.
- Live, 17 Dec 2026: one de-id Tag call on a fake sentence with `DefaultAzureCredential` (az login),
  free tier: it found the fake name (`LiveDeidWithDefaultAzureCredential`, run with
  `PHIZERO_AZURE_ENTRA_DEID_ENDPOINT` set).
- Not checked live: Speech with Entra ID. The test Speech resource has no custom subdomain, and adding
  one cannot be undone, so it was left for the owner to decide.
