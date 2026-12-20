using Microsoft.Extensions.Logging;
using PHIZero.Logging;

namespace PHIZero.Tests;

/// <summary>
/// v0.7: a number said in pieces over several phone turns (live Twilio call 3: "0 1 8." then "1.9.0H.").
/// Each piece is too short for the detector. After the agent asks for a number, an ID or a date, every run of
/// 3 or more digits in the caller's answer and in the turn after it is masked, for the model and for logs and
/// traces alike, and a piece the vault has learned stays masked in logs and traces later on.
/// </summary>
public class SplitNumberTests
{
    static readonly List<Secret> Mrn = [new("01815908", "MRN")];

    [Fact]
    public void PiecesAfterANumberAskAreMasked()
    {
        var s = TestPaths.Guard().Session("split-1");
        s.NoteAgentTurn("And your medical record number, please?");
        var first = s.Mask("0 1 8.");
        s.NoteAgentTurn("Thank you. Go on.");
        var second = s.Mask("one five nine, zero eight.");
        Assert.Contains("[", first);
        Assert.Contains("[", second);
        Assert.Empty(LeakScan.ScanText(first + "\n" + second, Mrn));
        Assert.DoesNotMatch(@"\d", Vault.Token.Replace(first + second, ""));
    }

    [Fact]
    public void LogsAndTracesGetTheMaskedPieces()
    {
        var guard = TestPaths.Guard();
        var s = guard.Session("split-2");
        var lines = new List<string>();
        using (var f = LoggerFactory.Create(b => b.AddPHIZeroScrub(guard, new ListLogger(lines))))
        {
            var log = f.CreateLogger("agent");
            s.NoteAgentTurn("And your medical record number, please?");
            log.LogInformation("heard: {Text}", "0 1 8.");  // logged before the model mask, as a harness does
            s.Mask("0 1 8.");
            s.NoteAgentTurn("Thank you. Go on.");
            log.LogInformation("heard: {Text}", "1 5 9 0 8.");
            s.Mask("1 5 9 0 8.");
            s.NoteAgentTurn("What is your home address?");
            s.NoteAgentTurn("Is there anything else I can help with?");
        }
        // traces are scrubbed when the span ends, often turns later: the learned pieces stay masked
        var late = guard.Scrub("stt.text=0 1 8. | stt.text=1 5 9 0 8.");
        var all = string.Join("\n", lines) + "\n" + late;
        Assert.DoesNotContain("0 1 8", all);
        Assert.DoesNotContain("1 5 9", all);
        Assert.Empty(LeakScan.ScanText(all, Mrn));
    }

    [Fact]
    public void AChainOfPiecesStaysMaskedWhileTheAgentTalksOfOtherThings()
    {
        var s = TestPaths.Guard().Session("split-4");
        s.NoteAgentTurn("And your medical record number, please?");
        var said = new List<string> { s.Mask("zero one eight.") };
        s.NoteAgentTurn("Thank you.");
        said.Add(s.Mask("one five nine."));
        s.NoteAgentTurn("What is the reason for the visit?");
        said.Add(s.Mask("zero eight, sorry, 9 0 8."));
        Assert.Empty(LeakScan.ScanText(string.Join("\n", said), [new("018159908", "MRN")]));
    }

    [Fact]
    public void TwoDigitTailIsMaskedInTheWindowOnly()
    {
        var s = TestPaths.Guard().Session("split-5");
        s.NoteAgentTurn("And your medical record number, please?");
        var a = s.Mask("zero one eight.");
        s.NoteAgentTurn("Thank you.");
        var b = s.Mask("one five nine.");
        s.NoteAgentTurn("Go on.");
        var c = s.Mask("zero eight.");
        Assert.Empty(LeakScan.ScanText(string.Join("\n", a, b, c), Mrn));  // leak check at 2 digits
        Assert.DoesNotContain("zero eight", c, StringComparison.OrdinalIgnoreCase);
        s.NoteAgentTurn("What is the reason for the visit?");
        s.Mask("A follow up for my blood pressure.");  // no digits: the window closes
        s.NoteAgentTurn("Anything else?");
        Assert.Equal("I take 20 milligrams", s.Mask("I take 20 milligrams"));
    }

    [Fact]
    public void NoNumberAskNoDigitMasking()
    {
        var s = TestPaths.Guard().Session("split-3");
        s.NoteAgentTurn("What is your home address?");
        s.NoteAgentTurn("Is there anything else?");
        Assert.Equal("I need 300 milligrams", s.Mask("I need 300 milligrams"));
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
}
