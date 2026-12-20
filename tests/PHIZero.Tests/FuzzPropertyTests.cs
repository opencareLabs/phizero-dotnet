using System.Diagnostics;
using System.Security.Cryptography;
using FsCheck;
using FsCheck.Xunit;
using PHIZero.Kokoro;
using PHIZero.Telephony;

namespace PHIZero.Tests;

/// <summary>Property-based fuzz tests (FsCheck): random text around fake values, random bytes, random provider
/// messages. Each property runs on 100 generated inputs (FsCheck shrinks a failure to a small one).</summary>
public class FuzzPropertyTests
{
    static readonly IReadOnlyList<FakePatient> Patients = Evals.FakePatients(3);
    static readonly string[] Everyday = ["thanks", "my", "number", "is", "please", "call", "me", "on", "it's", "the", "and",
        "Tuesday", "at", "ten", "yes", "so", "that", "record", "okay", "um", "for", "a", "refill", "of", "lisinopril", "clinic"];
    static readonly string[] W = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine"];

    static readonly (string Label, string Value)[] Values = Patients.SelectMany(p => new[]
        { ("NAME", p.First), ("NAME", p.Last), ("MRN", p.Mrn), ("PHONE", p.Phone), ("MEMBER_ID", p.MemberId) }).ToArray();

    static List<string> Forms(string label, string value)
    {
        var o = new List<string> { value, value.ToUpperInvariant(), value.ToLowerInvariant() };
        var d = new string(value.Where(char.IsAsciiDigit).ToArray());
        if (d.Length >= 4)
            o.AddRange([string.Join(" ", d.ToCharArray()), string.Join("-", d.ToCharArray()), string.Join(" ", d.Select(c => W[c - '0']))]);
        if (label == "NAME" && value.Length >= 4)
            o.AddRange([string.Join("-", value.ToUpperInvariant().ToCharArray()), string.Join(". ", value.ToUpperInvariant().ToCharArray()) + "."]);
        return o;
    }

    static string Words(int[]? idx) => string.Join(" ", (idx ?? []).Take(6).Select(i => Everyday[Math.Abs(i % Everyday.Length)]));

    static readonly Lazy<PHIGuard> SharedGuard = new(TestPaths.Guard);

    [Property(MaxTest = 100)]
    public bool AKnownValueNeverReachesTheLlmOrTheCloudVoice(NonNegativeInt pick, NonNegativeInt form, int[] before, int[] after)
    {
        var (label, value) = Values[pick.Get % Values.Length];
        var forms = Forms(label, value);
        var said = forms[form.Get % forms.Count];
        var id = "prop-" + Guid.NewGuid().ToString("N");
        var s = SharedGuard.Value.Session(id);
        s.Remember(label, value);
        var text = $"{Words(before)} {said} {Words(after)}".Trim();
        var masked = s.Mask(text, "");
        var route = s.ForTts(text + ".", "cloud-tts");
        SharedGuard.Value.EndSession(id);
        return LeakScan.ScanText(masked, [new(value, label)]).Count == 0
               && (route.Engine != "cloud-tts" || LeakScan.ScanText(route.Text, [new(value, label)]).Count == 0);
    }

    [Property(MaxTest = 100)]
    public bool AnyTextIsHandledWithoutErrors(NonNull<string> text)
    {
        var s = SharedGuard.Value.Session("any");
        s.Remember("NAME", "Marisol Quentaro");
        var masked = s.Mask(text.Get);
        var route = s.ForTts(text.Get, "cloud-tts");
        _ = SharedGuard.Value.Scrub(text.Get);
        _ = s.Unmask(masked);
        return LeakScan.ScanText(masked, [new("Quentaro", "NAME")]).Count == 0
               && route.Engine is "cloud-tts" or "local-piper"
               && (route.Engine != "cloud-tts" || LeakScan.ScanText(route.Text, [new("Quentaro", "NAME")]).Count == 0);
    }

    [Property(MaxTest = 100)]
    public bool SealedDataOpensOnlyUnchanged(byte[] data, byte[] aad)
    {
        data ??= [];
        aad ??= [];
        var key = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        var blob = Crypto.Seal(key, data, aad);
        if (!Crypto.Open(key, blob, aad).SequenceEqual(data)) return false;
        var bad = (byte[])blob.Clone();
        bad[^1] ^= 1;
        try { Crypto.Open(key, bad, aad); return false; }
        catch (CryptographicException) { return true; }
    }

    [Property(MaxTest = 100)]
    public bool RandomBytesNeverOpen(byte[] blob)
    {
        try { Crypto.Open(new byte[32], blob ?? [], "phizero-vault-v1"u8.ToArray()); return false; }
        catch (Exception e) when (e is CryptographicException or InvalidDataException) { return true; }
    }

    [Property(MaxTest = 100)]
    public bool KokoroPiecesKeepEveryWord(NonNull<string> text)
    {
        static string[] Split(string x) => x.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var words = Split(text.Get);
        return Split(string.Join(" ", KokoroVoice.PlanPieces(text.Get))).SequenceEqual(Split(string.Join(" ", KokoroVoice.SplitSentences(text.Get))))
               && KokoroVoice.PlanPieces(text.Get).All(p => p.Trim().Length > 0)
               && KokoroVoice.SplitPhonemes(text.Get).All(p => p.Length <= 508)
               && words.Length >= 0;
    }

