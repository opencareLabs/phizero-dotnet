using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using PHIZero.AI;

namespace PHIZero.Tests;

/// <summary>
/// A multi-turn Semantic Kernel chat prompt (system + history as &lt;message&gt; tags), the shape an SK
/// app uses with a real model. The model is a FakeModel behind SK's IChatClient bridge, so the test
/// sees exactly what would reach the vendor.
/// </summary>
public class SemanticKernelChatTests
{
    static (Kernel Kernel, FakeModel Model) Build(PHIGuard guard, Func<IList<ChatMessage>, string> reply)
    {
        var model = new FakeModel(ms => new ChatResponse(new ChatMessage(ChatRole.Assistant, reply(ms))));
        var b = Kernel.CreateBuilder();
        b.Services.AddSingleton<IChatCompletionService>(model.AsChatCompletionService());
        var kernel = b.Build();
        kernel.UsePHIZero(guard, "cloud-llm");
        return (kernel, model);
    }

    /// <summary>One turn: render the whole history as a chat prompt, values passed as (encoded) variables.</summary>
    static async Task<string> Turn(Kernel kernel, string session, List<(string Role, string Text)> history)
    {
        var t = new StringBuilder("<message role=\"system\">{{$system}}</message>\n");
        var args = new KernelArguments { ["system"] = "You are the Riverside Family Clinic phone agent.", [PHIZeroKernelFilter.SessionKey] = session };
        for (int i = 0; i < history.Count; i++)
        {
            t.Append($"<message role=\"{history[i].Role}\">{{{{$m{i}}}}}</message>\n");
            args[$"m{i}"] = history[i].Text;
        }
        var r = await kernel.InvokePromptAsync(t.ToString(), args);
        var said = r.GetValue<string>()!;
        history.Add(("assistant", said));
        return said;
    }

    static string Sent(FakeModel m) => string.Join("\n", m.Seen[^1].Select(x => x.Text));

    [Fact]
    public async Task ChatPromptSplitsIntoMessagesAndMasksEach()
    {
        var guard = TestPaths.Guard();
        var (kernel, model) = Build(guard, _ => "Thank you. Can I have your full name?");
        var h = new List<(string, string)> { ("user", "Hi, I'd like to book a visit.") };
        await Turn(kernel, "sk-chat-1", h);
        h.Add(("user", "My name is Marisol Quentaro."));
        await Turn(kernel, "sk-chat-1", h);
        var last = model.Seen[^1];
        Assert.Equal([ChatRole.System, ChatRole.User, ChatRole.Assistant, ChatRole.User], last.Select(x => x.Role));
        Assert.DoesNotContain("Marisol", Sent(model));
        Assert.Contains("[NAME_1]", Sent(model));
        Assert.Contains("I'd like to book", Sent(model));  // HTML-encoded apostrophe decoded, not mangled
    }

    [Fact]
    public async Task SpokenNumberAfterTheQuestionIsMaskedInAChatPrompt()
    {
        var guard = TestPaths.Guard();
        var (kernel, model) = Build(guard, ms => ms.Count(x => x.Role == ChatRole.User) switch
        {
            1 => "Sure. And your medical record number, please?",
            2 => "What is the best number to call you back on?",
            _ => "You are booked for Tuesday at ten AM. Goodbye.",
        });
        var h = new List<(string, string)> { ("user", "Hi, I would like to book an appointment.") };
        await Turn(kernel, "sk-chat-2", h);
        h.Add(("user", "Four four seven, two nine one, eight three."));
        await Turn(kernel, "sk-chat-2", h);
        Assert.DoesNotContain("four four seven", Sent(model), StringComparison.OrdinalIgnoreCase);
        Assert.True(Sent(model).Contains("[MRN_1]"), Sent(model));
        h.Add(("user", "Five five five, two one zero, four four nine one."));
        await Turn(kernel, "sk-chat-2", h);
        Assert.DoesNotContain("four four nine one", Sent(model), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("four four seven", Sent(model), StringComparison.OrdinalIgnoreCase);
        Assert.True(Sent(model).Contains("[PHONE_1]"), Sent(model));
    }

    [Fact]
    public async Task ModelReplyWithTokensComesBackRestored()
    {
        var guard = TestPaths.Guard();
        var (kernel, model) = Build(guard, ms => ms.Count(x => x.Role == ChatRole.User) == 1
            ? "Who am I speaking with?"
            : "Thank you [NAME_1]. What is your date of birth?");
        var h = new List<(string, string)> { ("user", "Hello, I need a refill.") };
        await Turn(kernel, "sk-chat-3", h);
        h.Add(("user", "This is Marisol Quentaro."));
        var said = await Turn(kernel, "sk-chat-3", h);
        Assert.Equal("Thank you Marisol Quentaro. What is your date of birth?", said);
        h.Add(("user", "March seventh, nineteen sixty."));
        await Turn(kernel, "sk-chat-3", h);
        Assert.DoesNotContain("Marisol", Sent(model));  // the restored reply is masked again in the history
        Assert.DoesNotContain("nineteen sixty", Sent(model));
    }

    [Fact]
    public async Task NameWithApostropheIsMaskedInAChatPrompt()
    {
        var guard = TestPaths.Guard();
        var (kernel, model) = Build(guard, _ => "Who am I speaking with?");
        var h = new List<(string, string)> { ("user", "Hi.") };
        await Turn(kernel, "sk-chat-4", h);
        h.Add(("user", "This is Siobhan O'Callaghan."));
        await Turn(kernel, "sk-chat-4", h);
        Assert.DoesNotContain("Callaghan", Sent(model));
        Assert.DoesNotContain("&#", Sent(model));
    }

    [Fact]
    public async Task PlainPromptWithApostropheNameIsMasked()
    {
        var guard = TestPaths.Guard();
        var (kernel, model) = Build(guard, _ => "ok");
        await kernel.InvokePromptAsync("Caller said: {{$input}}",
            new KernelArguments { ["input"] = "This is Siobhan O'Callaghan.", [PHIZeroKernelFilter.SessionKey] = "sk-chat-5" });
        Assert.DoesNotContain("Callaghan", Sent(model));
    }
}
