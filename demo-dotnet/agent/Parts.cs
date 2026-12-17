using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using OpenTelemetry;

namespace PHIZero.DemoAgent;

/// <summary>Egress recorder: every outbound connect this process makes (same JSONL and summary as demo/app/netguard.py in opencareLabs/phizero).</summary>
sealed class NetRecorder(string path)
{
    readonly HashSet<string> _names = (Environment.GetEnvironmentVariable("VG_INTERNAL_NAMES") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
    readonly (uint Net, uint Mask) _subnet = Subnet(Environment.GetEnvironmentVariable("VG_SUBNET") ?? "172.31.0.0/24");
    readonly Lock _lock = new();

    static (uint, uint) Subnet(string cidr)
    {
        var parts = cidr.Split('/');
        var ip = BitConverter.ToUInt32(IPAddress.Parse(parts[0]).GetAddressBytes().Reverse().ToArray());
        var mask = uint.MaxValue << (32 - int.Parse(parts[1]));
        return (ip & mask, mask);
    }

    string Classify(string host)
    {
        if (_names.Contains(host)) return "internal";
        if (!IPAddress.TryParse(host, out var ip)) return "name";
        if (IPAddress.IsLoopback(ip)) return "loopback";
        if (ip.AddressFamily != AddressFamily.InterNetwork) return "EXTERNAL";
        var v = BitConverter.ToUInt32(ip.GetAddressBytes().Reverse().ToArray());
        return (v & _subnet.Mask) == _subnet.Net ? "internal" : "EXTERNAL";
    }

    public void Record(string evt, string host, int port)
    {
        var rec = JsonSerializer.Serialize(new { t = Math.Round(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0, 3), @event = evt, host, port, @class = Classify(host) });
        lock (_lock) File.AppendAllText(path, rec + "\n");
    }

    public SocketsHttpHandler Handler(X509Certificate2 ca) => new()
    {
        ConnectCallback = async (ctx, ct) =>
        {
            Record("socket.connect", ctx.DnsEndPoint.Host, ctx.DnsEndPoint.Port);
            var s = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try { await s.ConnectAsync(ctx.DnsEndPoint, ct); return new NetworkStream(s, true); }
            catch { s.Dispose(); throw; }
        },
        SslOptions = new SslClientAuthenticationOptions
        {
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            RemoteCertificateValidationCallback = (_, cert, _, errors) =>
            {
                if (errors == SslPolicyErrors.None) return true;
                if (cert is null || (errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != 0) return false;
                using var chain = new X509Chain();
                chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
                chain.ChainPolicy.CustomTrustStore.Add(ca);
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                return chain.Build(X509CertificateLoader.LoadCertificate(cert.GetRawCertData()));
            },
        },
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
    };

    public JsonObject Summary()
    {
        var recs = File.Exists(path) ? File.ReadAllLines(path).Where(l => l.Length > 0).Select(l => JsonNode.Parse(l)!.AsObject()).ToList() : [];
        var by = new JsonObject();
        foreach (var g in recs.GroupBy(r => (string)r["class"]!)) by[g.Key] = g.Count();
        return new JsonObject
        {
            ["attempts"] = recs.Count, ["by_class"] = by,
            ["external"] = new JsonArray(recs.Where(r => (string)r["class"]! is "EXTERNAL" or "name").Select(r => (JsonNode)r.DeepClone()).ToArray()),
        };
    }
}

/// <summary>The "cloud" LLM vendor (demo/app/llm_stub.py in opencareLabs/phizero): POST {messages} -> {text}. Not allowed PHI.</summary>
sealed class VendorChatClient(HttpClient http, string url) : IChatClient
{
    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken ct = default)
    {
        var body = new { messages = messages.Select(m => new { role = m.Role.Value, content = m.Text }) };
        using var r = await http.PostAsJsonAsync(url, body, ct);
        r.EnsureSuccessStatusCode();
        var j = await r.Content.ReadFromJsonAsync<JsonObject>(ct);
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, (string)j!["text"]!));
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var r = await GetResponseAsync(messages, options, ct);
        yield return new ChatResponseUpdate(ChatRole.Assistant, r.Text);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}

/// <summary>One line per log record: to a file, or to stdout when path is null.</summary>
sealed class LineLoggerProvider(string? path) : ILoggerProvider
{
    readonly Lock _lock = new();
    public ILogger CreateLogger(string categoryName) => new L(this, categoryName);
    public void Dispose() { }

    void Write(string line)
    {
        lock (_lock)
            if (path is null) Console.Out.WriteLine(line);
            else File.AppendAllText(path, line + "\n");
    }

