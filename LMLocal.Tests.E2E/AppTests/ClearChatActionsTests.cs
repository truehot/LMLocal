namespace LMLocal.Tests.E2E.AppTests;

[TestFixture]
public class ClearChatActionsTests : AppTestBase
{
    private async Task SendMessageAndWaitIdleAsync()
    {
        await Page.Locator("#userInput").FillAsync("Hello");
        await Page.Locator("#mainBtn").ClickAsync();

        await Expect(Page.Locator(".ai-response-container"))
            .ToBeVisibleAsync(new() { Timeout = 5000 });
        await Page.WaitForFunctionAsync(
            "() => !document.querySelector('.ai-response-container')?.classList.contains('is-generating')");
        await Page.WaitForFunctionAsync(
            "() => document.querySelector('#mainBtn')?.textContent.trim() === 'Send'");
        await Task.Delay(300);
    }

    private async Task OpenClearDialogAsync()
    {
        await Page.Locator("#clear-chat-btn").ClickAsync();
        await Expect(Page.Locator("#confirm-dialog")).ToBeVisibleAsync(new() { Timeout = 3000 });
    }

    private async Task ConfirmClearAsync(string radioId)
    {
        await Page.Locator(radioId).CheckAsync();
        await Page.Locator("#confirm-dialog #confirm-dialog-confirm").ClickAsync();
        await Expect(Page.Locator("#confirm-dialog")).ToBeHiddenAsync(new() { Timeout = 3000 });
    }

    private async Task ExpectCarriedOverHistoryAsync()
    {
        await Expect(Page.Locator("#chat-container > *")).ToHaveCountAsync(2);
        // The assistant message is rendered asynchronously (via a Web Worker markdown
        // parser), so use auto-waiting assertions instead of reading InnerTextAsync
        // immediately, which races the async rendering.
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("moved prompt");
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("moved response");
    }

