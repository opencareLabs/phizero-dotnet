using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using PHIZero;
using PHIZero.Kokoro;
using PHIZero.Telephony;
using SharpFuzz;

// Coverage-guided fuzzing of PHIZero's text, crypto and phone-message code with SharpFuzz + libFuzzer,
// the same targets as the Python package's Atheris run (fuzz/fuzz_phizero.py in opencareLabs/phizero), plus
// the Twilio and ACS message parsers. Each input picks one target by its first byte. A target fails (and
// libFuzzer saves the input) on an exception it does not expect, or when a check does not hold.
// No model is loaded (no NER, no Kokoro model). Fake values only. How to run: fuzz/README.md.
Fuzzer.LibFuzzer.Run(Targets.Run);

static class Targets
{
    static readonly byte[] Key = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
    static readonly byte[] Aad = "phizero-vault-v1"u8.ToArray();
    static readonly Secret[] Secrets =
        [new("Marisol", "NAME"), new("Quentaro", "NAME"), new("01815908", "MRN"), new("5553016613", "PHONE"), new("ZX860913909", "MEMBER_ID")];

    static readonly Regex[] Patterns = Rules.Recognizers.SelectMany(r => r.Patterns.Select(p => p.Regex))
        .Concat([Rules.SpokenDigits, Rules.SpecificDate, Rules.Filler, Rules.NotNameBefore, Rules.Slug])
        .Concat(Rules.Recognizers.SelectMany(r => new[] { r.NotIfBefore, r.NotIfAfter }.OfType<Regex>()))
        .ToArray();

    static readonly Vault Known = MakeVault();

    static Vault MakeVault()
    {
        var v = new Vault();
        foreach (var s in Secrets) v.TokenFor(s.Label, s.Value);
        v.TokenFor("EMPLOYER", "Quillon Freight");
        v.TokenFor("PLATE", "KJ51 ZRW");
        return v;
    }

    static readonly Action<string>[] TextTargets = [KnownValues, LeakScanText, SpelledForms, KokoroText, SharedRules, PhoneMessages];

    public static void Run(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty) return;
        int pick = data[0] % (TextTargets.Length + 1);
        var rest = data[1..];
        if (pick == TextTargets.Length)
        {
            Sealing(rest.ToArray());
            return;
        }
        var text = Encoding.UTF8.GetString(rest);
        if (text.Length > 4096) text = text[..4096];
        TextTargets[pick](text);
        _ = Vault.Token.Matches(text).Count;
    }

    static void Check(bool ok, string what)
    {
        if (!ok) throw new InvalidOperationException("check failed: " + what);
    }

    static void KnownValues(string text)
    {
        foreach (var (a, b, tok) in Known.FindKnown(text))
        {
            Check(0 <= a && a < b && b <= text.Length, $"span {a}..{b}");
            Check(Known.ValueOf(tok) is not null, "token has a value");
        }
        _ = Known.Rehydrate(text);
        _ = Vault.Canon(text);
        _ = Vault.SpokenToDigits(text);
    }

    static void LeakScanText(string text)
    {
        foreach (var (i, how) in LeakScan.ScanTextDetail(text, Secrets))
            Check(i >= 0 && i < Secrets.Length && how.Length > 0, "leak index");
    }

    static void SpelledForms(string text)
    {
        var runs = Spelled.LetterRuns(text);
        foreach (var r in runs) Check(0 <= r.Start && r.Start <= r.End && r.End <= text.Length, "letter run");
        foreach (var r in Spelled.DigitRuns(text)) Check(0 <= r.Start && r.Start <= r.End && r.End <= text.Length, "digit run");
        _ = Spelled.ReversedWords(text);
        _ = Spelled.Matches<string>(runs, _ => null);
    }

    static void KokoroText(string text)
    {
        static string[] Split(string x) => x.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        Check(Split(string.Join(" ", KokoroVoice.PlanPieces(text))).SequenceEqual(Split(string.Join(" ", KokoroVoice.SplitSentences(text)))),
              "pieces keep every word");
        _ = KokoroVoice.SpellDigits(text);
        Check(KokoroVoice.SplitPhonemes(text).All(p => p.Length <= 508), "phoneme chunk length");
    }

    static void SharedRules(string text)
    {
        foreach (var rx in Patterns)
        {
            var t = Stopwatch.StartNew();
            _ = rx.Matches(text).Count;
            Check(t.Elapsed < TimeSpan.FromSeconds(1), "slow rule (ReDoS?): " + rx.ToString()[..Math.Min(60, rx.ToString().Length)]);
        }
    }

    /// <summary>A provider message: the parser returns an event or null, or throws FormatException; nothing else.</summary>
    static void PhoneMessages(string text)
    {
        foreach (IPhoneProtocol proto in new IPhoneProtocol[] { new TwilioMediaStream(), new AcsMediaStream() })
        {
            try { _ = proto.Parse(text); }
            catch (FormatException) { }
        }
    }

    static void Sealing(byte[] data)
    {
        try { _ = Crypto.Open(Key, data, Aad); }
        catch (Exception e) when (e is CryptographicException or InvalidDataException) { }
        Check(Crypto.Open(Key, Crypto.Seal(Key, data, Aad), Aad).AsSpan().SequenceEqual(data), "seal then open");
    }
}