    sealed class L(LineLoggerProvider p, string cat) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;
        public void Log<TState>(LogLevel level, EventId e, TState state, Exception? ex, Func<TState, Exception?, string> f)
        {
            if (!IsEnabled(level)) return;
            var extra = state is IEnumerable<KeyValuePair<string, object?>> kv
                ? string.Join(" ", kv.Where(x => x.Key != "{OriginalFormat}").Select(x => $"{x.Key}={x.Value}")) : "";
            p.Write($"{DateTime.UtcNow:O} {level} {cat}: {f(state, ex)}{(ex is null ? "" : " " + ex)} | {extra}");
        }
    }
}

/// <summary>Writes each finished span as one JSON line (name, attributes, events, status).</summary>
sealed class JsonlSpanExporter(string path) : BaseExporter<Activity>
{
    public override ExportResult Export(in Batch<Activity> batch)
    {
        foreach (var a in batch)
        {
            var o = new JsonObject
            {
                ["name"] = a.DisplayName, ["trace_id"] = a.TraceId.ToString(), ["span_id"] = a.SpanId.ToString(),
                ["attributes"] = new JsonObject(a.TagObjects.Select(t => KeyValuePair.Create(t.Key, (JsonNode?)JsonValue.Create(t.Value?.ToString())))),
                ["events"] = new JsonArray(a.Events.Select(e => (JsonNode)new JsonObject
                {
                    ["name"] = e.Name,
                    ["attributes"] = new JsonObject(e.Tags.Select(t => KeyValuePair.Create(t.Key, (JsonNode?)JsonValue.Create(t.Value?.ToString())))),
                }).ToArray()),
                ["status"] = new JsonObject { ["code"] = a.Status.ToString(), ["description"] = a.StatusDescription },
            };
            File.AppendAllText(path, o.ToJsonString() + "\n");
        }
        return ExportResult.Success;
    }
}

static class Wav
{
    static (int Rate, int Channels, int Bits, byte[] Fmt, byte[] Data) Read(byte[] b)
    {
        int i = 12, rate = 0, ch = 0, bits = 0;
        byte[] fmt = [], data = [];
        while (i + 8 <= b.Length)
        {
            var id = System.Text.Encoding.ASCII.GetString(b, i, 4);
            int len = BitConverter.ToInt32(b, i + 4);
            len = len < 0 ? b.Length - i - 8 : Math.Min(len, b.Length - i - 8);  // streamed WAV: size 0xFFFFFFFF
            if (id == "fmt ")
            {
                fmt = b[(i + 8)..(i + 8 + len)];
                ch = BitConverter.ToInt16(b, i + 10);
                rate = BitConverter.ToInt32(b, i + 12);
                bits = BitConverter.ToInt16(b, i + 22);
            }
            else if (id == "data") data = b[(i + 8)..(i + 8 + len)];
            i += 8 + len + (len & 1);
        }
        return (rate, ch, bits, fmt, data);
    }

    /// <summary>WAV -> 16 kHz mono float32 (linear interpolation, as demo/app/audio16.py in opencareLabs/phizero).</summary>
    public static float[] To16kMono(byte[] wav)
    {
        var (rate, ch, bits, _, data) = Read(wav);
        if (bits != 16) throw new InvalidDataException("16-bit PCM WAV expected");
        int n = data.Length / 2 / ch;
        var x = new float[n];
        for (int k = 0; k < n; k++)
        {
            float s = 0;
            for (int c = 0; c < ch; c++) s += BitConverter.ToInt16(data, (k * ch + c) * 2) / 32768f;
            x[k] = s / ch;
        }
        if (rate == 16000) return x;
        int m = (int)((long)n * 16000 / rate);
        var y = new float[m];
        double step = rate / 16000.0;
        for (int k = 0; k < m; k++)
        {
            double t = k * step;
            int j = (int)t;
            double f = t - j;
            y[k] = j + 1 < n ? (float)(x[j] * (1 - f) + x[j + 1] * f) : x[Math.Min(j, n - 1)];
        }
        return y;
    }

    public static byte[] Join(List<byte[]> parts)
    {
        var reads = parts.Select(Read).ToList();
        var fmt = reads[0].Fmt;
        var data = reads.SelectMany(r => r.Data).ToArray();
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(4 + 8 + fmt.Length + 8 + data.Length); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(fmt.Length); w.Write(fmt);
        w.Write("data"u8); w.Write(data.Length); w.Write(data);
        return ms.ToArray();
    }
}
