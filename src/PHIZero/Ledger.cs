using System.Text.Json;
using System.Text.Json.Serialization;

namespace PHIZero;

/// <summary>One counts-only event. It never holds a PHI value, only labels and counts.</summary>
public sealed record LedgerEvent(
    [property: JsonPropertyName("hop")] string Hop,
    [property: JsonPropertyName("action")] string Action,
    [property: JsonPropertyName("engine")] string? Engine,
    [property: JsonPropertyName("labels")] Dictionary<string, int> Labels,
    [property: JsonPropertyName("reason")] string? Reason,
    [property: JsonPropertyName("session")] string? Session,
    [property: JsonPropertyName("t")] double T);

/// <summary>
/// Counts-only event record (same JSONL as the Python package). Totals are kept for the life of
/// the process; the event list keeps the last <c>maxEvents</c>.
/// </summary>
public sealed class Ledger(int maxEvents = 10000)
{
    readonly LinkedList<LedgerEvent> _events = new();
    readonly SortedDictionary<(string, string), int> _totals = new(Comparer<(string, string)>.Create((a, b) =>
    {
        int c = string.CompareOrdinal(a.Item1, b.Item1);
        return c != 0 ? c : string.CompareOrdinal(a.Item2, b.Item2);
    }));
    readonly Dictionary<(string, string), Dictionary<string, int>> _labels = new();
    readonly Lock _lock = new();

    public void Add(string hop, string action, string? engine = null, IEnumerable<string>? labels = null,
                    string? reason = null, string? session = null)
    {
        var counts = new Dictionary<string, int>();
        foreach (var l in labels ?? []) counts[l] = counts.GetValueOrDefault(l) + 1;
        Record(new LedgerEvent(hop, action, engine, counts, reason, session, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0));
    }

    void Record(LedgerEvent ev)
    {
        lock (_lock)
        {
            _events.AddLast(ev);
            while (_events.Count > maxEvents) _events.RemoveFirst();
            var k = (ev.Hop, ev.Action);
            _totals[k] = _totals.GetValueOrDefault(k) + 1;
            if (!_labels.TryGetValue(k, out var c)) _labels[k] = c = new();
            foreach (var (l, n) in ev.Labels) c[l] = c.GetValueOrDefault(l) + n;
        }
    }

    public List<LedgerEvent> Events { get { lock (_lock) return _events.ToList(); } }

    public int Count(string? hop = null, string? action = null)
    {
        lock (_lock)
            return _totals.Where(kv => (hop is null || kv.Key.Item1 == hop) && (action is null || kv.Key.Item2 == action)).Sum(kv => kv.Value);
    }

    public Dictionary<string, int> Labels(string hop, string action)
    {
        lock (_lock) return _labels.TryGetValue((hop, action), out var c) ? new(c) : new();
    }

    public Dictionary<string, int> Totals()
    {
        lock (_lock) return _totals.ToDictionary(kv => $"{kv.Key.Item1}/{kv.Key.Item2}", kv => kv.Value);
    }

    public void WriteJsonl(string path)
    {
        using var w = new StreamWriter(path, false, new System.Text.UTF8Encoding(false));
        foreach (var e in Events) w.Write(JsonSerializer.Serialize(e) + "\n");
    }

    public static Ledger ReadJsonl(string path)
    {
        var led = new Ledger();
        foreach (var line in File.ReadLines(path))
            if (!string.IsNullOrWhiteSpace(line)) led.Record(JsonSerializer.Deserialize<LedgerEvent>(line)!);
        return led;
    }
}
