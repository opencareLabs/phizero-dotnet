using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Trace;
using PHIZero.Telemetry;

namespace PHIZero.Observability.Tests;

/// <summary>LangSmith and Langfuse have no official .NET SDK; both take OTLP. The supported .NET route is the
/// OpenTelemetry OTLP exporter with <see cref="PHIScrubProcessor"/> in front of it
/// (examples/dotnet-otlp-tracing). Here the exporter posts to a local fake OTLP endpoint and the bytes it
/// receives are leak-scanned.</summary>
public class OtlpTracingTests
{
    /// <summary>A local OTLP/HTTP endpoint that keeps every request body.</summary>
    sealed class FakeOtlp : IDisposable
    {
        readonly HttpListener _http = new();
        readonly List<byte[]> _bodies = [];
        public string Url { get; }

        public FakeOtlp()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            var port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            Url = $"http://localhost:{port}/";
            _http.Prefixes.Add(Url);
            _http.Start();
            _ = Task.Run(Loop);
        }

        async Task Loop()
        {
            while (_http.IsListening)
            {
                HttpListenerContext c;
                try { c = await _http.GetContextAsync(); } catch { return; }
                using var ms = new MemoryStream();
                await c.Request.InputStream.CopyToAsync(ms);
                lock (_bodies) _bodies.Add(ms.ToArray());
                c.Response.StatusCode = 200;
                c.Response.Close();
            }
        }

        // OTLP protobuf keeps strings as UTF-8 bytes, so the body read as text holds every exported value
        public string Text() { lock (_bodies) return string.Join("\n", _bodies.Select(b => Encoding.UTF8.GetString(b))); }

        public void Dispose() => _http.Close();
    }

    static string Export(PHIGuard? guard)
    {
        using var otlp = new FakeOtlp();
        var source = "phizero.obs." + Guid.NewGuid().ToString("N");
        var b = Sdk.CreateTracerProviderBuilder().AddSource(source);
        if (guard is not null) b.AddProcessor(new PHIScrubProcessor(guard));
        using (var tp = b.AddOtlpExporter(o =>
               {
                   o.Endpoint = new Uri(otlp.Url + "api/public/otel/v1/traces");  // the Langfuse OTLP path
                   o.Protocol = OtlpExportProtocol.HttpProtobuf;
                   o.ExportProcessorType = ExportProcessorType.Simple;
                   o.Headers = "x-api-key=test";
               }).Build())
        using (var src = new ActivitySource(source))
        {
            using (var a = src.StartActivity($"llm call for {Setup.Line}"))
            {
                a!.SetTag("gen_ai.prompt", Setup.Line);
                a.SetTag("langsmith.metadata.caller", "Marisol Quentaro");
                a.SetStatus(ActivityStatusCode.Error, $"tool failed for {Setup.Line}");
                a.AddEvent(new ActivityEvent("exception", tags: new ActivityTagsCollection { ["exception.message"] = Setup.Line }));
            }
            tp.ForceFlush(5000);
        }
        for (int i = 0; i < 50 && otlp.Text().Length == 0; i++) Thread.Sleep(100);
        return otlp.Text();
    }

    [Fact]
    public void WithoutTheProcessorTheOtlpExportLeaks()
    {
        var outp = Export(null);
        Assert.Equal(3, LeakScan.ScanText(outp, Setup.Secrets).Count);
    }

    [Fact]
    public void OtlpExportThroughPHIScrubProcessorHasNoPhi()
    {
        var outp = Export(Setup.SeededGuard());
        Assert.Contains("gen_ai.prompt", outp);
        Assert.Contains("[NAME]", outp);
        Assert.Empty(LeakScan.ScanText(outp, Setup.Secrets));
    }
}
