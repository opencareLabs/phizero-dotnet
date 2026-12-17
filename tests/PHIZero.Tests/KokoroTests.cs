using System.Text.RegularExpressions;
using PHIZero.Kokoro;

namespace PHIZero.Tests;

/// <summary>local-kokoro: the default local TTS for sentences with PHI; local-piper still works when chosen.</summary>
public class KokoroTests
{
    // The model folder (docs/local-tts.md). Unset: the real-audio test returns early, as CI has no model.
    static readonly string? KokoroDir = Environment.GetEnvironmentVariable("PHIZERO_KOKORO_DIR");

    static string PolicyYaml(string local, string? localTts) => string.Join("\n",
        "engines:",
        "  - {name: local-whisper, kind: stt, phi_allowed: true}",
        "  - {name: cloud-llm, kind: llm, endpoint: \"https://llm.example.com/v1\", vendor: openai, settings: {zero_data_retention: true}}",
        "  - {name: cloud-tts, kind: tts, endpoint: \"wss://tts.example.com/v1\", vendor: elevenlabs, settings: {enable_logging: false}}",
        $"  - {{name: {local}, kind: tts, phi_allowed: true}}",
        "tts_on_phi: route_local",
        localTts is null ? "" : "local_tts: " + localTts);

    [Fact]
    public void DefaultLocalEngineIsKokoro()
    {
        Assert.Equal("local-kokoro", Policy.DefaultLocalTts);
        var ex = Policy.Load(Path.Combine(TestPaths.Root, "examples", "policy.yaml"));
        Assert.Equal("local-kokoro", ex.LocalTts);
        Assert.True(ex.Engine("local-kokoro").PhiAllowed);
        Assert.Empty(ex.CheckConsistency());
        var unset = Policy.Parse(PolicyYaml("local-kokoro", null));  // local_tts left out
        Assert.Equal("local-kokoro", unset.LocalTts);
        Assert.Empty(unset.CheckConsistency());
    }

    [Fact]
    public void UnsetLocalTtsWithoutKokoroStillFailsLoudly()
    {
        var p = Policy.Parse(PolicyYaml("local-other", null));
        Assert.Null(p.LocalTts);
        Assert.Contains(p.CheckConsistency(), x => x.Contains("local_tts is not set") && x.Contains("local-kokoro"));
    }

    [Fact]
    public void PiperStillWorksWhenChosen()
    {
        var pol = Policy.Parse(PolicyYaml("local-piper", "local-piper"));
        Assert.Empty(pol.CheckConsistency());
        var s = new PHIGuard(pol, TestPaths.Detector).Session("piper");
        s.Mask("This is Marisol Quentaro.", "Who am I speaking with?");
        var r = s.ForTts("Thanks [NAME_1], see you Tuesday.", "cloud-tts");
        Assert.Equal(("local-piper", "routed"), (r.Engine, r.Action));
        Assert.Contains("Marisol Quentaro", r.Text);
        Assert.Empty(TestPaths.TestPolicy().CheckConsistency());  // the shared spec policy names local-piper
    }

    static readonly Regex Token = new(@"\[[A-Z_]+_\d+\]");

    [Fact]
    public void ZeroOf18DetailsReachACloudHopWithKokoro()
    {
        // 3 fake patients x 6 details. Cloud hops: the LLM input and the cloud TTS. Worst case: the model
        // repeats every token it got, and once says a real first name it should not know.
        var guard = new PHIGuard(Policy.Parse(PolicyYaml("local-kokoro", null)), TestPaths.Detector);
        var patients = Evals.FakePatients(3);
        var secrets = patients.SelectMany(p => p.SecretList()).ToList();
        Assert.Equal(18, secrets.Count);
        var (cloud, local) = (new List<string>(), new List<string>());
        foreach (var p in patients)
        {
            var s = guard.Session("k-" + p.First);
            var turns = new (string Agent, string Caller)[]
            {
                ("Who am I speaking with?", $"Hi, this is {p.Name}."),
                ("And your medical record number, please?", $"It's {string.Join(" ", p.Mrn.ToCharArray())}."),
                ("What is the best number to call you back on?", $"{p.Phone[..3]} {p.Phone[3..6]} {p.Phone[6..]}."),
                ("What is your home address?", $"{p.Address}."),
                ("And your insurance member ID?", $"It's {p.MemberId}."),
            };
            var masked = turns.Select(t => s.Mask(t.Caller, t.Agent)).ToList();
            cloud.AddRange(masked);  // what the cloud LLM receives
            var reply = Token.Matches(string.Join(" ", masked)).Select(m => m.Value).Distinct()
                .Select(t => $"I have {t} on file.").Append($"Thanks {p.First}, you are all set.").Append("See you Tuesday.");
            foreach (var sentence in reply)
            {
                var r = s.ForTts(sentence, "cloud-tts");
                Assert.Contains(r.Engine, new[] { "local-kokoro", "cloud-tts" });
                (r.Engine == "local-kokoro" ? local : cloud).Add(r.Text);
            }
        }
        Assert.Empty(LeakScan.ScanText(string.Join("\n", cloud), secrets));  // 0 of 18
        Assert.Equal(18, LeakScan.ScanText(string.Join("\n", local), secrets).Count);  // the caller hears all 18, locally
        Assert.Contains("See you Tuesday.", cloud);
    }

