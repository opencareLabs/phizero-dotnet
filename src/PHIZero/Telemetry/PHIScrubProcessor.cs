using System.Diagnostics;
using OpenTelemetry;

namespace PHIZero.Telemetry;

/// <summary>
/// An OpenTelemetry processor that scrubs each finished span (Activity) before the exporters after
/// it see it: display name, string tags, status description, and the string tags of span events.
/// Add it before your exporter:
/// <code>
/// Sdk.CreateTracerProviderBuilder().AddSource("app")
///    .AddProcessor(new PHIScrubProcessor(guard))
///    .AddOtlpExporter().Build();
/// </code>
/// shortcut: .NET has no API to rename a span event, so an event NAME is not scrubbed (its tags are);
/// put text in event tags, not names. Baggage is not scrubbed; do not put PHI in baggage.
/// </summary>
public sealed class PHIScrubProcessor(PHIGuard guard) : BaseProcessor<Activity>
{
    public override void OnEnd(Activity a)
    {
        a.DisplayName = guard.Scrub(a.DisplayName);
        foreach (var (k, v) in a.TagObjects.ToList())
            if (v is string s) a.SetTag(k, guard.Scrub(s));
            else if (v is string[] arr) a.SetTag(k, arr.Select(guard.Scrub).ToArray());
        if (!string.IsNullOrEmpty(a.StatusDescription)) a.SetStatus(a.Status, guard.Scrub(a.StatusDescription));
        foreach (var e in a.Events)
            foreach (var (k, v) in e.Tags.ToList())
                if (v is string s && guard.Scrub(s) is var c && c != s && !SetEventTag(e.Tags, k, c))
                    throw new InvalidOperationException("PHIZero cannot scrub span event tags on this runtime; the span is not exported");
        guard.Ledger.Add("trace", "scrubbed");
    }

    // shortcut: an ActivityEvent's tags are an internal list (Activity+TagsLinkedList) with a Set
    // method; there is no public API to change them. Read once by reflection; if a runtime update
    // removes it, OnEnd throws (fails closed) and the unit test shows it.
    static System.Reflection.MethodInfo? _set;

    static bool SetEventTag(IEnumerable<KeyValuePair<string, object?>> tags, string key, string value)
    {
        if (tags is ActivityTagsCollection atc) { atc[key] = value; return true; }
        _set ??= tags.GetType().GetMethod("Set", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
                                         [typeof(KeyValuePair<string, object?>)]);
        if (_set is null) return false;
        _set.Invoke(tags, [new KeyValuePair<string, object?>(key, value)]);
        return true;
    }
}
