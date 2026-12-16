// Smoke test for the PHIZero NuGet packages, run by tools/nuget-local-smoke.ps1 in a fresh console app
// that got PHIZero from a local folder feed. Fake data only; no network calls.
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using PHIZero;
using PHIZero.AI;

int fails = 0;
void Check(string what, bool ok) { Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); if (!ok) fails++; }

var guard = new PHIGuard(Policy.Load("policy.yaml"));
var secrets = new List<Secret> { new("Marisol", "NAME"), new("Quentaro", "NAME"), new("447 291 83", "MRN"), new("5552104491", "PHONE") };

// 1. the guard: spoken record number after the question, a name, restore, TTS routing
var s = guard.Session("smoke-1");
s.NoteAgentTurn("And your medical record number, please?");
Check("spoken MRN masked with the question as context", s.Mask("Four four seven, two nine one, eight three.") == "[MRN_1].");
s.NoteAgentTurn("Who am I speaking with?");
var masked = s.Mask("My name is Marisol Quentaro.");
Check($"name masked: {masked}", masked == "My name is [NAME_1].");
Check("restored", s.Unmask("Thanks [NAME_1].") == "Thanks Marisol Quentaro.");
Check("PHI sentence routed to local TTS", s.ForTts("Thanks [NAME_1], see you Tuesday.", "cloud-tts").Engine == "local-piper");
Check("clean sentence stays on cloud TTS", s.ForTts("See you Tuesday.", "cloud-tts").Engine == "cloud-tts");

// 2. Microsoft.Extensions.AI: what reaches the model holds no PHI
var seen = new List<string>();
var model = new Recorder(seen);
IChatClient chat = new ChatClientBuilder(model).UsePHIZero(guard, "cloud-llm", "smoke-2").Build();
var reply = await chat.GetResponseAsync([new ChatMessage(ChatRole.System, "You are the clinic agent."),
                                         new ChatMessage(ChatRole.User, "Hi, this is Marisol Quentaro, call me on 555-210-4491.")]);
Check("IChatClient: 0 PHI values reached the model", LeakScan.ScanText(string.Join("\n", seen), secrets).Count == 0);
Check($"IChatClient: reply restored: {reply.Text}", reply.Text.Contains("Marisol Quentaro"));

// 3. Semantic Kernel filters, a chat prompt
seen.Clear();
var kb = Kernel.CreateBuilder();
kb.Services.AddSingleton<IChatCompletionService>(new Recorder(seen).AsChatCompletionService());
var kernel = kb.Build();
kernel.UsePHIZero(guard, "cloud-llm");
await kernel.InvokePromptAsync("<message role=\"assistant\">{{$q}}</message><message role=\"user\">{{$a}}</message>",
    new KernelArguments { ["q"] = "What is the best number to call you back on?", ["a"] = "Five five five, two one zero, four four nine one.",
                          [PHIZeroKernelFilter.SessionKey] = "smoke-3" });
Check($"Semantic Kernel: spoken phone masked: {seen.LastOrDefault()}", seen.Count > 0 && seen[^1].Contains("[PHONE_1]") &&
      !seen[^1].Contains("four four nine one", StringComparison.OrdinalIgnoreCase));

// 4. the vendor check on the example policy (its engines are set up safely)
var findings = Vendors.CheckAll(guard.Policy.Engines);
Check($"vendor check: {findings.Count} finding(s) on the example policy", findings.Count == 0);

Console.WriteLine(fails == 0 ? "smoke: all checks passed" : $"smoke: {fails} check(s) failed");
return fails == 0 ? 0 : 1;

/// <summary>A model stand-in: records the text it gets and thanks the first name token it sees.</summary>
sealed class Recorder(List<string> seen) : IChatClient
{
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default)
    {
        var text = string.Join("\n", messages.Select(m => m.Text));
        seen.Add(text);
        var tok = System.Text.RegularExpressions.Regex.Match(text, @"\[NAME_\d+\]").Value;
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, $"Thank you {tok}.")));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        yield return new ChatResponseUpdate(ChatRole.Assistant, (await GetResponseAsync(messages, options, ct)).Text);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}
