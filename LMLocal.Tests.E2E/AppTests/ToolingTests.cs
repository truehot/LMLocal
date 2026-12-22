namespace LMLocal.Tests.E2E.AppTests;

[TestFixture]
public class ToolingTests : AppTestBase
{
    [Test]
    [Category("Tools")]
    public async Task ToolCall_DisplaysToolStatus()
    {
        await GotoWithMockAsync("webview-mock-tooling.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#userInput").FillAsync("Search and find");
        await Page.Locator("#mainBtn").ClickAsync();

        // Wait for tool container to be populated
        await Expect(Page.Locator(".tool-status"))
            .ToBeVisibleAsync(new() { Timeout = 4000 });

        // Check that tool status message is displayed
        await Expect(Page.Locator(".tool-status"))
            .ToContainTextAsync("Searching for", new() { Timeout = 4000 });
    }

    [Test]
    [Category("Tools")]
    public async Task ToolEnd_CompletedToolUpdatesStatus()
    {
        await GotoWithMockAsync("webview-mock-tooling.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#userInput").FillAsync("Search and find");
        await Page.Locator("#mainBtn").ClickAsync();

        // Wait for completed tool status
        await Expect(Page.Locator(".tool-status-completed"))
            .ToBeVisibleAsync(new() { Timeout = 3000 });

        // Check that both initial and completion messages are displayed
        var completedToolText = await Page.Locator(".tool-status-completed").TextContentAsync();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(completedToolText, Does.Contain("Searching for"), "Should contain initial search message");
            Assert.That(completedToolText, Does.Contain("Found 3 matches"), "Should contain completion message");
        }
    }

    [Test]
    [Category("Tools")]
    public async Task ToolEnd_ErrorToolUpdatesStatus()
    {
        await GotoWithMockAsync("webview-mock-tooling.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#userInput").FillAsync("Search and find");
        await Page.Locator("#mainBtn").ClickAsync();

        // Wait for error tool status
        await Expect(Page.Locator(".tool-status-error"))
            .ToBeVisibleAsync(new() { Timeout = 3000 });

        // Check that both initial and error messages are displayed
        var errorToolText = await Page.Locator(".tool-status-error").TextContentAsync();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(errorToolText, Does.Contain("Finding symbol references"), "Should contain initial message");
            Assert.That(errorToolText, Does.Contain("not found"), "Should contain error text");
        }
    }

    [Test]
    [Category("Tools")]
    public async Task MultipleTools_DisplayedInOrder()
    {
        await GotoWithMockAsync("webview-mock-tooling.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#userInput").FillAsync("Search and find");
        await Page.Locator("#mainBtn").ClickAsync();

        // Wait for first completed tool to appear
        await Expect(Page.Locator(".tool-status-completed"))
            .ToBeVisibleAsync(new() { Timeout = 3000 });

        // Wait for error tool to appear
        await Expect(Page.Locator(".tool-status-error"))
            .ToBeVisibleAsync(new() { Timeout = 3000 });

        // Verify both tools are present
        var toolCount = await Page.Locator(".tool-status, .tool-status-completed, .tool-status-error").CountAsync();
        Assert.That(toolCount, Is.GreaterThanOrEqualTo(2), "Should have at least 2 tool status elements");

        // Verify first tool is completed and contains the search message and completion message
        var completedTools = await Page.Locator(".tool-status-completed").AllAsync();
        Assert.That(completedTools, Is.Not.Empty, "Should have at least one completed tool");
        var firstToolText = await completedTools[0].TextContentAsync();
        Assert.That(firstToolText, Does.Contain("Searching for"), "Completed tool should contain initial message");
        Assert.That(firstToolText, Does.Contain("Found 3 matches"), "Completed tool should contain completion message");

        // Verify second tool has error
        var errorElements = await Page.Locator(".tool-status-error").AllAsync();
        Assert.That(errorElements, Is.Not.Empty, "Should have at least one error tool status");
        var errorToolText = await errorElements[0].TextContentAsync();
        Assert.That(errorToolText, Does.Contain("Finding symbol references"), "Error tool should contain initial message");
        Assert.That(errorToolText, Does.Contain("not found"), "Error tool should contain error message");
    }

    [Test]
    [Category("Tools")]
    public async Task StreamingContinues_AfterToolExecution()
    {
        await GotoWithMockAsync("webview-mock-tooling.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#userInput").FillAsync("Search and find");
        await Page.Locator("#mainBtn").ClickAsync();

        // Wait for streaming to complete
        await Expect(Page.Locator(".ai-response-container")).ToBeVisibleAsync(new() { Timeout = 5000 });
        await Page.WaitForFunctionAsync("() => !document.querySelector('.ai-response-container')?.classList.contains('is-generating')");

        // Verify response contains both tool outputs and final content
        var messageText = await Page.Locator(".ai-message").TextContentAsync();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(messageText, Does.Contain("Based on the search results"), "Response should contain content before tool");
            Assert.That(messageText, Does.Contain("here is the summary"), "Response should contain content after tool");
        }
    }

    [Test]
    [Category("Tools")]
    public async Task Stop_ClickDuringToolStep_CancelsGeneration()
    {
        await GotoWithMockAsync("webview-mock-tooling.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#userInput").FillAsync("Search and find");
        await Page.Locator("#mainBtn").ClickAsync();

        // Wait for the STEPPING status (StreamToolStep arrived while tool is running)
        await Page.EvaluateAsync("() => { import('/js/store/app.store.js').then(m => { window.__appStore = m.default; }); }");
        await Page.WaitForFunctionAsync(
            "() => window.__appStore?.getState?.().status === 'STEPPING'",
            null, new() { Timeout = 3000 });

        // Stop must be enabled and the click must actually stop the session
        var stopBtn = Page.Locator("#mainBtn");
        await Expect(stopBtn).Not.ToBeDisabledAsync(new() { Timeout = 1000 });
        await stopBtn.ClickAsync();

        // The mock's StopExecutionAsync emits StreamEnd → session completes → back to Send.
        // Assert the bridge method was actually invoked (regression: it was silently skipped before the fix).
        await Page.WaitForFunctionAsync("() => (window.__stopCallCount || 0) > 0", null, new() { Timeout = 3000 });
        await Expect(stopBtn).ToHaveTextAsync("Send", new() { Timeout = 5000 });
    }

    [Test]
    [Category("Tools")]
    public async Task ToolStep_DoesNotEraseToolName()
    {
        await GotoWithMockAsync("webview-mock-tooling.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.EvaluateAsync(@"() => {
            window.__stepTexts = [];
            new MutationObserver(() => {
                const step = document.querySelector(""[data-tool-call-id='call_search_001'] .tool-status-step"");
                const text = step?.textContent;
                if (text && window.__stepTexts[window.__stepTexts.length - 1] !== text) window.__stepTexts.push(text);
            }).observe(document.body, { subtree: true, childList: true, characterData: true });
        }");

        await Page.Locator("#userInput").FillAsync("Search and find");
        await Page.Locator("#mainBtn").ClickAsync();

        var tool = Page.Locator("[data-tool-call-id='call_search_001']");
        await Expect(tool).ToHaveClassAsync("tool-status-completed", new() { Timeout = 5000 });
        await Expect(tool.Locator(".tool-status-step")).ToHaveCountAsync(1);
        await Expect(tool.Locator(".tool-status-message")).ToContainTextAsync("Searching for \"test\"...");

        var stepTexts = await Page.EvaluateAsync<string[]>("() => window.__stepTexts");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(stepTexts, Has.Some.Contains("Step 1: searching files..."));
            Assert.That(stepTexts, Has.Some.Contains("Step 3: thinking"));
        }
    }

    [Test]
    [Category("Tools")]
    public async Task ParallelIdenticalTools_AllCardsDisplayed()
    {
        await GotoWithMockAsync("webview-mock-tooling-parallel.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#userInput").FillAsync("Run three readers");
        await Page.Locator("#mainBtn").ClickAsync();

        // Parallel SubAgent fan-out renders a group header ("N/M done").
        await Expect(Page.Locator(".tool-group-status"))
            .ToBeVisibleAsync(new() { Timeout = 4000 });
        await Expect(Page.Locator(".tool-group-status"))
            .ToContainTextAsync("3/3", new() { Timeout = 4000 });

        // Regression: identical parallel calls (same agent, identical processing
        // message, back-to-back EXECUTING status) must each render their own card.
        var cards = Page.Locator(".tool-status, .tool-status-completed, .tool-status-error");
        await Expect(cards).ToHaveCountAsync(3, new() { Timeout = 4000 });
    }
}
