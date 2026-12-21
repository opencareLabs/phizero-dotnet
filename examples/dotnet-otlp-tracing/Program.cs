// LLM traces to Langfuse or LangSmith from .NET, with no PHI in them.
//
// Neither tool has an official .NET SDK; both take OpenTelemetry (OTLP/HTTP). PHIScrubProcessor sits in front of
// the OTLP exporter and masks span names, tags, status text and event tags with the PHIZero detector and vault
// (tests/PHIZero.Observability.Tests/OtlpTracingTests.cs checks the bytes that leave).
//
//   Langfuse:  OTLP_ENDPOINT=https://cloud.langfuse.com/api/public/otel/v1/traces
//              OTLP_HEADERS="Authorization=Basic <base64 of public_key:secret_key>"
//   LangSmith: OTLP_ENDPOINT=https://api.smith.langchain.com/otel/v1/traces
//              OTLP_HEADERS="x-api-key=<key>,Langsmith-Project=<project>"
//
//   dotnet run --project examples/dotnet-otlp-tracing
// Uses a fake caller only. With no OTLP_ENDPOINT set, nothing is sent.
using System.Diagnostics;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Trace;
using PHIZero;
using PHIZero.Telemetry;

var endpoint = Environment.GetEnvironmentVariable("OTLP_ENDPOINT");
if (string.IsNullOrEmpty(endpoint))
{
    Console.WriteLine("Set OTLP_ENDPOINT and OTLP_HEADERS (see the top of Program.cs).");
    return 0;
}

var guard = new PHIGuard(Policy.Parse("engines: []"));
using var tracing = Sdk.CreateTracerProviderBuilder()
    .AddSource("clinic.agent")
    .AddProcessor(new PHIScrubProcessor(guard))  // before the exporter: it sees only scrubbed spans
    .AddOtlpExporter(o =>
    {
        o.Endpoint = new Uri(endpoint);
        o.Protocol = OtlpExportProtocol.HttpProtobuf;
        o.Headers = Environment.GetEnvironmentVariable("OTLP_HEADERS");
    })
    .Build();

var source = new ActivitySource("clinic.agent");
var s = guard.Session("demo-call");
s.NoteAgentTurn("Who am I speaking with?");
var heard = "Hi, this is Marisol Quentaro, my number is 555 210 4491.";  // a fake caller
using (var turn = source.StartActivity("llm.chat"))
{
    turn?.SetTag("gen_ai.prompt", heard);                 // what an app often traces by mistake: raw text
    turn?.SetTag("gen_ai.prompt.masked", s.Mask(heard));  // what the model saw: tokens
}
tracing.ForceFlush();
Console.WriteLine($"sent 1 span; trace ledger: {guard.Ledger.Count("trace", "scrubbed")} scrubbed");
return 0;