    [Theory]
    [InlineData("Call 555 301 6613 now.", "Call 5 5 5 3 0 1 6 6 1 3 now.")]
    [InlineData("Call (555) 301-6613.", "Call 5 5 5 3 0 1 6 6 1 3.")]
    [InlineData("MRN 01815908, member ZX860913909.", "MRN 0 1 8 1 5 9 0 8, member ZX8 6 0 9 1 3 9 0 9.")]
    [InlineData("Born 1960, at 10:30, room 12.", "Born 1960, at 10:30, room 12.")]
    [InlineData("", "")]
    public void SpellDigits(string text, string want) => Assert.Equal(want, KokoroVoice.SpellDigits(text));

    [Fact]
    public void SplitSentencesAndLongPhonemes()
    {
        Assert.Empty(KokoroVoice.SplitSentences(""));
        Assert.Empty(KokoroVoice.SplitSentences("   "));
        Assert.Equal(["Hi there.", "You are booked!", "Bye"], KokoroVoice.SplitSentences("Hi there. You are booked! Bye"));
        Assert.Equal(["Your member ID is ZX860913909,", "and your address is 21 Larkspur Lane, Dayton."],
            KokoroVoice.SplitSentences("Your member ID is ZX860913909, and your address is 21 Larkspur Lane, Dayton."));
        Assert.Equal(["Yes, ok, fine."], KokoroVoice.SplitSentences("Yes, ok, fine."));
        var longPs = string.Join(" ", Enumerable.Repeat("wˈʌn", 300));
        var parts = KokoroVoice.SplitPhonemes(longPs);
        Assert.True(parts.Count > 1);
        Assert.All(parts, x => Assert.True(x.Length <= 508));
        Assert.Equal(longPs, string.Join(" ", parts));
        Assert.All(KokoroVoice.SplitPhonemes(new string('a', 2000)), x => Assert.True(x.Length <= 508));
    }

    [Fact]
    public void KokoroSpeaksNamesNumbersAndEdgeCases()
    {
        if (string.IsNullOrEmpty(KokoroDir)) return;  // no model here; set PHIZERO_KOKORO_DIR to run it
        using var v = KokoroVoice.Load(KokoroDir);
        var ps = v.Phonemize("Thanks Marisol Quentaro, your MRN is 01815908.");
        Assert.DoesNotContain("?", ps);  // unknown names get phonemes from the espeak-free fallback
        Assert.Contains("mˈæɹɪsˌɑl", ps);
        Assert.Empty(v.Synthesize(""));
        Assert.Empty(v.Synthesize("   "));
        var shortAudio = v.Synthesize("Thanks Marisol.");
        Assert.True(shortAudio.Length > 0.3 * KokoroVoice.SampleRate);
        var longAudio = v.Synthesize(string.Join(" ", Enumerable.Repeat("Please bring your insurance card and a list of your medicines.", 12)));
        Assert.True(longAudio.Length > 20 * KokoroVoice.SampleRate);  // past one 510-token window, still whole
        var wav = v.SynthesizeWav("Call 555 301 6613.");
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal(24000, BitConverter.ToInt32(wav, 24));
        Assert.True(wav.Length > 44);
    }
}
