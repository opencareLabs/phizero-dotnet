using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using MisakiSharp;

namespace PHIZero.Kokoro;

/// <summary>
/// Local Kokoro TTS (the <c>local-kokoro</c> engine): speaks the sentences that carry PHI on this machine.
/// Kokoro-82M v1.0 (hexgrad, Apache-2.0) as ONNX on CPU; text to phonemes with MisakiSharp (Apache-2.0),
/// whose fallback for unknown words (most patient names) does not use espeak-ng. Nothing leaves the process.
/// The model files are the same as the Python package's (docs/local-tts.md).
/// </summary>
public sealed class KokoroVoice : IDisposable
{
    public const int SampleRate = 24000;
    public const string ModelFile = "kokoro-v1.0.onnx";   // onnx-community/Kokoro-82M-v1.0-ONNX onnx/model.onnx
    public const string VocabFile = "tokenizer.json";     // same repo
    const int MaxTokens = 510;                             // Kokoro's context; one style row per length
    const int ClauseMin = 24;                              // characters; shorter clauses stay with the next one

    readonly InferenceSession _session;
    readonly Dictionary<char, long> _vocab;
    readonly float[] _style;                               // (rows, 256)
    readonly EnglishG2P _g2p;
    public float Speed { get; set; } = 1f;

    KokoroVoice(InferenceSession session, Dictionary<char, long> vocab, float[] style, EnglishG2P g2p)
        => (_session, _vocab, _style, _g2p) = (session, vocab, style, g2p);

    /// <summary>Loads kokoro-v1.0.onnx, tokenizer.json and {voice}.bin from <paramref name="modelDir"/>.
    /// Load once at start-up and keep the voice: loading takes seconds. With <paramref name="warm"/> (the default)
    /// it also speaks two short lines once, so the first caller does not wait for that.</summary>
    public static KokoroVoice Load(string modelDir, string voice = "af_heart", int threads = 0, bool warm = true)
    {
        var v = LoadCold(modelDir, voice, threads);
        if (warm) v.WarmUp();
        return v;
    }

    static KokoroVoice LoadCold(string modelDir, string voice, int threads)
    {
        var missing = new[] { ModelFile, VocabFile, voice + ".bin" }.Where(f => !File.Exists(Path.Combine(modelDir, f))).ToList();
        if (missing.Count > 0)
            throw new FileNotFoundException($"Kokoro files missing in {modelDir}: [{string.Join(", ", missing)}] (see docs/local-tts.md)");
        var opts = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        // threads sleep between runs instead of spinning: a voice agent shares the CPU with STT and often the
        // model, and spinning threads slowed Kokoro's first audio on a busy PC CPU (as in the Python package)
        opts.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        if (threads > 0) opts.IntraOpNumThreads = threads;
        var session = new InferenceSession(Path.Combine(modelDir, ModelFile), opts);
        using var tok = JsonDocument.Parse(File.ReadAllText(Path.Combine(modelDir, VocabFile)));
        var vocab = new Dictionary<char, long>();
        foreach (var p in tok.RootElement.GetProperty("model").GetProperty("vocab").EnumerateObject())
            if (p.Name.Length == 1) vocab[p.Name[0]] = p.Value.GetInt64();
        var bytes = File.ReadAllBytes(Path.Combine(modelDir, voice + ".bin"));
        var style = new float[bytes.Length / 4];
        Buffer.BlockCopy(bytes, 0, style, 0, style.Length * 4);
        return new KokoroVoice(session, vocab, style, new EnglishG2P(EnglishG2P.DefaultTagger, british: false));
    }

    static readonly Regex Phone = new(@"\(?\b\d{3}\)?[\s.\-]\d{3}[\s.\-]\d{4}\b", RegexOptions.Compiled);
    static readonly Regex LongDigits = new(@"\d{5,}", RegexOptions.Compiled);
    static readonly Regex Sentence = new(@"(?<=[.!?;:])\s+", RegexOptions.Compiled);
    static readonly Regex Clause = new(@"(?<=,)\s+", RegexOptions.Compiled);

    /// <summary>Phone numbers and digit runs of 5+ (MRNs, member IDs) are read digit by digit; years and times are not.</summary>
    public static string SpellDigits(string text)
    {
        text = Phone.Replace(text, m => string.Join(" ", m.Value.Where(char.IsAsciiDigit)));
        return LongDigits.Replace(text, m => string.Join(" ", m.Value.ToCharArray()));
    }

    /// <summary>Sentences, and long sentences at their commas, so the first audio is ready sooner.</summary>
    public static List<string> SplitSentences(string text)
    {
        var output = new List<string>();
        foreach (var s in Sentence.Split(text ?? "").Select(x => x.Trim()))
        {
            var buf = "";
            foreach (var clause in Clause.Split(s))
            {
                buf = (buf + " " + clause).Trim();
                if (buf.Length >= ClauseMin) { output.Add(buf); buf = ""; }
            }
            if (buf.Length == 0) continue;
            if (output.Count > 0 && output[^1].EndsWith(',')) output[^1] += " " + buf;
            else output.Add(buf);
        }
        return output;
    }

    /// <summary>Cuts a phoneme string into pieces Kokoro can take, at a space when possible.</summary>
    public static List<string> SplitPhonemes(string ps, int limit = MaxTokens - 2)
    {
        var output = new List<string>();
        while (ps.Length > limit)
        {
            var cut = ps.LastIndexOf(' ', limit - 1);
            cut = cut > 0 ? cut : limit;
            output.Add(ps[..cut].Trim());
            ps = ps[cut..].Trim();
        }
        if (ps.Length > 0) output.Add(ps);
        return output;
    }

