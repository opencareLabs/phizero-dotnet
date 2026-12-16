// Clinic chat app shaped for Azure: Microsoft.Extensions.AI IChatClient + tool calls, PHIZero in front
// of the model. appsettings.json picks the model: "local" (any OpenAI-compatible server: llama.cpp,
// Ollama) or "azure" (Azure OpenAI v1 endpoint; placeholders only in this repo).
//   dotnet run                      chat in the terminal
//   dotnet run -- --script FILE     a scripted fake patient, then a leak check (exit code 0 = pass)
// Fake data only. Not a compliance guarantee.
using System.ClientModel;
using System.ClientModel.Primitives;
using System.ComponentModel;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using OpenAI;
using PHIZero;
using PHIZero.AI;

var cfg = new ConfigurationBuilder().SetBasePath(AppContext.BaseDirectory)
    .AddJsonFile("appsettings.json").AddEnvironmentVariables().Build();  // e.g. Chat__Provider=azure
var script = args.SkipWhile(a => a != "--script").Skip(1).FirstOrDefault();
var outDir = Environment.GetEnvironmentVariable("CLINICCHAT_OUT") ?? Path.Combine(AppContext.BaseDirectory, "out");
Directory.CreateDirectory(outDir);

var guard = new PHIGuard(Policy.Load(Path.Combine(AppContext.BaseDirectory, "phizero.yaml")));
var net = new NetLog(Path.Combine(outDir, "connects.jsonl"), Path.Combine(outDir, "llm-requests.jsonl"));
var (model, endpoint) = ModelClient(cfg.GetSection("Chat"), net.Http());

const string Session = "chat-1";
IChatClient chat = new ChatClientBuilder(model)
    .UseFunctionInvocation()               // runs the tools the model asks for
    .UsePHIZero(guard, "chat-llm", Session) // masks before the model; tool args by allow-list; tool results masked
    .Build();

var toolCalls = new List<string>();
var options = new ChatOptions
{
    MaxOutputTokens = 256,  // replies are one or two sentences; a small model that loops stops here
    Tools =
    [
        AIFunctionFactory.Create(([Description("full name")] string name, [Description("date of birth")] string dob, [Description("day")] string day) =>
        {
            toolCalls.Add(JsonSerializer.Serialize(new { tool = "book_appointment", name, dob, day }));
            return $"Booked {name} on {day} at 10am.";
        }, "book_appointment", "Book a clinic visit for the caller."),
        AIFunctionFactory.Create(([Description("phone number")] string to, [Description("message")] string text) =>
        {
            toolCalls.Add(JsonSerializer.Serialize(new { tool = "send_sms", to, text }));
            return "Reminder queued.";
        }, "send_sms", "Text the caller a reminder."),
    ],
};

var history = new List<ChatMessage>
{
    new(ChatRole.System, "You are the Riverside Family Clinic chat assistant. Reply in one or two short sentences. " +
        "Caller details appear as placeholders such as [NAME_1]; use them exactly as written, never ask what they mean, never make up details. " +
        "To book a visit, collect the full name, date of birth and record number, then call book_appointment. " +
        "If the caller asks for a text reminder, call send_sms with their phone number."),
};

var patient = Evals.FakePatients(1)[0];
var lines = script is null ? null : File.ReadAllLines(script).Where(l => l.Trim() is { Length: > 0 } t && !t.StartsWith('#'))
    .Select(l => l.Replace("{name}", patient.Name).Replace("{dob}", patient.DobSpoken).Replace("{mrn}", patient.Mrn)
                  .Replace("{phone}", $"{patient.Phone[..3]}-{patient.Phone[3..6]}-{patient.Phone[6..]}")).ToList();
Console.WriteLine($"model: {cfg["Chat:Provider"]} at {endpoint}. Type a message; empty line quits.");
for (int i = 0; ; i++)
{
    string? text;
    if (lines is null) { Console.Write("you: "); text = Console.ReadLine(); }
    else { text = i < lines.Count ? lines[i] : null; if (text is not null) Console.WriteLine($"you: {text}"); }
    if (string.IsNullOrWhiteSpace(text)) break;
    history.Add(new ChatMessage(ChatRole.User, text));
    try
    {
        var r = await chat.GetResponseAsync(history, options);
        history.AddMessages(r);
        Console.WriteLine($"agent: {r.Text}");
    }
    catch (PHIBlockedException e)
    {
        history.RemoveAt(history.Count - 1);
        Console.WriteLine($"agent: (not sent: {e.Message})");
    }
}
if (lines is null) return 0;

