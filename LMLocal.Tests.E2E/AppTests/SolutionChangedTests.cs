namespace LMLocal.Tests.E2E.AppTests;

/// <summary>Opening or closing a solution stops a running answer only when the chat is replaced or write tools are enabled; the chat stays on screen unless the host says it does not stay, and only then is it replaced with the last conversation of the opened solution.</summary>
[TestFixture]
public partial class SolutionChangedTests : AppTestBase
{
    [GeneratedRegex("^data:image/")]
    private static partial Regex ImageDataUrlRegex();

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
    public async Task SolutionClosed_KeepsTheChat_AndResetsNothing()
    {
        await StartWithRestoredSessionAsync();

        await EmitSolutionChangedAsync(opened: false);
        await Task.Delay(300);

        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("restored prompt");
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("restored response");
        await Expect(Page.Locator("#confirm-dialog")).ToBeHiddenAsync();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(await Page.EvaluateAsync<string>("window.__resetAction"), Is.Null, "the chat is kept on screen");
            Assert.That(await Page.EvaluateAsync<int>("window.__lastSessionCalls"), Is.EqualTo(1),
                "only the startup restore asked for the last session");
        }
    }

    [Test]
    [Category("SolutionChanged")]
    public async Task SolutionOpened_WhenTheChatStays_KeepsIt_AndRestoresNothing()
    {
        await StartWithRestoredSessionAsync();
        await Page.EvaluateAsync("window.__keepsChat = true");

        await EmitSolutionChangedAsync(opened: true);
        await Task.Delay(300);

        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("restored prompt");
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("restored response");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(await Page.EvaluateAsync<string>("window.__resetAction"), Is.Null, "the chat belongs to the opened solution");
            Assert.That(await Page.EvaluateAsync<int>("window.__lastSessionCalls"), Is.EqualTo(1),
                "the chat on screen is kept, so no other one is loaded");
        }
    }

    [Test]
    [Category("SolutionChanged")]
    public async Task SolutionOpened_WhenTheHostCannotAnswer_KeepsTheChat()
    {
        await StartWithRestoredSessionAsync();
        await Page.EvaluateAsync("window.__keepsChat = 'throw'");

        await EmitSolutionChangedAsync(opened: true);
        await Task.Delay(300);

        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("restored prompt");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(await Page.EvaluateAsync<string>("window.__resetAction"), Is.Null, "a host that cannot answer must not cost the chat");
            Assert.That(await Page.EvaluateAsync<int>("window.__lastSessionCalls"), Is.EqualTo(1));
        }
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
    public async Task SolutionOpenedDuringALongConnection_ReplacesTheChat_OnceConnected()
    {
        await Page.AddInitScriptAsync("window.__holdModels = true");
        await GotoWithMockAsync("webview-mock-solution-changed.js");
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("restored response", new() { Timeout = 3000 });

        await EmitSolutionChangedAsync(opened: true);

        // The clock jumps past the 15 seconds a stopped answer gets.
        await Page.EvaluateAsync("() => { const now = Date.now; Date.now = () => now() + 20000; }");
        await Task.Delay(300);
        Assert.That(await Page.EvaluateAsync<int>("window.__lastSessionCalls"), Is.EqualTo(1), "the page is still connecting");

        await Page.EvaluateAsync("window.__holdModels = false");

        await Page.WaitForFunctionAsync("() => window.__lastSessionCalls === 2", null, new() { Timeout = 3000 });
        await Expect(Page.Locator("#chat-container > *")).ToHaveCountAsync(2, new() { Timeout = 3000 });
        Assert.That(await Page.EvaluateAsync<string>("window.__resetAction"), Is.EqualTo("none"));
    }

    [Test]
    [Category("SolutionChanged")]
    public async Task SolutionOpened_WhenTheServerIsNotConnected_ReplacesTheChat_AndStaysOffline()
    {
        await Page.AddInitScriptAsync("window.__modelsError = 'Server is down'");
        await GotoWithMockAsync("webview-mock-solution-changed.js");
        await Expect(Page.Locator("#status-text")).ToContainTextAsync("Server is down", new() { Timeout = 3000 });

        await EmitSolutionChangedAsync(opened: true);

        await Page.WaitForFunctionAsync("() => window.__lastSessionCalls === 2", null, new() { Timeout = 3000 });
        await Expect(Page.Locator("#chat-container > *")).ToHaveCountAsync(2, new() { Timeout = 3000 });
        await Expect(Page.Locator("#status-text")).ToContainTextAsync("Server is down", new() { Timeout = 3000 });
        await Expect(Page.Locator("#userInput")).ToBeDisabledAsync();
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

    [Test]
    [Category("SolutionChanged")]
    public async Task SolutionClosedDuringAnAnswer_StopsIt_AndKeepsTheChat()
    {
        await StartWithRestoredSessionAsync();
        await Page.EvaluateAsync("window.__writeTools = true");

        await Page.Locator("#userInput").FillAsync("Hello");
        await Page.Locator("#mainBtn").ClickAsync();
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("still answering", new() { Timeout = 3000 });

        await EmitSolutionChangedAsync(opened: false);

        await Page.WaitForFunctionAsync("() => window.__stopCalls === 1", null, new() { Timeout = 3000 });
        await Expect(Page.Locator("#userInput")).ToBeEnabledAsync(new() { Timeout = 3000 });
        await Task.Delay(300);

        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("restored response");
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("Hello");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(await Page.EvaluateAsync<string>("window.__resetAction"), Is.Null, "the chat is kept on screen");
            Assert.That(await Page.EvaluateAsync<int>("window.__lastSessionCalls"), Is.EqualTo(1));
        }
    }

    [Test]
    [Category("SolutionChanged")]
    public async Task SolutionClosedDuringAnAnswer_WithReadOnlyTools_LetsItFinish()
    {
        await StartWithRestoredSessionAsync();

        await Page.Locator("#userInput").FillAsync("Hello");
        await Page.Locator("#mainBtn").ClickAsync();
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("still answering", new() { Timeout = 3000 });

        await EmitSolutionChangedAsync(opened: false);
        await Task.Delay(300);

        Assert.That(await Page.EvaluateAsync<int>("window.__stopCalls"), Is.Zero, "read-only tools cannot change files of a solution that opens later");

        await Expect(Page.Locator("#userInput")).ToBeEnabledAsync(new() { Timeout = 5000 });
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("still answering");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(await Page.EvaluateAsync<string>("window.__resetAction"), Is.Null, "the chat is kept on screen");
            Assert.That(await Page.EvaluateAsync<int>("window.__lastSessionCalls"), Is.EqualTo(1));
        }
    }

    [Test]
    [Category("SolutionChanged")]
    public async Task SolutionOpenedDuringAnAnswer_WhenTheChatStays_LetsItFinish()
    {
        await StartWithRestoredSessionAsync();
        await Page.EvaluateAsync("window.__keepsChat = true");

        await Page.Locator("#userInput").FillAsync("Hello");
        await Page.Locator("#mainBtn").ClickAsync();
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("still answering", new() { Timeout = 3000 });

        await EmitSolutionChangedAsync(opened: true);
        await Task.Delay(300);

        await Expect(Page.Locator("#userInput")).ToBeEnabledAsync(new() { Timeout = 5000 });
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("still answering");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(await Page.EvaluateAsync<int>("window.__stopCalls"), Is.Zero, "the chat stays and read-only tools cannot change files of the opened solution");
            Assert.That(await Page.EvaluateAsync<string>("window.__resetAction"), Is.Null, "the chat belongs to the opened solution");
            Assert.That(await Page.EvaluateAsync<int>("window.__lastSessionCalls"), Is.EqualTo(1), "the chat on screen is kept, so no other one is loaded");
        }
    }

    [Test]
    [Category("SolutionChanged")]
    public async Task SolutionOpenedDuringAnAnswer_WithWriteTools_StopsIt_AndKeepsTheChat()
    {
        await StartWithRestoredSessionAsync();
        await Page.EvaluateAsync("() => { window.__keepsChat = true; window.__writeTools = true; }");

        await Page.Locator("#userInput").FillAsync("Hello");
        await Page.Locator("#mainBtn").ClickAsync();
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("still answering", new() { Timeout = 3000 });

        await EmitSolutionChangedAsync(opened: true);

        await Page.WaitForFunctionAsync("() => window.__stopCalls === 1", null, new() { Timeout = 3000 });
        await Expect(Page.Locator("#userInput")).ToBeEnabledAsync(new() { Timeout = 3000 });
        await Task.Delay(300);

        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("restored response");
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("Hello");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(await Page.EvaluateAsync<string>("window.__resetAction"), Is.Null, "the chat belongs to the opened solution");
            Assert.That(await Page.EvaluateAsync<int>("window.__lastSessionCalls"), Is.EqualTo(1));
        }
    }

    [Test]
    [Category("SolutionChanged")]
    public async Task AnotherSolutionOpenedDuringAnAnswer_StopsItOnlyWhenTheChatIsReplaced()
    {
        await StartWithRestoredSessionAsync();

        await Page.Locator("#userInput").FillAsync("Hello");
        await Page.Locator("#mainBtn").ClickAsync();
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("still answering", new() { Timeout = 3000 });

        await EmitSolutionChangedAsync(opened: false);
        await Task.Delay(300);

        Assert.That(await Page.EvaluateAsync<int>("window.__stopCalls"), Is.Zero, "closing opens no solution whose files the answer could change");
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("still answering");

        await EmitSolutionChangedAsync(opened: true);

        await Page.WaitForFunctionAsync("() => window.__stopCalls === 1", null, new() { Timeout = 3000 });
        await Page.WaitForFunctionAsync("() => window.__lastSessionCalls === 2", null, new() { Timeout = 5000 });
        await Expect(Page.Locator("#chat-container > *")).ToHaveCountAsync(2, new() { Timeout = 3000 });
        await Expect(Page.Locator("#chat-container")).Not.ToContainTextAsync("still answering");
        Assert.That(await Page.EvaluateAsync<string>("window.__resetAction"), Is.EqualTo("none"));
    }

    [Test]
    [Category("SolutionChanged")]
    public async Task SolutionClosedDuringAnAnswer_WhenTheSettingsCannotBeRead_StopsIt()
    {
        await StartWithRestoredSessionAsync();
        await Page.EvaluateAsync("window.__settingsFail = true");

        await Page.Locator("#userInput").FillAsync("Hello");
        await Page.Locator("#mainBtn").ClickAsync();
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("still answering", new() { Timeout = 3000 });

        await EmitSolutionChangedAsync(opened: false);

        await Page.WaitForFunctionAsync("() => window.__stopCalls === 1", null, new() { Timeout = 3000 });
        await Expect(Page.Locator("#userInput")).ToBeEnabledAsync(new() { Timeout = 3000 });
        await Task.Delay(300);

        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("restored response");
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("Hello");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(await Page.EvaluateAsync<string>("window.__resetAction"), Is.Null, "the chat is kept on screen");
            Assert.That(await Page.EvaluateAsync<int>("window.__lastSessionCalls"), Is.EqualTo(1));
        }
    }

    [Test]
    [Category("SolutionChanged")]
    public async Task PromptRefused_WhileTheSolutionOpens_ReplacesTheChatOnce()
    {
        await StartWithRestoredSessionAsync();
        await Page.EvaluateAsync("() => { window.__promptResponds = false; window.__keepsChat = 'history'; window.__lastSessionDelay = 400; }");

        await Page.Locator("#userInput").FillAsync("Hello");
        await Page.Locator("#mainBtn").ClickAsync();
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("Hello", new() { Timeout = 3000 });

        await Page.EvaluateAsync(@"() => {
            window.__emitBridgeMessage({ Type: 'ChatOfAnotherSolution', Payload: 'This chat was not started in the open solution. Your prompt was not sent.' });
            window.__emitBridgeMessage({ Type: 'SolutionChanged', Opened: true });
        }");

        await Expect(Page.Locator("#userInput")).ToHaveValueAsync("Hello", new() { Timeout = 3000 });
        await Task.Delay(1000);

        await Expect(Page.Locator("#chat-container > *")).ToHaveCountAsync(2);
        Assert.That(await Page.EvaluateAsync<int>("window.__lastSessionCalls"), Is.EqualTo(2),
            "the startup restore and one replacement");
    }

    [Test]
    [Category("SolutionChanged")]
    public async Task Startup_KeepsTheInputAndTheModelSelectorClosed_UntilTheHistoryIsLoaded()
    {
        await Page.AddInitScriptAsync("window.__holdLastSession = true");
        await GotoWithMockAsync("webview-mock-solution-changed.js");
        await Page.WaitForFunctionAsync("() => window.__lastSessionCalls === 1", null, new() { Timeout = 3000 });

        await Expect(Page.Locator("#userInput")).ToBeDisabledAsync(new() { Timeout = 500 });
        await Page.EvaluateAsync("document.getElementById('model-name').click()");
        await Expect(Page.Locator("#model-selector-dialog")).ToBeHiddenAsync(new() { Timeout = 500 });
        await Expect(Page.Locator("#chat-container > *")).ToHaveCountAsync(0, new() { Timeout = 500 });

        await Page.EvaluateAsync("window.__holdLastSession = false");

        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("restored response", new() { Timeout = 3000 });
        await Expect(Page.Locator("#userInput")).ToBeEnabledAsync(new() { Timeout = 3000 });
        await Expect(Page.Locator("#model-selector-dialog")).ToBeHiddenAsync(new() { Timeout = 500 });
    }

    [Test]
    [Category("SolutionChanged")]
    public async Task SolutionOpened_KeepsTheInputClosed_UntilTheHistoryIsLoaded()
    {
        await StartWithRestoredSessionAsync();
        await Page.EvaluateAsync("window.__holdLastSession = true");

        await EmitSolutionChangedAsync(opened: true);
        await Page.WaitForFunctionAsync("() => window.__lastSessionCalls === 2", null, new() { Timeout = 3000 });

        await Expect(Page.Locator("#userInput")).ToBeDisabledAsync(new() { Timeout = 500 });
        await Expect(Page.Locator("#chat-container > *")).ToHaveCountAsync(0, new() { Timeout = 500 });

        await Page.EvaluateAsync("window.__holdLastSession = false");

        await Expect(Page.Locator("#userInput")).ToBeEnabledAsync(new() { Timeout = 3000 });
        await Expect(Page.Locator("#chat-container > *")).ToHaveCountAsync(2, new() { Timeout = 3000 });
    }

    [Test]
    [Category("SolutionChanged")]
    public async Task SolutionOpenedDuringALongLoad_ReplacesTheChat_OnceLoaded()
    {
        await StartWithRestoredSessionAsync();
        await Page.EvaluateAsync("window.__lastSessionDelay = 1000");

        await EmitSolutionChangedAsync(opened: true);
        await Page.WaitForFunctionAsync("() => window.__lastSessionCalls === 2", null, new() { Timeout = 3000 });

        await EmitSolutionChangedAsync(opened: true);

        // The clock jumps past the 15 seconds a stopped answer gets, while the first history is still loading.
        await Page.EvaluateAsync("() => { const now = Date.now; Date.now = () => now() + 20000; }");

        await Page.WaitForFunctionAsync("() => window.__lastSessionCalls === 3", null, new() { Timeout = 5000 });
        await Expect(Page.Locator("#userInput")).ToBeEnabledAsync(new() { Timeout = 3000 });
        await Expect(Page.Locator("#chat-container > *")).ToHaveCountAsync(2, new() { Timeout = 3000 });
    }

    [Test]
    [Category("SolutionChanged")]
    public async Task PromptRefused_ReplacesTheChat_AndReturnsThePrompt()
    {
        await StartWithRestoredSessionAsync();
        await Page.EvaluateAsync("window.__promptResponds = false");

        await Page.Locator("#userInput").FillAsync("Hello");
        await Page.Locator("#mainBtn").ClickAsync();
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("Hello", new() { Timeout = 3000 });

        await Page.EvaluateAsync("window.__emitBridgeMessage({ Type: 'ChatOfAnotherSolution', Payload: 'This chat was not started in the open solution. Your prompt was not sent.' })");

        await Page.WaitForFunctionAsync("() => window.__lastSessionCalls === 2", null, new() { Timeout = 3000 });
        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("restored response", new() { Timeout = 3000 });
        await Expect(Page.Locator("#chat-container")).Not.ToContainTextAsync("Hello");
        await Expect(Page.Locator("#userInput")).ToHaveValueAsync("Hello");
        Assert.That(await Page.EvaluateAsync<string>("window.__resetAction"), Is.EqualTo("none"));
    }

    [TestCase("Hello")]
    [TestCase("")]
    [Category("SolutionChanged")]
    public async Task PromptWithAnImageRefused_ReturnsTheImage(string text)
    {
        await StartWithRestoredSessionAsync();
        await Page.EvaluateAsync("window.__promptResponds = false");

        // A 1x1 PNG.
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        await Page.Locator("#attachFileInput").SetInputFilesAsync(new FilePayload { Name = "shot.png", MimeType = "image/png", Buffer = png });
        await Expect(Page.Locator("#attachments-preview .attachment-item")).ToHaveCountAsync(1, new() { Timeout = 3000 });

        await Page.Locator("#userInput").FillAsync(text);
        await Page.Locator("#mainBtn").ClickAsync();
        await Expect(Page.Locator("#attachments-preview .attachment-item")).ToHaveCountAsync(0, new() { Timeout = 3000 });

        await Page.EvaluateAsync("window.__emitBridgeMessage({ Type: 'ChatOfAnotherSolution', Payload: 'This chat was not started in the open solution. Your prompt was not sent.' })");

        await Expect(Page.Locator("#chat-container")).ToContainTextAsync("restored response", new() { Timeout = 3000 });
        await Expect(Page.Locator("#attachments-preview .attachment-item")).ToHaveCountAsync(1, new() { Timeout = 3000 });
        await Expect(Page.Locator("#attachments-preview .attachment-thumb")).ToHaveAttributeAsync("src", ImageDataUrlRegex());
        await Expect(Page.Locator("#userInput")).ToHaveValueAsync(text);
        await Expect(Page.Locator("#userInput")).ToBeEnabledAsync();
    }
}