    [Test]
    [Category("ClearChat")]
    public async Task ClearChat_LastPromptOption_ReRendersCarriedOverHistory()
    {
        await GotoWithMockAsync("webview-mock-clear-actions.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await SendMessageAndWaitIdleAsync();
        await OpenClearDialogAsync();
        await ConfirmClearAsync("#confirm-action-last-prompt");

        await ExpectCarriedOverHistoryAsync();

        var action = await Page.EvaluateAsync<string>("window.__resetAction");
        Assert.That(action, Is.EqualTo("last-prompt"));
    }

    [Test]
    [Category("ClearChat")]
    public async Task ClearChat_LastExchangeOption_ReRendersCarriedOverHistory()
    {
        await GotoWithMockAsync("webview-mock-clear-actions.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await SendMessageAndWaitIdleAsync();
        await OpenClearDialogAsync();
        await ConfirmClearAsync("#confirm-action-last-exchange");

        await ExpectCarriedOverHistoryAsync();

        var action = await Page.EvaluateAsync<string>("window.__resetAction");
        Assert.That(action, Is.EqualTo("last-exchange"));
    }

    [Test]
    [Category("ClearChat")]
    public async Task ClearChat_SummarizeOption_DrawsTheSummaryWithoutResettingTheHistory()
    {
        await GotoWithMockAsync("webview-mock-clear-actions.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await SendMessageAndWaitIdleAsync();
        await OpenClearDialogAsync();

        var summarizeRadio = Page.Locator("#confirm-action-summarize");
        await Expect(summarizeRadio).ToBeEnabledAsync();

        await ConfirmClearAsync("#confirm-action-summarize");

        await Expect(Page.Locator("#chat-container > *")).ToHaveCountAsync(2);
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("summary of the conversation");
        await Expect(Page.Locator("#chat-container")).Not.ToContainTextAsync("moved prompt");
        await Expect(Page.Locator("#chat-container")).Not.ToContainTextAsync("moved response");

        var summarizeModel = await Page.EvaluateAsync<string>("window.__summarizeModel");
        Assert.That(summarizeModel, Is.EqualTo("test-model-instance"));

        var action = await Page.EvaluateAsync<string>("window.__resetAction");
        Assert.That(action, Is.Null, "the summary is already a session, a reset would write a second one");

        await Expect(Page.Locator(".token-stats")).ToHaveCountAsync(0);
    }

    [Test]
    [Category("ClearChat")]
    public async Task ClearChat_SummarizeOption_ShowsSummaryStatsWhenEnabled()
    {
        await GotoWithMockAsync("webview-mock-clear-actions.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.EvaluateAsync("() => import('/js/store/settings.store.js').then(m => m.default.setState({ ShowTokenStats: true }))");

        await SendMessageAndWaitIdleAsync();
        await OpenClearDialogAsync();
        await ConfirmClearAsync("#confirm-action-summarize");

        await Expect(Page.Locator(".ai-message")).ToHaveCountAsync(1, new() { Timeout = 5000 });
        await Expect(Page.Locator(".token-stats")).ToHaveCountAsync(1, new() { Timeout = 5000 });
        await Expect(Page.Locator(".token-stats"))
            .ToHaveTextAsync("800 tokens · cached 200 · 20.0s", new() { Timeout = 3000 });
        await Expect(Page.Locator(".summary-stats")).ToHaveCountAsync(0);
    }

    [TestCase("#confirm-action-summarize", "summary of the conversation")]
    [TestCase("#confirm-action-last-prompt", "moved response")]
    [Category("ClearChat")]
    public async Task ClearChat_InputStaysClosedUntilTheHistoryIsDrawn(string radioId, string expectedText)
    {
        await GotoWithMockAsync("webview-mock-clear-actions.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await SendMessageAndWaitIdleAsync();
        await Page.EvaluateAsync(@"() => {
            const load = window.__chatSessionOverride.GetCurrentChatHistoryAsync;
            window.__chatSessionOverride.GetCurrentChatHistoryAsync = () => new Promise(resolve => {
                window.__releaseHistory = async () => resolve(await load());
            });
        }");

        await OpenClearDialogAsync();
        await ConfirmClearAsync(radioId);

        await Page.WaitForFunctionAsync("() => !!window.__releaseHistory", null, new() { Timeout = 3000 });
        await Expect(Page.Locator("#userInput")).ToBeDisabledAsync(new() { Timeout = 3000 });

        await Page.EvaluateAsync("() => window.__releaseHistory()");

        await Expect(Page.Locator("#userInput")).ToBeEnabledAsync(new() { Timeout = 3000 });
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync(expectedText, new() { Timeout = 3000 });
    }

    [Test]
    [Category("ClearChat")]
    public async Task ClearChat_SummarizeOption_WhenTheSummaryCannotBeLoaded_ShowsAnError()
    {
        await GotoWithMockAsync("webview-mock-clear-actions.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await SendMessageAndWaitIdleAsync();
        await Page.EvaluateAsync("() => { window.__chatSessionOverride.GetCurrentChatHistoryAsync = async () => { throw new Error('load failed'); }; }");

        await OpenClearDialogAsync();
        await ConfirmClearAsync("#confirm-action-summarize");

        await Expect(Page.Locator("#status-text")).ToHaveTextAsync("Error", new() { Timeout = 3000 });
        await Expect(Page.Locator("#app-toast.show"))
            .ToContainTextAsync("the summary could not be shown", new() { Timeout = 3000 });
        await Expect(Page.Locator("#mainBtn")).ToHaveTextAsync("Send", new() { Timeout = 3000 });
    }

    [Test]
    [Category("ClearChat")]
    public async Task ClearChat_StopDuringSummarize_ReturnsIdleAndKeepsTheMessages()
    {
        await GotoWithMockAsync("webview-mock-clear-actions.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await SendMessageAndWaitIdleAsync();

        // The summarize call stays pending until Stop arrives, like the host cancelling the summary request.
        await Page.EvaluateAsync(@"() => {
            window.__stopCalls = 0;
            window.__bridgeOverride.SummarizeAndCompactAsync = () => new Promise(resolve => { window.__resolveSummarize = resolve; });
            window.__bridgeOverride.StopExecutionAsync = async () => {
                window.__stopCalls++;
                window.__resolveSummarize(JSON.stringify({ success: false }));
            };
        }");

        await OpenClearDialogAsync();
        await ConfirmClearAsync("#confirm-action-summarize");

        await Expect(Page.Locator("#mainBtn")).ToHaveTextAsync("Stop", new() { Timeout = 3000 });
        await Page.Locator("#mainBtn").ClickAsync();

        await Expect(Page.Locator("#mainBtn")).ToHaveTextAsync("Send", new() { Timeout = 3000 });

        var stopCalls = await Page.EvaluateAsync<int>("() => window.__stopCalls");
        Assert.That(stopCalls, Is.EqualTo(1), "Stop must reach the host during the manual summarize");

        await Expect(Page.Locator("#chat-container > *")).ToHaveCountAsync(2);
        await Expect(Page.Locator("#app-toast.show")).ToHaveCountAsync(0);

        var action = await Page.EvaluateAsync<string>("window.__resetAction");
        Assert.That(action, Is.Null, "a stopped summarize must not clear the history");
    }
}