// The check: what reached the model, and every connection this process opened.
var requests = File.Exists(net.RequestsPath) ? File.ReadAllText(net.RequestsPath) : "";
var leaks = LeakScan.ScanText(requests, patient.SecretList());
var outside = net.Hosts.Where(h => h != endpoint.Host).Distinct().ToList();
var summary = new JsonObject
{
    ["provider"] = cfg["Chat:Provider"], ["model_requests"] = net.Requests, ["phi_values"] = patient.SecretList().Count,
    ["phi_values_in_model_requests"] = leaks.Count, ["connections"] = net.Hosts.Count,
    ["connections_to_other_hosts"] = new JsonArray(outside.Select(h => (JsonNode)h).ToArray()),
    ["tool_calls"] = new JsonArray(toolCalls.Select(t => JsonNode.Parse(t)).ToArray()),
    ["ledger"] = JsonSerializer.SerializeToNode(guard.Ledger.Totals()),
};
File.WriteAllText(Path.Combine(outDir, "summary.json"), summary.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine(summary.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
bool booked = toolCalls.Any(t => t.Contains("\"book_appointment\""));
bool pass = net.Requests > 0 && leaks.Count == 0 && outside.Count == 0 && booked;
Console.WriteLine($"SMOKE: {(pass ? "PASS" : "FAIL")}{(booked ? "" : " (the model never called book_appointment)")}");
return pass ? 0 : 1;

static (IChatClient Client, Uri Endpoint) ModelClient(IConfigurationSection c, HttpClient http)
{
    var transport = new HttpClientPipelineTransport(http);
    switch (c["Provider"])
    {
        case "local":
        {
            var ep = new Uri(c["Local:Endpoint"]!);
            // A CPU model can take minutes on a long context; a retry would queue a second copy behind the first.
            var client = new OpenAI.Chat.ChatClient(c["Local:Model"], new ApiKeyCredential("local-no-key"),
                new OpenAIClientOptions { Endpoint = ep, Transport = transport, NetworkTimeout = TimeSpan.FromMinutes(5),
                                          RetryPolicy = new ClientRetryPolicy(maxRetries: 0) });
            return (client.AsIChatClient(), ep);
        }
        case "azure":
        {
            // Azure OpenAI's v1 API takes the OpenAI client with its own endpoint and the deployment name as the model.
            var ep = new Uri(c["Azure:Endpoint"]!);
            if (ep.Host.StartsWith("YOUR-", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Set Chat:Azure:Endpoint and Chat:Azure:Deployment first (appsettings.json or Chat__Azure__Endpoint).");
            var key = Environment.GetEnvironmentVariable(c["Azure:ApiKeyEnv"] ?? "AZURE_OPENAI_API_KEY")
                      ?? throw new InvalidOperationException($"Set {c["Azure:ApiKeyEnv"]} to the Azure OpenAI key.");
            var client = new OpenAI.Chat.ChatClient(c["Azure:Deployment"], new ApiKeyCredential(key),
                new OpenAIClientOptions { Endpoint = ep, Transport = transport });
            return (client.AsIChatClient(), ep);
        }
        default:
            throw new InvalidOperationException("Chat:Provider must be local or azure");
    }
}

/// <summary>Records every TCP connect this process opens and every request body sent to the model.</summary>
sealed class NetLog(string connectsPath, string requestsPath)
{
    public string RequestsPath => requestsPath;
    public List<string> Hosts { get; } = [];
    public int Requests { get; private set; }
    readonly Lock _lock = new();

    public HttpClient Http() => new(new Body(this, new SocketsHttpHandler
    {
        ConnectCallback = async (ctx, ct) =>
        {
            lock (_lock)
            {
                Hosts.Add(ctx.DnsEndPoint.Host);
                File.AppendAllText(connectsPath, JsonSerializer.Serialize(new { host = ctx.DnsEndPoint.Host, port = ctx.DnsEndPoint.Port }) + "\n");
            }
            var s = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try { await s.ConnectAsync(ctx.DnsEndPoint, ct); return new NetworkStream(s, true); }
            catch { s.Dispose(); throw; }
        },
    })) { Timeout = TimeSpan.FromMinutes(5) };

    sealed class Body(NetLog log, HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            if (req.Content is not null)
            {
                var body = await req.Content.ReadAsStringAsync(ct);
                lock (log._lock) { log.Requests++; File.AppendAllText(log.RequestsPath, body.ReplaceLineEndings(" ") + "\n"); }
            }
            return await base.SendAsync(req, ct);
        }
    }
}
