using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace PHIZero;

/// <summary>A fake patient from spec/fake-patients.yaml. Every name and number is invented.</summary>
public sealed class FakePatient
{
    public string First { get; set; } = "";
    public string Last { get; set; } = "";
    public string Name { get; set; } = "";
    public string DobSpoken { get; set; } = "";
    public string Mrn { get; set; } = "";
    public string Phone { get; set; } = "";
    public int StreetNo { get; set; }
    public string Street { get; set; } = "";
    public string Town { get; set; } = "";
    public string Address { get; set; } = "";
    public string MemberId { get; set; } = "";
    public List<SecretItem> Secrets { get; set; } = [];

    public sealed class SecretItem { public string Value { get; set; } = ""; public string Label { get; set; } = ""; }

    /// <summary>Values a leak scan must never find outside the boundary.</summary>
    public List<Secret> SecretList() => Secrets.Select(s => new Secret(s.Value, s.Label)).ToList();
}

public static class Evals
{
    sealed class Doc { public string About { get; set; } = ""; public List<FakePatient> Patients { get; set; } = []; }

    static readonly List<FakePatient> All = new DeserializerBuilder().WithNamingConvention(UnderscoredNamingConvention.Instance).Build()
        .Deserialize<Doc>(Rules.ReadResource("PHIZero.fake-patients.yaml")).Patients;

    /// <summary>The first n fake patients (the same ones as Python's phizero.evals.fake_patients(n)).</summary>
    public static IReadOnlyList<FakePatient> FakePatients(int n) => All.Take(n).ToList();
}
