namespace LMLocal.Tests.E2E.AppTests;

/// <summary>
/// Opening or closing a solution starts a new conversation: the chat is cleared without the confirm dialog,
/// a running answer is stopped first, and an opened solution gets its last conversation back.
/// </summary>
[TestFixture]
public class SolutionChangedTests : AppTestBase
{
    private async Task StartWithRestoredSessionAsync()
    {
        await GotoWithMockAsync("webview-mock-solution-changed.js");
        await Expect(Page.Locator("#conn-status")).ToHaveTextAsync("Connected", new() { Timeout = 3000 });
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("restored response", new() { Timeout = 3000 });
    }

    private async Task EmitSolutionChangedAsync(bool opened)
    {
        await Page.EvaluateAsync($"window.__emitBridgeMessage({{ Type: 'SolutionChanged', Opened: {(opened ? "true" : "false")} }})");
    }

    [Test]
    [Category("SolutionChanged")]
    public async Task SolutionClosed_ClearsTheChatWithoutAsking_AndRestoresNothing()
    {
        await StartWithRestoredSessionAsync();

        await EmitSolutionChangedAsync(opened: false);

        await Expect(Page.Locator("#chat-container > *")).ToHaveCountAsync(0, new() { Timeout = 3000 });
        await Expect(Page.Locator("#confirm-dialog")).ToBeHiddenAsync();
        Assert.That(await Page.EvaluateAsync<string>("window.__resetAction"), Is.EqualTo("none"));

        await Task.Delay(300);
        Assert.That(await Page.EvaluateAsync<int>("window.__lastSessionCalls"), Is.EqualTo(1),
            "only the startup restore asked for the last session");
    }

    [Test]
    [Category("SolutionChanged")]
    public async Task SolutionOpened_ClearsTheChat_AndRestoresTheLastSessionOfThatSolution()
    {
        await StartWithRestoredSessionAsync();

        await EmitSolutionChangedAsync(opened: true);

        await Page.WaitForFunctionAsync("() => window.__lastSessionCalls === 2", null, new() { Timeout = 3000 });
        await Expect(Page.Locator("#chat-container > *")).ToHaveCountAsync(2, new() { Timeout = 3000 });
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("restored prompt");
        await Expect(Page.Locator("#confirm-dialog")).ToBeHiddenAsync();
        Assert.That(await Page.EvaluateAsync<string>("window.__resetAction"), Is.EqualTo("none"));
    }

    [Test]
    [Category("SolutionChanged")]
    public async Task SolutionOpened_WhenTheHostKeepsTheHistory_ShowsTheError_AndRestoresNothing()
    {
        await StartWithRestoredSessionAsync();
        await Page.EvaluateAsync("window.__resetResult = false");

        await EmitSolutionChangedAsync(opened: true);

        await Expect(Page.Locator("#status-text")).ToHaveTextAsync("Error", new() { Timeout = 3000 });

        await Task.Delay(300);
        Assert.That(await Page.EvaluateAsync<int>("window.__lastSessionCalls"), Is.EqualTo(1),
            "the host still holds the old conversation, so the new one must not be drawn over it");
    }

    [Test]
    [Category("SolutionChanged")]
    public async Task SolutionChangedDuringAnAnswer_StopsItBeforeClearing()
    {
        await StartWithRestoredSessionAsync();

        await Page.Locator("#userInput").FillAsync("Hello");
        await Page.Locator("#mainBtn").ClickAsync();
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("still answering", new() { Timeout = 3000 });

        await EmitSolutionChangedAsync(opened: true);

        await Page.WaitForFunctionAsync("() => window.__stopCalls === 1", null, new() { Timeout = 3000 });
        await Page.WaitForFunctionAsync("() => window.__lastSessionCalls === 2", null, new() { Timeout = 5000 });
        await Expect(Page.Locator("#chat-container > *")).ToHaveCountAsync(2, new() { Timeout = 3000 });
        await Expect(Page.Locator("#chat-container")).Not.ToContainTextAsync("still answering");
        Assert.That(await Page.EvaluateAsync<string>("window.__resetAction"), Is.EqualTo("none"));
    }
}
