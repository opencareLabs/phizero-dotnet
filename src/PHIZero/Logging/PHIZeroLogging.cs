using Microsoft.Extensions.Compliance.Classification;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace PHIZero.Logging;

/// <summary>
/// Wraps any ILoggerProvider: the formatted message, every structured-state value and the exception
/// text are scrubbed by the guard before the inner logger sees them.
/// <code>
/// builder.Logging.ClearProviders();
/// builder.Logging.AddProvider(new PHIZeroLoggerProvider(new ConsoleLoggerProvider(...), guard));
/// </code>
/// </summary>
public sealed class PHIZeroLoggerProvider(ILoggerProvider inner, PHIGuard guard) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new ScrubLogger(inner.CreateLogger(categoryName), guard);
    public void Dispose() => inner.Dispose();

    sealed class ScrubLogger(ILogger inner, PHIGuard guard) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull =>
            inner.BeginScope(guard.Scrub(state.ToString() ?? ""));

        public bool IsEnabled(LogLevel logLevel) => inner.IsEnabled(logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!inner.IsEnabled(logLevel)) return;
            var msg = formatter(state, exception);
            if (exception is not null) msg += Environment.NewLine + exception;  // scrubbed with the message, not passed raw
            var props = new List<KeyValuePair<string, object?>>();
            if (state is IEnumerable<KeyValuePair<string, object?>> kvs)
                foreach (var (k, v) in kvs)
                    props.Add(new(k, k == "{OriginalFormat}" ? v : ScrubObj(k, v)));
            var clean = new ScrubbedState(guard.Scrub(msg), props);
            guard.Ledger.Add("log", "scrubbed");
            inner.Log(logLevel, eventId, clean, null, static (s, _) => s.Message);
        }

        // a number keeps its type unless the scrub finds PHI in it (a phone number logged as a long).
        // v0.8: a field named like a keypad entry or a secret (Digits, dtmf*, password) is replaced whole.
        object? ScrubObj(string key, object? v)
        {
            if (v is null || v is bool) return v;
            var s = Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture) ?? "";
            var c = guard.ScrubField(key, s);
            return (v.GetType().IsPrimitive || v is decimal) && c == s ? v : c;
        }
    }

    /// <summary>Message plus scrubbed structured values (what JSON console/OTLP log exporters print).</summary>
    public sealed class ScrubbedState(string message, IReadOnlyList<KeyValuePair<string, object?>> props) : IReadOnlyList<KeyValuePair<string, object?>>
    {
        public string Message { get; } = message;
        public int Count => props.Count;
        public KeyValuePair<string, object?> this[int index] => props[index];
        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => props.GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        public override string ToString() => Message;
    }
}

/// <summary>The PHI data class for Microsoft.Extensions.Compliance (mark log properties with [PHI]).</summary>
public static class PHIZeroTaxonomy
{
    public const string Name = "PHIZero";
    public static DataClassification Phi { get; } = new(Name, "PHI");
}

/// <summary>Marks a logged property or parameter as PHI, so the PHIZero redactor scrubs it.</summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
public sealed class PHIAttribute() : DataClassificationAttribute(PHIZeroTaxonomy.Phi);

/// <summary>
/// A Microsoft.Extensions.Compliance redactor that keeps the text and masks only the PHI in it
/// ("heard: [NAME], [DOB]"), using the guard's full check (known values, sound-alikes, detector).
/// </summary>
public sealed class PHIZeroRedactor(PHIGuard guard) : Redactor
{
    [ThreadStatic] static string? _lastIn, _lastOut;

    string Scrub(ReadOnlySpan<char> input)
    {
        if (_lastIn is not null && input.SequenceEqual(_lastIn)) return _lastOut!;
        var s = input.ToString();
        _lastOut = guard.Scrub(s);
        _lastIn = s;
        return _lastOut;
    }

    public override int GetRedactedLength(ReadOnlySpan<char> input) => Scrub(input).Length;

    public override int Redact(ReadOnlySpan<char> source, Span<char> destination)
    {
        var r = Scrub(source);
        r.AsSpan().CopyTo(destination);
        return r.Length;
    }
}

public static class PHIZeroLoggingExtensions
{
    /// <summary>Register the guard and the PHIZero redactor for the PHI data class
    /// (use with logging redaction: builder.Logging.EnableRedaction()).</summary>
    public static IServiceCollection AddPHIZeroRedaction(this IServiceCollection services, PHIGuard guard)
    {
        services.AddSingleton(guard);
        services.AddRedaction(b => b.SetRedactor<PHIZeroRedactor>(PHIZeroTaxonomy.Phi));
        return services;
    }

    /// <summary>Add <paramref name="inner"/> wrapped with the PHIZero scrub (add your sinks only this way).</summary>
    public static ILoggingBuilder AddPHIZeroScrub(this ILoggingBuilder builder, PHIGuard guard, ILoggerProvider inner)
    {
        builder.AddProvider(new PHIZeroLoggerProvider(inner, guard));
        return builder;
    }
}
