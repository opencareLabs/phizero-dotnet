using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Sentry;

namespace PHIZero.Sentry;

/// <summary>
/// Sentry for .NET (Sentry 7.x) without PHI in crash reports, transactions and spans, breadcrumbs or logs.
/// <code>
/// SentrySdk.Init(o => { o.Dsn = "..."; o.UsePHIZero(guard); });
/// </code>
/// Sets <c>SendDefaultPii = false</c> and the four hooks: <c>SetBeforeSend</c> (error events),
/// <c>SetBeforeSendTransaction</c> (transactions and their spans), <c>SetBeforeBreadcrumb</c> and
/// <c>SetBeforeSendLog</c>. Each masks values with <see cref="PHIGuard.Scrub"/> (known values from the vault,
/// sound-alike names, the detector). Frame names, file names, line numbers, exception types, ids and keys are
/// kept, so a report still points at the bug. A token the model already saw (<c>[NAME_1]</c>) keeps its shape.
/// A hook that fails drops the item (the log is emptied); the raw item is never sent.
/// Same rules as the Python package's <c>phizero.sentry</c>.
/// </summary>
public static class PHISentry
{
    /// <summary>Values under these JSON keys are kept: they locate the bug or identify the item.</summary>
    public static readonly IReadOnlySet<string> KeepKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "filename", "abs_path", "function", "module", "lineno", "colno", "in_app", "package", "platform",
        "instruction_addr", "symbol_addr", "image_addr", "addr_mode", "function_id",
        "type", "mechanism", "event_id", "timestamp", "start_timestamp", "level", "logger", "release", "environment",
        "dist", "sdk", "modules", "debug_meta", "trace_id", "span_id", "parent_span_id", "op", "origin", "status",
        "sampled", "category", "server_name", "transaction_info",
    };

    static readonly Regex Id = new(@"^(?=.*[a-f])[0-9a-f]{16}$|^(?=.*[a-f])[0-9a-f]{32}$|^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$",
                                   RegexOptions.CultureInvariant);
    static readonly Regex Place = new(@"\[([A-Z][A-Z_]*)\]", RegexOptions.CultureInvariant);
    // a machine time (context fields such as app_start_time, boot_time): kept, the Sentry types parse it back
    static readonly Regex Stamp = new(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d+)?)?(Z|[+-]\d{2}:\d{2})?$", RegexOptions.CultureInvariant);

    /// <summary>Turns on the PHIZero hooks. <paramref name="engine"/> is the policy engine name the ledger events
    /// carry (for <c>phizero map</c>).</summary>
    public static SentryOptions UsePHIZero(this SentryOptions o, PHIGuard guard, string? engine = "sentry")
    {
        o.SendDefaultPii = false;
        o.SetBeforeSend((e, _) => Round(guard, engine, "sentry:event", e, (w, x) => x.WriteTo(w, null), SentryEvent.FromJson));
        o.SetBeforeSendTransaction((t, _) => Round(guard, engine, "sentry:transaction", t, (w, x) => x.WriteTo(w, null), SentryTransaction.FromJson));
        o.SetBeforeBreadcrumb((b, _) => Round(guard, engine, "sentry:breadcrumb", b, (w, x) => x.WriteTo(w, null), Breadcrumb.FromJson));
        o.SetBeforeSendLog(l => ScrubLog(guard, engine, l));
        return o;
    }

    /// <summary>Item -> JSON -> scrubbed -> item. The Sentry types have no public setters for most fields, but each
    /// reads and writes its own JSON.</summary>
    static T? Round<T>(PHIGuard guard, string? engine, string hop, T item, Action<Utf8JsonWriter, T> write, Func<JsonElement, T> read)
        where T : class
    {
        try
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms)) write(w, item);
            var node = JsonNode.Parse(ms.ToArray());
            var labels = new List<string>();
            node = Tree(guard, node, null, labels);
            using var doc = JsonDocument.Parse(node!.ToJsonString());
            var clean = read(doc.RootElement.Clone());
            guard.Ledger.Add(hop, "scrubbed", engine: engine, labels: labels);
            return clean;
        }
        catch (Exception ex)
        {
            // the reason names the error type only: an error message may quote the item's text
            guard.Ledger.Add(hop, "blocked", engine: engine, reason: $"scrub failed ({ex.GetType().Name}); item dropped");
            return null;
        }
    }

    static SentryLog? ScrubLog(PHIGuard guard, string? engine, SentryLog log)
    {
        try
        {
            var labels = new List<string>();
            var msg = Text(guard, log.Message ?? "", labels);
            var tpl = log.Template is null ? null : Text(guard, log.Template, labels);
            var pars = log.Parameters.Select(p => p.Value is string s
                ? new KeyValuePair<string, object>(p.Key, Text(guard, s, labels)) : p).ToArray();
            SetInit(log, nameof(SentryLog.Message), msg);
            SetInit(log, nameof(SentryLog.Template), tpl);
            SetInit(log, nameof(SentryLog.Parameters), System.Collections.Immutable.ImmutableArray.Create(pars));
            if (log.Message != msg) throw new InvalidOperationException("log message not replaced");
            guard.Ledger.Add("sentry:log", "scrubbed", engine: engine, labels: labels);
            return log;
        }
        catch (Exception)
        {
            guard.Ledger.Add("sentry:log", "blocked", engine: engine, reason: "scrub failed; log dropped");
            return null;
        }
    }

    // shortcut: SentryLog's Message, Template and Parameters are init-only, and SetBeforeSendLog gives no way to make a
    // new log. They are set through their init accessors by reflection; if a Sentry update removes them, the hook
    // throws and the log is dropped (fails closed) and the unit test shows it.
    static void SetInit(object o, string prop, object? value) =>
        (o.GetType().GetProperty(prop)?.SetMethod ?? throw new InvalidOperationException($"SentryLog.{prop} has no setter"))
            .Invoke(o, [value]);

    static string Text(PHIGuard guard, string s, List<string> labels)
    {
        if (s.Length < 3 || Id.IsMatch(s) || Stamp.IsMatch(s)) return s;
        var outp = guard.Scrub(s);
        if (outp != s)
        {
            var before = Place.Matches(s).Select(m => m.Groups[1].Value).ToList();
            foreach (Match m in Place.Matches(outp))
                if (!before.Remove(m.Groups[1].Value)) labels.Add(m.Groups[1].Value);
        }
        return outp;
    }

    /// <summary>Scrubs every string value in a JSON tree except under <see cref="KeepKeys"/>. Frame variables
    /// (<c>vars</c>) are scrubbed whatever their type.</summary>
    public static JsonNode? Tree(PHIGuard guard, JsonNode? n, string? key, List<string> labels)
    {
        if (key is not null && KeepKeys.Contains(key)) return n;
        switch (n)
        {
            case JsonObject o when key == "vars":
                foreach (var (k, v) in o.ToList()) o[k] = Text(guard, v?.ToJsonString() ?? "null", labels);
                return o;
            case JsonObject o:
                foreach (var (k, v) in o.ToList())
                    if (Tree(guard, v, k, labels) is var c && !ReferenceEquals(c, v)) o[k] = c;
                return o;
            case JsonArray a:
                for (int i = 0; i < a.Count; i++)
                    if (Tree(guard, a[i], null, labels) is var c && !ReferenceEquals(c, a[i])) a[i] = c;
                return a;
            case JsonValue v when v.GetValueKind() == JsonValueKind.String:
                var s = v.GetValue<string>();
                var t = Text(guard, s, labels);
                return t == s ? v : JsonValue.Create(t);
            default:
                return n;
        }
    }
}
