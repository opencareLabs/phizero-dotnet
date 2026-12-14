using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace PHIZero.AI;

/// <summary>
/// A Microsoft.Extensions.AI delegating chat client: every message is masked before the model sees
/// it, and real values are put back in the reply. Place it next to the model, inside any
/// FunctionInvokingChatClient, so tool calls also pass through it:
/// <code>
/// IChatClient client = new ChatClientBuilder(modelClient)
///     .UseFunctionInvocation()
///     .UsePHIZero(guard, "cloud-llm", options => (string)options!.AdditionalProperties!["call_id"]!)
///     .Build();
/// </code>
/// A user message gets the assistant message before it as context; system, assistant and tool text
/// get none. If raw PHI would still reach an engine without phi_allowed, the call is not made and
/// <see cref="PHIBlockedException"/> is thrown. Tool-call arguments come back with real values only
/// for the labels the policy lets that tool receive; tool results are masked.
/// The masked reply text (with tokens) is kept in ChatResponse.AdditionalProperties["phizero.masked_text"],
/// so a TTS router can call <see cref="PHISession.ForTts"/> on it.
/// </summary>
public sealed class PHIZeroChatClient(IChatClient inner, PHIGuard guard, string llmEngine, Func<ChatOptions?, string> sessionId)
    : DelegatingChatClient(inner)
{
    public const string MaskedTextKey = "phizero.masked_text";
    static readonly Regex SentenceEnd = new(@"[.!?](?:\s|$)", RegexOptions.CultureInvariant);

    public PHIZeroChatClient(IChatClient inner, PHIGuard guard, string llmEngine, string sessionId)
        : this(inner, guard, llmEngine, _ => sessionId) { }

    /// <summary>Put real values back in replies (default). Off: the caller gets tokens.</summary>
    public bool Unmask { get; init; } = true;

    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
                                                             CancellationToken cancellationToken = default)
    {
        var s = guard.Session(sessionId(options));
        var masked = Prepare(s, messages);
        var resp = await base.GetResponseAsync(masked, options, cancellationToken).ConfigureAwait(false);
        var text = resp.Text;
        if (!string.IsNullOrEmpty(text)) s.NoteAgentTurn(text);
        (resp.AdditionalProperties ??= [])[MaskedTextKey] = text;
        foreach (var m in resp.Messages) Restore(s, m);
        return resp;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var s = guard.Session(sessionId(options));
        var masked = Prepare(s, messages);
        var buf = new StringBuilder();
        var turn = new StringBuilder();
        ChatResponseUpdate? lastText = null;
        await foreach (var u in base.GetStreamingResponseAsync(masked, options, cancellationToken).ConfigureAwait(false))
        {
            var texts = u.Contents.OfType<TextContent>().ToList();
            foreach (var c in u.Contents.OfType<FunctionCallContent>()) RestoreCall(s, c);
            if (texts.Count == 0) { yield return u; continue; }
            foreach (var t in texts) { buf.Append(t.Text); u.Contents.Remove(t); }
            lastText = u;
            // hold streamed text until tokens are whole and a sentence ends ("[PHO" "NE_1].")
            int cut = Ready(buf.ToString());
            if (cut > 0)
            {
                var piece = buf.ToString(0, cut);
                buf.Remove(0, cut);
                turn.Append(piece);
                u.Contents.Add(new TextContent(Unmask ? s.Unmask(piece) : piece));
            }
            if (u.Contents.Count > 0) yield return u;
        }
        if (buf.Length > 0)
        {
            var piece = buf.ToString();
            turn.Append(piece);
            yield return new ChatResponseUpdate(lastText?.Role ?? ChatRole.Assistant, Unmask ? s.Unmask(piece) : piece)
                { MessageId = lastText?.MessageId, ResponseId = lastText?.ResponseId };
        }
        if (turn.Length > 0) s.NoteAgentTurn(turn.ToString());
    }

    static int Ready(string b)
    {
        int cut = 0;
        foreach (Match m in SentenceEnd.Matches(b))
        {
            var head = b[..(m.Index + m.Length)];
            if (head.Count(c => c == '[') == head.Count(c => c == ']')) cut = m.Index + m.Length;
        }
        return cut;
    }

    /// <summary>Mask every message, then run the final check over the whole context.</summary>
    List<ChatMessage> Prepare(PHISession s, IEnumerable<ChatMessage> messages)
    {
        var outp = new List<ChatMessage>();
        var list = messages.ToList();
        var toolNames = list.SelectMany(m => m.Contents.OfType<FunctionCallContent>()).GroupBy(f => f.CallId)
            .ToDictionary(g => g.Key, g => g.First().Name);
        string previous = "";
        foreach (var m in list)
        {
            var ctx = m.Role == ChatRole.User ? previous : "";
            var copy = m.Clone();
            copy.Contents = m.Contents.Select(c => MaskContent(s, c, ctx, toolNames)).ToList();
            if (m.Role == ChatRole.Assistant) previous = copy.Text;
            outp.Add(copy);
        }
        if (guard.Policy.Engine(llmEngine).PhiAllowed) return outp;
        if (s.Learn(Flat(outp)).Count == 0)
        {
            guard.Ledger.Add("llm", "allowed", llmEngine, session: s.Id);
            return outp;
        }
        // The final check read the whole context and found more than the per-message mask did.
        // Learn() kept those values: mask them, then check once more (throws PHIBlockedException).
        foreach (var m in outp)
            m.Contents = m.Contents.Select(c => c is TextContent t ? new TextContent(s.MaskKnown(t.Text)) : c).ToList();
        s.AssertClean(Flat(outp), llmEngine);
        return outp;
    }

    static string Flat(IEnumerable<ChatMessage> ms) => string.Join("\n", ms.Select(m => m.Text));

    static AIContent MaskContent(PHISession s, AIContent c, string ctx, Dictionary<string, string> toolNames) => c switch
    {
        TextContent t => new TextContent(Text.ContainsToken(t.Text) && !HasRaw(s, t.Text) ? t.Text : s.Mask(t.Text, ctx)),
        FunctionCallContent f => new FunctionCallContent(f.CallId, f.Name,
            f.Arguments?.ToDictionary(kv => kv.Key, kv => MaskValue(s, kv.Value))),
        FunctionResultContent r => new FunctionResultContent(r.CallId,
            s.ToolResult(toolNames.GetValueOrDefault(r.CallId, "tool"), Normalize(r.Result))),
        _ => c,
    };

    // A text that already carries tokens and has no raw PHI left was masked on an earlier turn.
    static bool HasRaw(PHISession s, string text) => s.RawLabels(text).Count > 0;

    static object? MaskValue(PHISession s, object? v) => Normalize(v) switch
    {
        string str => s.Mask(str, ""),
        IDictionary<string, object?> d => d.ToDictionary(kv => kv.Key, kv => MaskValue(s, kv.Value)),
        IList<object?> l => l.Select(x => MaskValue(s, x)).ToList(),
        var o => o,
    };

    static object? Normalize(object? v) => v is System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.String } je ? je.GetString() : v;

    void Restore(PHISession s, ChatMessage m)
    {
        foreach (var c in m.Contents.OfType<FunctionCallContent>()) RestoreCall(s, c);
        if (!Unmask) return;
        m.Contents = m.Contents.Select(c => c is TextContent t ? new TextContent(s.Unmask(t.Text)) : c).ToList();
    }

    void RestoreCall(PHISession s, FunctionCallContent c)
    {
        if (c.Arguments is null) return;
        try
        {
            var back = s.ToolArgs(c.Name, c.Arguments);
            foreach (var (k, v) in back) c.Arguments[k] = v;
        }
        catch (PHIBlockedException)
        {
            // raw PHI of a label this tool may not get: leave the arguments as the model wrote them
            // (tokens stay tokens); the blocked event is in the ledger.
        }
    }
}

public static class PHIZeroChatClientBuilderExtensions
{
    /// <summary>Add the PHIZero guard. sessionId picks the call/chat id from the request options.</summary>
    public static ChatClientBuilder UsePHIZero(this ChatClientBuilder builder, PHIGuard guard, string llmEngine,
                                               Func<ChatOptions?, string> sessionId, bool unmask = true) =>
        builder.Use(inner => new PHIZeroChatClient(inner, guard, llmEngine, sessionId) { Unmask = unmask });

    public static ChatClientBuilder UsePHIZero(this ChatClientBuilder builder, PHIGuard guard, string llmEngine, string sessionId,
                                               bool unmask = true) =>
        builder.UsePHIZero(guard, llmEngine, _ => sessionId, unmask);
}
