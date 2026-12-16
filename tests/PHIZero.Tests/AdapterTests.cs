using System.Diagnostics;
using System.Runtime.CompilerServices;
using Azure.Health.Deidentification;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using OpenTelemetry;
using OpenTelemetry.Trace;
using PHIZero.AI;
using PHIZero.Azure;
using PHIZero.Detection;
using PHIZero.Logging;
using PHIZero.Telemetry;
using SkChat = Microsoft.SemanticKernel.ChatMessageContent;
using FunctionCallContent = Microsoft.Extensions.AI.FunctionCallContent;
using FunctionResultContent = Microsoft.Extensions.AI.FunctionResultContent;
using TextContent = Microsoft.Extensions.AI.TextContent;

namespace PHIZero.Tests;

/// <summary>A model stand-in that records what it received and answers with a fixed text.</summary>
sealed class FakeModel(Func<IList<ChatMessage>, ChatResponse> answer) : IChatClient
{
    public List<List<ChatMessage>> Seen { get; } = [];

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default)
    {
        var l = messages.ToList();
        Seen.Add(l);
        return Task.FromResult(answer(l));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var r = await GetResponseAsync(messages, options, ct);
        var t = r.Text;
        for (int i = 0; i < t.Length; i += 7) yield return new ChatResponseUpdate(ChatRole.Assistant, t.Substring(i, Math.Min(7, t.Length - i)));
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}

public class AdapterTests
{
    static string All(List<ChatMessage> ms) => string.Join("\n", ms.Select(m => m.Text));

    [Fact]
    public async Task ChatClientMasksBeforeAndRestoresAfter()
    {
        var guard = TestPaths.Guard();
        var model = new FakeModel(ms => new ChatResponse(new ChatMessage(ChatRole.Assistant,
            ms.Count > 2 ? "Thank you [NAME_1]. Can you confirm your date of birth?" : "Can I have your full name?")));
        var client = new ChatClientBuilder(model).UsePHIZero(guard, "cloud-llm", "call-1").Build();
        var history = new List<ChatMessage> { new(ChatRole.System, "You are the clinic agent."), new(ChatRole.User, "Hi, I would like to book.") };
        var r1 = await client.GetResponseAsync(history);
        history.Add(r1.Messages[0]);
        history.Add(new ChatMessage(ChatRole.User, "My name is Marisol Quentaro."));
        var r2 = await client.GetResponseAsync(history);
        Assert.DoesNotContain("Marisol", All(model.Seen[^1]));
        Assert.Contains("[NAME_1]", All(model.Seen[^1]));
        Assert.Equal("Thank you Marisol Quentaro. Can you confirm your date of birth?", r2.Text);
        Assert.Equal("Thank you [NAME_1]. Can you confirm your date of birth?", r2.AdditionalProperties![PHIZeroChatClient.MaskedTextKey]);
        // the restored reply goes back in the history; the next call masks it again
        history.Add(r2.Messages[0]);
        history.Add(new ChatMessage(ChatRole.User, "It's March seventh, nineteen sixty."));
        await client.GetResponseAsync(history);
        var sent = All(model.Seen[^1]);
        Assert.DoesNotContain("Marisol", sent);
        Assert.DoesNotContain("nineteen sixty", sent);
        Assert.Contains("[DOB_1]", sent);
    }