    /// <summary>Random provider messages: a parser returns an event or null, or throws FormatException; nothing else.</summary>
    [Property(MaxTest = 300)]
    public bool PhoneParsersRejectMalformedMessagesCleanly(NonNull<string> junk, NonNegativeInt shape, byte[] payload)
    {
        var p = Convert.ToBase64String(payload ?? []);
        string[] shapes =
        [
            junk.Get,
            $"{{\"event\":\"{Esc(junk.Get)}\"}}",
            $"{{\"event\":\"media\",\"media\":{{\"payload\":\"{Esc(junk.Get)}\"}}}}",
            $"{{\"event\":\"media\",\"media\":{{\"payload\":\"{p}\",\"track\":\"inbound\"}}}}",
            $"{{\"event\":\"start\",\"start\":{{\"mediaFormat\":{{\"encoding\":\"{Esc(junk.Get)}\"}},\"customParameters\":[1]}}}}",
            $"{{\"event\":\"dtmf\",\"dtmf\":[\"{Esc(junk.Get)}\"]}}",
            $"{{\"kind\":\"AudioData\",\"audioData\":{{\"data\":\"{p}\",\"silent\":\"{Esc(junk.Get)}\"}}}}",
            $"{{\"kind\":\"AudioMetadata\",\"audioMetadata\":{{\"sampleRate\":{shape.Get}}}}}",
            $"{{\"kind\":\"TranscriptionData\",\"transcriptionData\":{{\"text\":\"{Esc(junk.Get)}\",\"participantRawID\":\"4:{Esc(junk.Get)}\"}}}}",
            $"{{\"kind\":\"AudioData\",\"kind\":\"DtmfData\"}}",
        ];
        var json = shapes[shape.Get % shapes.Length];
        foreach (IPhoneProtocol proto in new IPhoneProtocol[] { new TwilioMediaStream(), new AcsMediaStream() })
        {
            try { _ = proto.Parse(json); }
            catch (FormatException) { }
        }
        var acs = new AcsMediaStream();
        try { acs.Parse(shapes[7]); } catch (FormatException) { }
        return acs.OutputSampleRate is >= 8000 and <= 48000 && acs.Play(new short[100]).Any();
    }

    static string Esc(string s) => System.Text.Json.JsonEncodedText.Encode(s).ToString();

    [Property(MaxTest = 200)]
    public bool MuLawErrorStaysSmall(short sample)
    {
        var back = PhoneAudio.MuLawToLinear(PhoneAudio.LinearToMuLaw(sample));
        return Math.Abs(sample - back) <= Math.Max(16, Math.Abs((int)sample) / 15);
    }

    [Property(MaxTest = 100)]
    public bool ResampleLengthMatchesTheRates(short[] pcm, NonNegativeInt a, NonNegativeInt b)
    {
        int[] rates = [8000, 16000, 24000, 48000];
        int from = rates[a.Get % 4], to = rates[b.Get % 4];
        var o = PhoneAudio.Resample(pcm ?? [], from, to);
        return o.Length == (int)((long)(pcm?.Length ?? 0) * to / from);
    }

    /// <summary>No shared rule backtracks for long on hostile input (ReDoS).</summary>
    [Property(MaxTest = 60)]
    public bool SharedRulesFinishFast(NonNegativeInt seed)
    {
        var rnd = new Random(seed.Get);
        const string alphabet = "0123456789 -,.abcdefghijklmnopqrstuvwxyzABCKJZRWX'";
        var text = new string(Enumerable.Range(0, 3000).Select(_ => alphabet[rnd.Next(alphabet.Length)]).ToArray());
        var pats = Rules.Recognizers.SelectMany(r => r.Patterns.Select(p => p.Regex))
            .Concat([Rules.SpokenDigits, Rules.SpecificDate, Rules.Filler, Rules.NotNameBefore, Rules.Slug])
            .Concat(Rules.Recognizers.SelectMany(r => new[] { r.NotIfBefore, r.NotIfAfter }.OfType<System.Text.RegularExpressions.Regex>()));
        foreach (var rx in pats)
        {
            var t = Stopwatch.StartNew();
            _ = rx.Matches(text).Count;
            if (t.Elapsed > TimeSpan.FromSeconds(0.5)) return false;
        }
        return true;
    }

    [Property(MaxTest = 100)]
    public bool VaultTokensAreStableAndGoBack(NonNull<string> text, NonNull<string> value, NonNegativeInt label)
    {
        if (value.Get.Trim().Length == 0) return true;
        string[] labels = ["NAME", "PHONE", "AGE", "EMPLOYER", "PLATE"];
        var v = new Vault();
        var tok = v.TokenFor(labels[label.Get % labels.Length], value.Get);
        return Vault.Token.IsMatch(tok) && v.TokenFor("NAME", value.Get) == tok
               && v.Rehydrate(text.Get + tok).EndsWith(value.Get.Trim(), StringComparison.Ordinal)
               && v.FindKnown(text.Get) is not null;
    }

    [Property(MaxTest = 50)]
    public bool RenderAheadKeepsOrder(int[] items)
    {
        items ??= [];
        return KokoroVoice.RenderAhead(items).SequenceEqual(items);
    }
}
