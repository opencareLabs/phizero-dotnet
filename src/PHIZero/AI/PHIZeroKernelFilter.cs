using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.SemanticKernel;

namespace PHIZero.AI;

/// <summary>
/// Semantic Kernel filters. Add once: <c>kernel.UsePHIZero(guard, "cloud-llm")</c>.
/// <list type="bullet">
/// <item>Prompt render: the rendered prompt is masked before it goes to the model; if raw PHI is
/// still in it and the engine is not allowed PHI, the call is stopped (PHIBlockedException).</item>
/// <item>Prompt function result: tokens in the model's reply are put back.</item>
/// <item>Native (tool) functions: arguments get real values only for the labels the policy lets the
/// tool (function name, or Plugin.Function) receive; raw PHI of other labels is blocked; the result
/// is masked before it returns to the model.</item>
/// </list>
/// The session id is read from KernelArguments["phizero.session"], else <c>defaultSession</c>.
/// If you call the model through an IChatClient, the PHIZeroChatClient guard covers chat history and
/// tool calls as well; these filters cover prompt templates and kernel functions.
/// </summary>
public sealed class PHIZeroKernelFilter(PHIGuard guard, string llmEngine, string defaultSession = "default")
    : IPromptRenderFilter, IFunctionInvocationFilter
{
    public const string SessionKey = "phizero.session";
    readonly ConditionalWeakTable<KernelFunction, object> _promptFunctions = new();

    PHISession Session(KernelArguments args) =>
        guard.Session(args.TryGetValue(SessionKey, out var v) && v is string id ? id : defaultSession);

    public async Task OnPromptRenderAsync(PromptRenderContext context, Func<PromptRenderContext, Task> next)
    {
        await next(context).ConfigureAwait(false);
        _promptFunctions.AddOrUpdate(context.Function, new object());
        if (context.RenderedPrompt is not { } prompt) return;
        var s = Session(context.Arguments);
        var masked = MaskChatPrompt(s, prompt, llmEngine);
        s.AssertClean(masked, llmEngine);
        context.RenderedPrompt = masked;
    }

    static readonly Regex MessageTag = new(@"<message\b(?<attrs>[^>]*)>(?<body>.*?)</message>",
        RegexOptions.Singleline | RegexOptions.CultureInvariant);
    static readonly Regex RoleAttr = new(@"\brole\s*=\s*""(?<role>[^""]*)""", RegexOptions.CultureInvariant);

    /// <summary>A chat prompt (&lt;message role="..."&gt; tags) is masked one message at a time, each
    /// user message with the assistant message before it as context, as the IChatClient guard does.
    /// Without that, "Four four seven, two nine one" after "your record number?" lost its label.
    /// Any other prompt is masked as one text with no context.</summary>
    static string MaskChatPrompt(PHISession s, string prompt, string engine)
    {
        if (!MessageTag.IsMatch(prompt)) return s.Mask(prompt, "", engine: engine);
        var sb = new StringBuilder();
        int at = 0;
        string prevAssistant = "";
        foreach (Match m in MessageTag.Matches(prompt))
        {
            sb.Append(s.Mask(prompt[at..m.Index], "", engine: engine));  // text between tags, if any
            var role = RoleAttr.Match(m.Groups["attrs"].Value) is { Success: true } r ? r.Groups["role"].Value : "";
            var body = m.Groups["body"];
            var ctx = role == "user" ? prevAssistant : "";
            // SK HTML-encodes variable values ("O'Callaghan" -> "O&#39;Callaghan"); mask the plain text,
            // then encode it again. A body with child tags (<text>, <image>) is masked as it is.
            var masked = body.Value.Contains('<')
                ? s.Mask(body.Value, ctx, engine: engine)
                : WebUtility.HtmlEncode(s.Mask(WebUtility.HtmlDecode(body.Value), ctx, engine: engine));
            sb.Append(prompt, m.Index, body.Index - m.Index)
              .Append(masked)
              .Append(prompt, body.Index + body.Length, m.Index + m.Length - body.Index - body.Length);
            if (role == "assistant") prevAssistant = WebUtility.HtmlDecode(body.Value);
            at = m.Index + m.Length;
        }
        return sb.Append(s.Mask(prompt[at..], "", engine: engine)).ToString();
    }

    public async Task OnFunctionInvocationAsync(FunctionInvocationContext context, Func<FunctionInvocationContext, Task> next)
    {
        var s = Session(context.Arguments);
        // shortcut: SK has no public "is a prompt function" flag; its prompt functions are
        // KernelFunctionFromPrompt (internal). Mark others with AdditionalProperties["phizero.prompt"].
        bool isPrompt = context.Function.GetType().Name.Contains("FromPrompt", StringComparison.Ordinal) ||
                        context.Function.Metadata.AdditionalProperties.ContainsKey("phizero.prompt") ||
                        _promptFunctions.TryGetValue(context.Function, out _);
        if (!isPrompt)
        {
            var tool = context.Function.PluginName is { Length: > 0 } p && guard.Policy.Tools.ContainsKey($"{p}.{context.Function.Name}")
                ? $"{p}.{context.Function.Name}" : context.Function.Name;
            var args = context.Arguments.Where(kv => kv.Key != SessionKey).ToDictionary(kv => kv.Key, kv => kv.Value);
            foreach (var (k, v) in s.ToolArgs(tool, args)) context.Arguments[k] = v;  // throws PHIBlockedException
            await next(context).ConfigureAwait(false);
            if (context.Result.GetValue<object>() is { } r)
                context.Result = new FunctionResult(context.Result, s.ToolResult(tool, r));
            return;
        }
        await next(context).ConfigureAwait(false);
        _promptFunctions.AddOrUpdate(context.Function, new object());
        switch (context.Result.GetValue<object>())
        {
            case string text:
                s.NoteAgentTurn(text);
                context.Result = new FunctionResult(context.Result, s.Unmask(text));
                break;
            case ChatMessageContent { Content: { } text } m:
                s.NoteAgentTurn(text);
                context.Result = new FunctionResult(context.Result,
                    new ChatMessageContent(m.Role, s.Unmask(text), m.ModelId, metadata: m.Metadata));
                break;
        }
    }
}

public static class PHIZeroKernelExtensions
{
    /// <summary>Add the PHIZero prompt and function filters to this kernel.</summary>
    public static PHIZeroKernelFilter UsePHIZero(this Kernel kernel, PHIGuard guard, string llmEngine, string defaultSession = "default")
    {
        var f = new PHIZeroKernelFilter(guard, llmEngine, defaultSession);
        kernel.PromptRenderFilters.Add(f);
        kernel.FunctionInvocationFilters.Add(f);
        return f;
    }
}