    [Fact]
    public async Task ChatClientStreamsWholeTokensOnly()
    {
        var guard = TestPaths.Guard();
        guard.Session("call-2").Remember("PHONE", "5552104491");
        var model = new FakeModel(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "We will call [PHONE_1] if anything changes. Goodbye.")));
        var client = new ChatClientBuilder(model).UsePHIZero(guard, "cloud-llm", "call-2").Build();
        var parts = new List<string>();
        await foreach (var u in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.User, "ok")])) parts.Add(u.Text);
        Assert.Equal("We will call 5552104491 if anything changes. Goodbye.", string.Concat(parts));
        Assert.DoesNotContain(parts, p => p.Contains('[') || p.Contains(']'));
    }

    [Fact]
    public async Task ChatClientRestoresToolArgsByAllowListAndMasksResults()
    {
        var guard = TestPaths.Guard();
        var s = guard.Session("call-3");
        s.Remember("NAME", "Marisol Quentaro");
        s.Remember("PHONE", "5552104491");
        var model = new FakeModel(ms => ms.Any(m => m.Contents.OfType<FunctionResultContent>().Any())
            ? new ChatResponse(new ChatMessage(ChatRole.Assistant, "Done."))
            : new ChatResponse(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("c1", "book_appointment",
                new Dictionary<string, object?> { ["name"] = "[NAME_1]", ["phone"] = "[PHONE_1]" })])));
        var client = new ChatClientBuilder(model).UsePHIZero(guard, "cloud-llm", "call-3").Build();
        var r = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "Book me in.")]);
        var call = r.Messages[0].Contents.OfType<FunctionCallContent>().Single();
        Assert.Equal("Marisol Quentaro", call.Arguments!["name"]);
        Assert.Equal("[PHONE_1]", call.Arguments["phone"]);
        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "Book me in."), r.Messages[0],
            new ChatMessage(ChatRole.Tool, [new FunctionResultContent("c1", "Booked Marisol Quentaro on Tuesday at 10am.")])]);
        var sent = model.Seen[^1];
        Assert.DoesNotContain("Marisol", string.Join(" ", sent.SelectMany(m => m.Contents).Select(c => c switch
        {
            FunctionResultContent f => f.Result?.ToString(), FunctionCallContent f => string.Join(" ", f.Arguments!.Values), _ => (c as TextContent)?.Text,
        })));
    }

    [Fact]
    public async Task ChatClientMasksSystemAndUserText()
    {
        var guard = TestPaths.Guard();
        var model = new FakeModel(_ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "ok")));
        var client = new ChatClientBuilder(model).UsePHIZero(guard, "cloud-llm", "call-4").Build();
        await client.GetResponseAsync([new ChatMessage(ChatRole.System, "Caller on file: Marisol Quentaro."),
                                       new ChatMessage(ChatRole.User, "Call me back on 555-210-4491 please.")]);
        var sent = All(model.Seen[^1]);
        Assert.DoesNotContain("4491", sent);
        Assert.DoesNotContain("Quentaro", sent);
        Assert.Equal(1, guard.Ledger.Count("llm", "allowed"));
    }

    sealed class EchoChat : IChatCompletionService
    {
        public string? LastPrompt;
        public IReadOnlyDictionary<string, object?> Attributes { get; } = new Dictionary<string, object?>();

        public Task<IReadOnlyList<SkChat>> GetChatMessageContentsAsync(ChatHistory chatHistory, PromptExecutionSettings? executionSettings = null,
            Kernel? kernel = null, CancellationToken cancellationToken = default)
        {
            LastPrompt = string.Join("\n", chatHistory.Select(m => m.Content));
            var tok = System.Text.RegularExpressions.Regex.Match(LastPrompt, @"\[NAME_\d+\]").Value;
            return Task.FromResult<IReadOnlyList<SkChat>>([new SkChat(AuthorRole.Assistant, $"Thank you {tok}.")]);
        }

        public IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(ChatHistory chatHistory,
            PromptExecutionSettings? executionSettings = null, Kernel? kernel = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task SemanticKernelFiltersMaskPromptsAndTools()
    {
        var guard = TestPaths.Guard();
        var echo = new EchoChat();
        var b = Kernel.CreateBuilder();
        b.Services.AddSingleton<IChatCompletionService>(echo);
        var kernel = b.Build();
        kernel.UsePHIZero(guard, "cloud-llm");
        var args = new KernelArguments { ["input"] = "Hi, this is Marisol Quentaro.", [PHIZeroKernelFilter.SessionKey] = "sk-1" };
        var res = await kernel.InvokePromptAsync("Caller said: {{$input}}", args);
        Assert.DoesNotContain("Marisol", echo.LastPrompt);
        Assert.Contains("[NAME_1]", echo.LastPrompt);
        Assert.Equal("Thank you Marisol Quentaro.", res.GetValue<string>());

        string? seen = null;
        var fn = kernel.CreateFunctionFromMethod((string name, string phone) => { seen = $"{name}|{phone}"; return $"Booked {name} on Tuesday."; }, "book_appointment");
        guard.Session("sk-1").Remember("PHONE", "5552104491");
        var r = await kernel.InvokeAsync(fn, new KernelArguments { ["name"] = "[NAME_1]", ["phone"] = "[PHONE_1]", [PHIZeroKernelFilter.SessionKey] = "sk-1" });
        Assert.Equal("Marisol Quentaro|[PHONE_1]", seen);
        Assert.Equal("Booked [NAME_1] on Tuesday.", r.GetValue<object>());
        var sms = kernel.CreateFunctionFromMethod((string to) => "sent", "send_sms");
        await Assert.ThrowsAsync<PHIBlockedException>(() => kernel.InvokeAsync(sms, new KernelArguments { ["to"] = "555 210 4491", [PHIZeroKernelFilter.SessionKey] = "sk-1" }));
    }

    sealed class ListLogger(List<string> lines) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel l, EventId e, TState state, Exception? ex, Func<TState, Exception?, string> f)
        {
            lines.Add(f(state, ex));
            if (state is IEnumerable<KeyValuePair<string, object?>> kv)
                lines.AddRange(kv.Where(p => p.Key != "{OriginalFormat}").Select(p => $"{p.Key}={p.Value}"));
        }
    }

    [Fact]
    public void LoggerProviderScrubsMessagesValuesAndExceptions()
    {
        var guard = TestPaths.Guard();
        var s = guard.Session("log-1");
        s.Mask("Il-Sabot, Duvernoy.", "Welcome. What is your full name?");
        var lines = new List<string>();
        using var f = LoggerFactory.Create(b => b.AddPHIZeroScrub(guard, new ListLogger(lines)));
        var log = f.CreateLogger("agent");
        log.LogInformation("call {Call} heard: {Heard}", "intake-p2-t0-1765723499999", "Il-Sabot called about Il- Adouvernuy.");
        log.LogError(new InvalidOperationException("no record for Marisol Quentaro"), "lookup failed");
        log.LogInformation("callback {Phone}", 5552104491L);
        var text = string.Join("\n", lines);
        Assert.Empty(LeakScan.ScanText(text, [new("Ilsabet", "NAME"), new("Duvernoy", "NAME"), new("Marisol", "NAME"), new("5552104491", "PHONE")]));
        Assert.Contains("intake-p2-t0-1765723499999", text);  // the call id is kept
        Assert.True(guard.Ledger.Count("log", "scrubbed") >= 3);
    }

    [Fact]
    public void ComplianceRedactorMasksOnlyThePhi()
    {
        var guard = TestPaths.Guard();
        var sp = new ServiceCollection().AddPHIZeroRedaction(guard).BuildServiceProvider();
        var redactor = sp.GetRequiredService<IRedactorProvider>().GetRedactor(PHIZeroTaxonomy.Phi);
        Assert.IsType<PHIZeroRedactor>(redactor);
        var outp = redactor.Redact("heard: Hi, this is Marisol Quentaro, call me on 555-210-4491");
        Assert.DoesNotContain("Marisol", outp);
        Assert.DoesNotContain("4491", outp);
        Assert.StartsWith("heard: Hi, this is [NAME]", outp);
    }

    [Fact]
    public void OtelProcessorScrubsSpansBeforeExport()
    {
        var guard = TestPaths.Guard();
        var exported = new List<Activity>();
        var src = new ActivitySource("phz-test");
        using (var tp = Sdk.CreateTracerProviderBuilder().AddSource("phz-test").SetSampler(new AlwaysOnSampler())
                   .AddProcessor(new PHIScrubProcessor(guard)).AddInMemoryExporter(exported).Build())
        {
            using var a = src.StartActivity("turn Marisol Quentaro")!;
            a.SetTag("stt.text", "Hi, this is Marisol Quentaro, 555-210-4491.");
            a.SetTag("turn", 3);
            a.AddEvent(new ActivityEvent("heard", tags: new ActivityTagsCollection { ["text"] = "Caller: Marisol Quentaro" }));
            a.SetStatus(ActivityStatusCode.Error, "no record for Marisol Quentaro");
        }
        var span = Assert.Single(exported);
        var all = span.DisplayName + " " + string.Join(" ", span.TagObjects.Select(t => t.Value)) + " " + span.StatusDescription + " "
                  + string.Join(" ", span.Events.SelectMany(e => e.Tags).Select(t => t.Value));
        Assert.True(LeakScan.ScanText(all, [new("Marisol", "NAME"), new("5552104491", "PHONE")]).Count == 0, all + " | " + span.Events.First().Tags.GetType().FullName);
        Assert.Equal(3, span.GetTagItem("turn"));
    }

    [Fact]
    public void AzureDeidFinderIsAnExtraFinder()
    {
        var calls = 0;
        var finder = new AzureDeidFinder(text =>
        {
            calls++;
            int i = text.IndexOf("Q-77", StringComparison.Ordinal);
            return i < 0 ? [] : [HealthDeidentificationModelFactory.PhiEntity(PhiCategory.MedicalRecord,
                HealthDeidentificationModelFactory.StringIndex(i, i, i), HealthDeidentificationModelFactory.StringIndex(4, 4, 4), "Q-77", 0.9)];
        });
        var det = new Detector(null, TestPaths.NerDir, [finder]);
        var s = new PHIGuard(TestPaths.TestPolicy(), det).Session("az");
        Assert.Equal("Chart [MRN_1] is open.", s.Mask("Chart Q-77 is open.", ""));
        Assert.True(calls > 0);
        Assert.DoesNotContain(TestPaths.Detector.Finders, f => f is AzureDeidFinder);  // off by default
        Assert.Equal("PERSON", AzureDeidFinder.EntityOf(PhiCategory.Patient));
    }

    [Fact]
    public async Task AzureSpeechRoutingAndAudioLoggingCheck()
    {
        var pol = TestPaths.TestPolicy();
        pol.Engines.Add(new Engine { Name = "azure-tts", Kind = "tts", Endpoint = "wss://eastus.tts.speech.microsoft.com/cognitiveservices/websocket/v1", Vendor = "azure_speech" });
        pol.Engines.Add(new Engine { Name = "azure-stt", Kind = "stt", PhiAllowed = true, Endpoint = "wss://eastus.stt.speech.microsoft.com/speech/recognition", Vendor = "azure_speech",
                                     Settings = new() { ["baa_or_dpa"] = "true", ["batch_output_storage"] = "customer" } });
        var guard = new PHIGuard(pol, TestPaths.Detector);
        guard.Session("sp").Remember("NAME", "Marisol Quentaro");
        var spoken = new List<(string Engine, string Text)>();
        var tts = new PHIZeroSpeechSynthesizer(guard, "azure-tts",
            (t, _) => { spoken.Add(("azure", t)); return Task.FromResult(new byte[1]); },
            (t, _) => { spoken.Add(("local", t)); return Task.FromResult(new byte[2]); });
        await tts.SpeakAsync("sp", "Thank you [NAME_1].");
        await tts.SpeakAsync("sp", "Your visit is booked.");
        Assert.Equal([("local", "Thank you Marisol Quentaro."), ("azure", "Your visit is booked.")], spoken);
        Assert.Equal("azure-stt", AzureSpeech.Require(pol, "azure-stt", "stt", AzureSpeech.SettingsOf(_ => "false")).Name);
        Assert.Throws<PHIBlockedException>(() => AzureSpeech.Require(pol, "azure-stt", "stt", AzureSpeech.SettingsOf(_ => "true")));
        try
        {
            // the real SDK object (no network: nothing is sent until a recognizer starts)
            var cfg = Microsoft.CognitiveServices.Speech.SpeechConfig.FromSubscription("fake-key-for-test", "eastus");
            AzureSpeech.Require(pol, "azure-stt", "stt", cfg);
            cfg.EnableAudioLogging();
            Assert.Throws<PHIBlockedException>(() => AzureSpeech.Require(pol, "azure-stt", "stt", cfg));
        }
        catch (Exception e) when (e is DllNotFoundException or TypeInitializationException or ApplicationException)
        {
            // the Speech SDK native library is not loadable on this machine; the checks above used the same code path
        }
    }
}
