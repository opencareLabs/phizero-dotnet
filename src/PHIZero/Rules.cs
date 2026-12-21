using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using YamlDotNet.Serialization;

namespace PHIZero;

/// <summary>A pattern finder from spec/rules.yaml. <c>NotIfBefore</c> / <c>NotIfAfter</c> (v0.7) drop a find
/// when the text before it ends with, or the text after it starts with, that regex.</summary>
public sealed record RecognizerRule(string Entity, string Label, IReadOnlyList<string> Context,
                                    IReadOnlyList<(string Name, Regex Regex, double Score, int Group)> Patterns,
                                    string? Validate = null, Regex? NotIfBefore = null, Regex? NotIfAfter = null);

/// <summary>The shared rules file (spec/rules.yaml), the same file the Python package reads.</summary>
public static class Rules
{
    const RegexOptions I = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    const RegexOptions S = RegexOptions.CultureInvariant;

    static readonly Dictionary<object, object> Doc = (Dictionary<object, object>)new DeserializerBuilder().Build()
        .Deserialize<object>(ReadResource("PHIZero.rules.yaml"))!;

    public static IReadOnlyList<(Regex Regex, string Label)> Ask { get; } =
        List(Doc["ask"]).Select(a => (Rx(Map(a)["regex"]), Str(Map(a)["label"]))).ToList();

    public static IReadOnlyList<RecognizerRule> Recognizers { get; } = List(Doc["recognizers"]).Select(r =>
    {
        var m = Map(r);
        return new RecognizerRule(Str(m["entity"]), Str(m["label"]), List(m["context"]).Select(Str).ToList(),
            List(m["patterns"]).Select(p => (Str(Map(p)["name"]), Rx(Map(p)["regex"]), Num(Map(p)["score"]),
                Map(p).TryGetValue("group", out var g) ? (int)Num(g) : 0)).ToList(),
            m.TryGetValue("validate", out var v) ? Str(v) : null,
            m.TryGetValue("not_if_before", out var nb) ? Rx(nb) : null,
            m.TryGetValue("not_if_after", out var na) ? Rx(na) : null);
    }).ToList();

    public static IReadOnlyDictionary<string, int> Priority { get; } =
        Map(Doc["priority"]).ToDictionary(kv => Str(kv.Key), kv => (int)Num(kv.Value));

    public static Regex SpecificDate { get; } = Rx(Doc["specific_date"]);
    public static Regex Filler { get; } = Rx(Doc["filler"]);
    public static Regex SpokenDigits { get; } = Rx(Doc["spoken_digits"]);
    public static Regex CodeFile { get; } = Rx(Doc["code_file"]);
    public static Regex TraceLine { get; } = Rx(Doc["trace_line"]);
    public static Regex Slug { get; } = Rx(Doc["slug"]);
    public static Regex NotNameBefore { get; } = Rx(Doc["not_name_before"]);

    /// <summary>The word at <paramref name="start"/> follows "a refill of my ..." and the like: a medicine, not a name.</summary>
    public static bool MedicineSlot(string text, int start) => NotNameBefore.IsMatch(text[..start]);

    static Dictionary<object, object> F => Map(Doc["fuzzy"]);
    public static double FuzzyHigh { get; } = Num(F["high"]);
    public static double FuzzyLow { get; } = Num(F["low"]);
    public static int FuzzyMinLen { get; } = (int)Num(F["min_len"]);
    public static IReadOnlySet<string> StreetWords { get; } = List(F["street_words"]).Select(Str).ToHashSet();
    public static IReadOnlySet<string> StopWords { get; } = List(F["stop_words"]).Select(Str).ToHashSet();
    public static IReadOnlyList<string> DrugSuffixes { get; } = List(F["drug_suffixes"]).Select(Str).ToList();

    static Dictionary<object, object> Sp => Map(Doc["spelled"]);
    /// <summary>NATO alphabet word -> its letter (spec/rules.yaml `spelled`).</summary>
    public static IReadOnlyDictionary<string, string> Nato { get; } =
        Map(Sp["nato"]).ToDictionary(kv => Str(kv.Key).ToLowerInvariant(), kv => Str(kv.Value));
    public static string SpelledGap { get; } = Str(Sp["gap"]);
    public static int SpelledJoinWithin { get; } = (int)Num(Sp["join_within"]);
    public static int SpelledJoinMax { get; } = (int)Num(Sp["join_max"]);
    public static int SpelledMinWord { get; } = (int)Num(Sp["min_word"]);

    public static IReadOnlyDictionary<string, string> Neutral { get; } =
        Map(Doc["neutral"]).ToDictionary(kv => Str(kv.Key), kv => Str(kv.Value));

    // v0.8 keys. Read only when the fetched spec has them (PHIZeroSpecRef may name an older commit).
    /// <summary>True when the fetched shared spec has the v0.8 rules.</summary>
    public static bool HasV08 { get; } = Doc.ContainsKey("keypad");

    /// <summary>What the voice says for token-shaped text the vault did not issue (A3).</summary>
    public static string UnknownToken { get; } = Doc.TryGetValue("unknown_token", out var u) ? Str(u) : "that detail";

    /// <summary>Keypad entries sent as text (N5): the first group that matched is the value.</summary>
    public static Regex? Keypad { get; } = Doc.TryGetValue("keypad", out var k) ? Rx(k) : null;

    /// <summary>A log or trace field with such a name is replaced whole by [SECRET] (N5).</summary>
    public static Regex? SecretFields { get; } = Doc.TryGetValue("secret_fields", out var f) ? Rx(f) : null;

    /// <summary>"name=value" / "name: value" with a secret name: the value goes (N5).</summary>
    public static Regex? SecretFieldText { get; } = Doc.TryGetValue("secret_field_text", out var t) ? Rx(t) : null;

    /// <summary>Label names a token may carry: `priority` and `neutral` keys, plus PHI (A3).</summary>
    public static IReadOnlyList<string> TokenLabels { get; } = Priority.Keys.Concat(Neutral.Keys).Append("PHI").Distinct()
        .OrderBy(s => -s.Length).ThenBy(s => s, StringComparer.Ordinal).ToList();

    /// <summary>18k lower-case everyday English words (src/phizero/data/common_en.txt in opencareLabs/phizero, fetched into spec/common_en.txt).</summary>
    public static IReadOnlySet<string> Common { get; } =
        ReadResource("PHIZero.common_en.txt").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).ToHashSet();

    internal static string ReadResource(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name)
                      ?? throw new FileNotFoundException($"embedded resource {name} missing");
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    static Regex Rx(object entry)
    {
        if (entry is Dictionary<object, object> m)
            return new Regex(Str(m["regex"]), m.TryGetValue("case", out var c) && Str(c) == "sensitive" ? S : I);
        return new Regex(Str(entry), I);
    }

    static Dictionary<object, object> Map(object o) => (Dictionary<object, object>)o;
    static List<object> List(object o) => o as List<object> ?? [];
    static string Str(object o) => Convert.ToString(o, CultureInfo.InvariantCulture)!;
    static double Num(object o) => double.Parse(Str(o), CultureInfo.InvariantCulture);
}
