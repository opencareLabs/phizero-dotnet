using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace PHIZero.Detection;

/// <summary>
/// Local name and place finder: a BERT token-classification model (CoNLL-2003 labels PER, LOC,
/// ORG, MISC) run with ONNX Runtime on the CPU. Nothing leaves the process.
///
/// Default model: Xenova/bert-base-NER (onnx/model_quantized.onnx, int8, about 104 MiB), the ONNX
/// export of dslim/bert-base-NER. Licence: MIT (both repos), so it may be redistributed with a
/// copy of the licence. The folder needs model_quantized.onnx (or model.onnx), vocab.txt and
/// config.json. Point PHIZERO_NER_MODEL at it, or pass the folder.
/// </summary>
public sealed class BertNerFinder : IEntityFinder, IDisposable
{
    const int MaxPieces = 500;
    readonly InferenceSession _session;
    readonly Dictionary<string, int> _vocab;
    readonly string[] _labels;
    readonly bool _typeIds;
    readonly int _cls, _sep, _unk;

    public string ModelDir { get; }

    public BertNerFinder(string modelDir)
    {
        ModelDir = modelDir;
        var onnx = new[] { "model_quantized.onnx", "model.onnx", Path.Combine("onnx", "model_quantized.onnx"), Path.Combine("onnx", "model.onnx") }
            .Select(f => Path.Combine(modelDir, f)).FirstOrDefault(File.Exists)
            ?? throw new FileNotFoundException($"no model_quantized.onnx or model.onnx in {modelDir}");
        var opts = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL, IntraOpNumThreads = 2 };
        _session = new InferenceSession(onnx, opts);
        _typeIds = _session.InputMetadata.ContainsKey("token_type_ids");
        _vocab = File.ReadLines(Path.Combine(modelDir, "vocab.txt")).Select((w, i) => (w, i)).ToDictionary(x => x.w, x => x.i);
        using var cfg = JsonDocument.Parse(File.ReadAllText(Path.Combine(modelDir, "config.json")));
        var id2 = cfg.RootElement.GetProperty("id2label");
        _labels = new string[id2.EnumerateObject().Count()];
        foreach (var p in id2.EnumerateObject()) _labels[int.Parse(p.Name)] = p.Value.GetString()!;
        _cls = _vocab["[CLS]"]; _sep = _vocab["[SEP]"]; _unk = _vocab["[UNK]"];
    }

    /// <summary>The model folder from PHIZERO_NER_MODEL, or ./models/bert-base-NER, or null.</summary>
    public static string? DefaultDir()
    {
        var env = Environment.GetEnvironmentVariable("PHIZERO_NER_MODEL");
        if (!string.IsNullOrWhiteSpace(env)) return env;
        foreach (var d in new[] { Path.Combine(AppContext.BaseDirectory, "models", "bert-base-NER"), Path.Combine("models", "bert-base-NER") })
            if (File.Exists(Path.Combine(d, "vocab.txt"))) return d;
        return null;
    }

    public void Dispose() => _session.Dispose();

    public IEnumerable<RawFind> Find(string text, IReadOnlyList<string>? context)
    {
        var words = BasicTokens(text);
        var found = new List<RawFind>();
        // pieces per basic token; long text is cut into windows at token boundaries
        var pieces = words.Select(w => WordPiece(text.Substring(w.Start, w.End - w.Start))).ToList();
        int i = 0;
        while (i < words.Count)
        {
            int j = i, n = 0;
            while (j < words.Count && (n + pieces[j].Count <= MaxPieces || j == i)) { n += pieces[j].Count; j++; }
            found.AddRange(RunWindow(words, pieces, i, j));
            i = j;
        }
        return found;
    }

    List<RawFind> RunWindow(List<(int Start, int End)> words, List<List<int>> pieces, int from, int to)
    {
        var ids = new List<long> { _cls };
        var first = new List<int>();  // index of each word's first piece
        for (int w = from; w < to; w++)
        {
            first.Add(ids.Count);
            ids.AddRange(pieces[w].Take(MaxPieces).Select(p => (long)p));
        }
        ids.Add(_sep);
        int len = ids.Count;
        var shape = new[] { 1, len };
        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(ids.ToArray(), shape)),
            NamedOnnxValue.CreateFromTensor("attention_mask", new DenseTensor<long>(Enumerable.Repeat(1L, len).ToArray(), shape)),
        };
        if (_typeIds) inputs.Add(NamedOnnxValue.CreateFromTensor("token_type_ids", new DenseTensor<long>(new long[len], shape)));
        using var outs = _session.Run(inputs);
        var logits = outs.First().AsTensor<float>();
        int k = _labels.Length;

        var res = new List<RawFind>();
        string? curType = null;
        int curStart = 0, curEnd = 0;
        double probSum = 0;
        int count = 0;
        void Close()
        {
            if (curType is not null) res.Add(new RawFind(curStart, curEnd, curType, probSum / count));
            curType = null;
        }
        for (int w = 0; w < first.Count; w++)
        {
            int t = first[w];
            int best = 0;
            float max = float.MinValue;
            for (int c = 0; c < k; c++) if (logits[0, t, c] > max) { max = logits[0, t, c]; best = c; }
            double z = 0;
            for (int c = 0; c < k; c++) z += Math.Exp(logits[0, t, c] - max);
            double prob = 1.0 / z;
            string lab = _labels[best];
            var (ws, we) = words[from + w];
            if (lab == "O") { Close(); continue; }
            string type = lab[2..] switch { "PER" => "PERSON", "LOC" => "LOCATION", "ORG" => "ORGANIZATION", _ => "MISC" };
            if (lab.StartsWith("I-") && curType == type) { curEnd = we; probSum += prob; count++; continue; }
            Close();
            curType = type; curStart = ws; curEnd = we; probSum = prob; count = 1;
        }
        Close();
        return res;
    }

    /// <summary>BERT basic tokenizer for a cased model: split on spaces and around punctuation, with offsets.</summary>
    internal static List<(int Start, int End)> BasicTokens(string text)
    {
        var outp = new List<(int, int)>();
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c) || char.IsControl(c)) { i++; continue; }
            if (IsPunct(c)) { outp.Add((i, i + 1)); i++; continue; }
            int s = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]) && !char.IsControl(text[i]) && !IsPunct(text[i])) i++;
            outp.Add((s, i));
        }
        return outp;
    }

    static bool IsPunct(char c) =>
        (c >= 33 && c <= 47) || (c >= 58 && c <= 64) || (c >= 91 && c <= 96) || (c >= 123 && c <= 126) || char.IsPunctuation(c);

    List<int> WordPiece(string word)
    {
        if (word.Length > 100) return [_unk];
        var outp = new List<int>();
        int start = 0;
        while (start < word.Length)
        {
            int end = word.Length, id = -1;
            while (start < end)
            {
                var sub = (start > 0 ? "##" : "") + word[start..end];
                if (_vocab.TryGetValue(sub, out var v)) { id = v; break; }
                end--;
            }
            if (id < 0) return [_unk];
            outp.Add(id);
            start = end;
        }
        return outp;
    }
}
