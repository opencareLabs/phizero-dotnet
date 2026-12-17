using Azure.Health.Deidentification;
using PHIZero.Detection;

namespace PHIZero.Azure;

/// <summary>
/// Optional extra finder: Azure Health Data Services de-identification (Tag operation). OFF by
/// default: nothing is sent to Azure unless you add this finder yourself.
/// <code>
/// var client = new DeidentificationClient(new Uri(endpoint), new DefaultAzureCredential());
/// var detector = new Detector(policy.Detection, extra: [new AzureDeidFinder(client)]);
/// </code>
/// The text it reads is raw PHI, so list the service as an engine with phi_allowed: true and
/// baa_or_dpa: true (after you sign a BAA/DPA covering it). Every mask, scrub and final check
/// calls the service once, so it adds a network round trip to each.
/// </summary>
public sealed class AzureDeidFinder : IEntityFinder
{
    readonly Func<string, IReadOnlyList<PhiEntity>> _tag;

    public AzureDeidFinder(DeidentificationClient client)
        : this(text => client.DeidentifyText(new DeidentificationContent(text) { OperationType = DeidentificationOperationType.Tag })
            .Value.TaggerResult?.Entities ?? []) { }

    /// <summary>Sign in with Microsoft Entra ID: <c>new AzureDeidFinder(endpoint, new DefaultAzureCredential())</c>
    /// (or a ManagedIdentityCredential in Azure). See <see cref="AzureAuth.Deid"/>.</summary>
    public AzureDeidFinder(Uri endpoint, global::Azure.Core.TokenCredential credential, DeidentificationClientOptions? options = null)
        : this(AzureAuth.Deid(endpoint, credential, options)) { }

    /// <summary>For tests and custom transports: a function that returns the service's PHI entities.</summary>
    public AzureDeidFinder(Func<string, IReadOnlyList<PhiEntity>> tag) => _tag = tag;

    public double MinConfidence { get; init; } = 0.5;

    /// <summary>Azure PHI category -> the Presidio-style entity PHIZero maps to a label.</summary>
    public static string? EntityOf(PhiCategory c) => c.ToString() switch
    {
        "Patient" or "Doctor" or "Username" => "PERSON",
        "Phone" or "Fax" => "PHONE_NUMBER",
        "Email" => "EMAIL_ADDRESS",
        "Date" => "DATE_TIME",
        "Street" or "Zip" => "PHZ_ADDRESS",
        "City" or "State" or "CountryOrRegion" or "LocationOther" or "Hospital" => "LOCATION",
        "MedicalRecord" => "PHZ_MRN",
        "HealthPlan" => "PHZ_MEMBER_ID",
        "SocialSecurity" => "US_SSN",
        "IDNum" or "Account" or "License" or "Device" or "Vehicle" or "BioID" => "UK_NHS",  // -> ID_NUMBER
        "IPAddress" => "IP_ADDRESS",
        "Url" => "URL",
        _ => null,  // Age, Organization, Profession: not masked by PHIZero rules
    };

    public IEnumerable<RawFind> Find(string text, IReadOnlyList<string>? context)
    {
        foreach (var e in _tag(text))
        {
            var entity = EntityOf(e.Category);
            if (entity is null || (e.ConfidenceScore ?? 1.0) < MinConfidence) continue;
            int a = e.Offset.Utf16, b = a + e.Length.Utf16;
            if (a < 0 || b > text.Length || b <= a) continue;
            yield return new RawFind(a, b, entity, e.ConfidenceScore ?? 0.85);
        }
    }
}
