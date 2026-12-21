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
/// Span event NAMES: a name on the allow-list (<see cref="DefaultEventNames"/> plus the names you pass)
/// is kept; any other name is free text that may hold PHI and is not worth the risk of a missed find.
/// With <see cref="UnknownEventNames.Rename"/> (the default) such an event becomes <c>phizero.event</c>
/// with its time and scrubbed tags; with <see cref="UnknownEventNames.Drop"/> it is left out of the span.
/// Event tags are scrubbed as usual. Baggage is not scrubbed; do not put PHI in baggage.
/// </summary>
public sealed class PHIScrubProcessor(PHIGuard guard, IEnumerable<string>? eventNames = null,
                                      UnknownEventNames unknownEvents = UnknownEventNames.Rename) : BaseProcessor<Activity>
{
    /// <summary>Event names kept as they are: OpenTelemetry's exception event and PHIZero's own.</summary>
    public static readonly IReadOnlySet<string> DefaultEventNames = new HashSet<string>(StringComparer.Ordinal) { "exception", "phizero.event" };

    /// <summary>What a name not on the allow-list becomes.</summary>
    public const string RedactedEventName = "phizero.event";

    readonly HashSet<string> _keep = [.. DefaultEventNames, .. eventNames ?? []];

    /// <summary>The event names kept as they are.</summary>
    public IReadOnlySet<string> EventNames => _keep;

    public override void OnEnd(Activity a)
    {
        RenameEvents(a);
        a.DisplayName = guard.Scrub(a.DisplayName);
        foreach (var (k, v) in a.TagObjects.ToList())
            if (v is string s) a.SetTag(k, guard.ScrubField(k, s));
            else if (v is string[] arr) a.SetTag(k, arr.Select(x => guard.ScrubField(k, x)).ToArray());
            else if (v is int or long && Rules.SecretFields is { } sf && sf.IsMatch(k)) a.SetTag(k, "[SECRET]");
        if (!string.IsNullOrEmpty(a.StatusDescription)) a.SetStatus(a.Status, guard.Scrub(a.StatusDescription));
        foreach (var e in a.Events)
            foreach (var (k, v) in e.Tags.ToList())
                if (v is string s && guard.ScrubField(k, s) is var c && c != s && !SetEventTag(e.Tags, k, c))
                    throw new InvalidOperationException("PHIZero cannot scrub span event tags on this runtime; the span is not exported");
        guard.Ledger.Add("trace", "scrubbed");
    }

    // shortcut: an ActivityEvent's tags are an internal list (Activity+TagsLinkedList) with a Set
    // method; there is no public API to change them. Read once by reflection; if a runtime update
    // removes it, OnEnd throws (fails closed) and the unit test shows it.
    static System.Reflection.MethodInfo? _set;

    // shortcut: an Activity keeps its events in an internal linked list (Activity._events, a
    // DiagLinkedList<ActivityEvent> whose nodes hold the event in a Value field); there is no public
    // API to rename or drop one. Each node's event is replaced by one with the same time and tags and
    // the new name. If a runtime update removes these fields, OnEnd throws (fails closed), as for tags.
    const System.Reflection.BindingFlags Any = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;

    void RenameEvents(Activity a)
    {
        if (a.Events.All(e => _keep.Contains(e.Name))) return;
        if (unknownEvents == UnknownEventNames.Drop)
        {
            DropEvents(a);
            return;
        }
        var list = typeof(Activity).GetField("_events", Any)?.GetValue(a)
                   ?? throw new InvalidOperationException("PHIZero cannot rename span events on this runtime; the span is not exported");
        var node = list.GetType().GetField("_first", Any)?.GetValue(list);
        while (node is not null)
        {
            var value = node.GetType().GetField("Value", Any)
                        ?? throw new InvalidOperationException("PHIZero cannot rename span events on this runtime; the span is not exported");
            var e = (ActivityEvent)value.GetValue(node)!;
            if (!_keep.Contains(e.Name))
                value.SetValue(node, new ActivityEvent(RedactedEventName, e.Timestamp, new ActivityTagsCollection(e.Tags)));
            node = node.GetType().GetField("Next", Any)?.GetValue(node);
        }
        if (a.Events.Any(e => !_keep.Contains(e.Name)))
            throw new InvalidOperationException("PHIZero could not rename a span event; the span is not exported");
    }

    // shortcut: there is no public API to remove an event either. The event list (Activity._events) is
    // emptied by reflection and the kept events are added back in order with the public AddEvent. If a
    // runtime update removes the field, OnEnd throws (fails closed).
    void DropEvents(Activity a)
    {
        var kept = a.Events.Where(e => _keep.Contains(e.Name)).ToList();
        var dropped = a.Events.Count() - kept.Count;
        var field = typeof(Activity).GetField("_events", Any)
                    ?? throw new InvalidOperationException("PHIZero cannot drop span events on this runtime; the span is not exported");
        field.SetValue(a, null);
        foreach (var e in kept) a.AddEvent(e);
        if (a.Events.Any(e => !_keep.Contains(e.Name)) || a.Events.Count() != kept.Count)
            throw new InvalidOperationException("PHIZero could not drop a span event; the span is not exported");
        for (int i = 0; i < dropped; i++) guard.Ledger.Add("trace", "blocked", reason: "span event name not on the allow list");
    }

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

/// <summary>What <see cref="PHIScrubProcessor"/> does with a span event whose name is not on its allow-list.</summary>
public enum UnknownEventNames
{
    /// <summary>Keep the event as <c>phizero.event</c>, with its time and scrubbed tags.</summary>
    Rename,
    /// <summary>Leave the event out of the span.</summary>
    Drop,
}