    public string Phonemize(string text) => text.Trim().Length == 0 ? "" : _g2p.Phonemize(SpellDigits(text)).Item1 ?? "";

    float[] Speak(string ps)
    {
        var ids = ps.Where(_vocab.ContainsKey).Select(c => _vocab[c]).Take(MaxTokens - 2).ToList();
        if (ids.Count == 0) return [];
        var input = new long[ids.Count + 2];
        ids.CopyTo(input, 1);
        var rows = _style.Length / 256;
        var row = Math.Min(ids.Count, rows - 1);
        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(input, [1, input.Length])),
            NamedOnnxValue.CreateFromTensor("style", new DenseTensor<float>(_style.AsMemory(row * 256, 256), [1, 256])),
            NamedOnnxValue.CreateFromTensor("speed", new DenseTensor<float>(new[] { Speed }, [1])),
        };
        using var outs = _session.Run(inputs);
        return outs.First().AsTensor<float>().ToArray();
    }

    /// <summary>The first pieces of a reply, in characters (digits spelled out): each takes the fewest words that
    /// reach its size. Kokoro's time grows with the audio it makes (about 0.5 to 0.8 s per second of speech on a
    /// PC CPU), so a short first piece makes the first audio quick, and each next piece is rendered while the one
    /// before it plays. The same sizes as the Python package.</summary>
    public static readonly int[] FirstPieces = [8, 20, 40];

    static int TakeWords(string[] words, int from, int chars)
    {
        int n = from, size = 0;
        while (n < words.Length && size < chars) { size += SpellDigits(words[n]).Length + (n > from ? 1 : 0); n++; }
        return n - from;
    }

    /// <summary>The order a reply is rendered in: the first sentence cut into growing pieces (the first is a word
    /// or two), then whole sentences and clauses as <see cref="SplitSentences"/> gives them.</summary>
    public static List<string> PlanPieces(string text)
    {
        var pieces = SplitSentences(text ?? "");
        if (pieces.Count == 0) return pieces;
        var words = pieces[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var head = new List<string>();
        int at = 0;
        foreach (var size in FirstPieces)
        {
            var n = TakeWords(words, at, size);
            if (at + n >= words.Length) break;  // nothing would be left
            head.Add(string.Join(" ", words[at..(at + n)]));
            at += n;
        }
        head.Add(string.Join(" ", words[at..]));
        return [.. head, .. pieces.Skip(1)];
    }

    /// <summary>Runs the model and the phonemizer once, so the first real reply does not pay for it.
    /// <see cref="Load"/> calls it. Returns the time it took.</summary>
    public TimeSpan WarmUp()
    {
        var t = System.Diagnostics.Stopwatch.StartNew();
        foreach (var text in new[] { "Thanks.", "Thanks Quentaro, see you at ten." })  // "Quentaro": not in the lexicon
            foreach (var ps in SplitPhonemes(Phonemize(text))) Speak(ps);
        return t.Elapsed;
    }

    IEnumerable<float[]> Render(IEnumerable<string> pieces)
    {
        foreach (var piece in pieces)
            foreach (var ps in SplitPhonemes(Phonemize(piece)))
                if (Speak(ps) is { Length: > 0 } audio) yield return audio;
    }

    /// <summary>Audio piece by piece (float, 24 kHz mono). The first piece is a word or two, so it is ready soon;
    /// a background task renders the next pieces while the caller plays the ones it has. Stopping the loop early
    /// stops the task after the piece it is on.</summary>
    public IEnumerable<float[]> Stream(string text) => RenderAhead(Render(PlanPieces(text)));

    /// <summary>Runs <paramref name="source"/> on a background task, one item ahead or more, and hands the items
    /// over in order. An error in the source is thrown to the caller.</summary>
    internal static IEnumerable<T> RenderAhead<T>(IEnumerable<T> source)
    {
        using var queue = new System.Collections.Concurrent.BlockingCollection<T>();
        using var stop = new CancellationTokenSource();
        var task = Task.Run(() =>
        {
            try
            {
                foreach (var item in source)
                {
                    if (stop.IsCancellationRequested) break;
                    queue.Add(item);
                }
            }
            finally { queue.CompleteAdding(); }
        });
        try
        {
            foreach (var item in queue.GetConsumingEnumerable()) yield return item;
            task.GetAwaiter().GetResult();  // throws the source's error, if any
        }
        finally
        {
            stop.Cancel();
            try { task.Wait(); } catch (AggregateException) { }  // stopped early: the error is no longer wanted
        }
    }

    /// <summary>The whole text at once, in whole sentences (no short first piece: nothing plays early).</summary>
    public float[] Synthesize(string text) => Render(SplitSentences(text)).SelectMany(a => a).ToArray();

    /// <summary>A whole 16-bit mono PCM WAV file.</summary>
    public byte[] SynthesizeWav(string text) => ToWav(Synthesize(text));

    public static byte[] ToWav(float[] audio)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.ASCII);
        var data = audio.Length * 2;
        w.Write("RIFF"u8); w.Write(36 + data); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(SampleRate); w.Write(SampleRate * 2);
        w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(data);
        foreach (var x in audio) w.Write((short)Math.Round(Math.Clamp(x, -1f, 1f) * 32767));
        w.Flush();
        return ms.ToArray();
    }

    public void Dispose() => _session.Dispose();
}
