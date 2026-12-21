// SpokenPII-ASR benchmark, .NET side: PHIZero (.NET) masks every line of VoiceSafeKit's held-out speech-to-text set.
// Scoring uses VoiceSafeKit's own rule, which is Python, so the Python repo's harness scores this output:
//
//   python tools/spokenpii_bench.py fetch                                      # (opencareLabs/phizero) prints the folder
//   dotnet run --project tools/spokenpii-bench -c Release -- <folder>/benchmarks/data/spokenpii-asr-heldout.jsonl redacted-dotnet.jsonl
//   python tools/spokenpii_bench.py score --redacted redacted-dotnet.jsonl --engine "PHIZero 0.8.1 (.NET)"
//
// Add --keep-dates-places as a third argument for detection.keep_dates_places: true (expert determination).
//
// Data: VoiceSafeKit (MIT, Copyright (c) 2026 Mohamad Kanso) at commit f89d28fe1015d8384b58bfe1a243f7777ed795be;
// nothing is copied into this repo. Each line is masked on its own in a new session with no agent question before
// it, as VoiceSafeKit scores it. NER model: PHIZERO_NER_MODEL, else models/bert-base-NER.
using System.Text.Json;
using System.Text.Json.Nodes;
using PHIZero;
using PHIZero.Detection;

if (args.Length is not (2 or 3) || (args.Length == 3 && args[2] != "--keep-dates-places"))
{
    Console.Error.WriteLine("usage: PHIZero.SpokenPiiBench <spokenpii-asr-heldout.jsonl> <redacted.jsonl> [--keep-dates-places]");
    return 2;
}
var ner = Environment.GetEnvironmentVariable("PHIZERO_NER_MODEL") is { Length: > 0 } e ? e : Path.Combine("models", "bert-base-NER");
var cfg = new DetectionSettings { KeepDatesPlaces = args.Length == 3 };
var guard = new PHIGuard(new Policy { Detection = cfg }, new Detector(cfg, ner));
int n = 0;
using (var w = new StreamWriter(args[1], false, new System.Text.UTF8Encoding(false)))
{
    foreach (var line in File.ReadLines(args[0]))
    {
        if (string.IsNullOrWhiteSpace(line)) continue;
        var row = JsonNode.Parse(line)!;
        var id = $"b{n++}";
        var masked = guard.Session(id).Mask((string)row["asr"]!);
        guard.EndSession(id);
        w.Write(JsonSerializer.Serialize(new { id = (string)row["id"]!, redacted = masked }) + "\n");
    }
}
Console.WriteLine($"masked {n} lines -> {args[1]}");
return 0;
