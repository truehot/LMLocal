using System.Text.Json;

namespace LMLocal.Tests.E2E.AppTests;

/// <summary>
/// The approval card of an MCP tool call: where each display mode puts it, how its answer reaches the host once, and
/// when it goes away without an answer.
/// </summary>
[TestFixture]
public class ToolApprovalTests : AppTestBase
{
    private const string CallId = "ui_approval_001";
    private const string CardSelector = ".tool-approval";
    private const string SlotSelector = "[data-element=\"tool-approval-slot\"]";
    private const string BlockSelector = "[data-element=\"collapsible-block\"]";
    private const string ContentSelector = "[data-element=\"collapsible-content\"]";

    private static readonly string[] Decisions = ["once", "session", "always", "deny"];

    private static readonly string[] CommandDecisions = ["once", "session", "deny"];

    /// <summary>
    /// Sends a prompt and waits for the card. <paramref name="hostResult"/> is a JS literal: true, false or 'throw'.
    /// </summary>
    private async Task StartApprovalAsync(
        string display = "flat",
        string hostResult = "true",
        int hostDelayMs = 0,
        string? argumentsJson = null,
        string? code = null,
        string? codeNote = null,
        string? toolName = null,
        bool exactCallOnly = false)
    {
        var setup = $"window.__approvalDisplay = '{display}'; " +
                    $"window.__approvalHostResult = {hostResult}; " +
                    $"window.__approvalHostDelayMs = {hostDelayMs}; " +
                    $"window.__approvalExactCallOnly = {(exactCallOnly ? "true" : "false")};";
        if (argumentsJson != null)
            setup += $" window.__approvalArguments = {JsonSerializer.Serialize(argumentsJson)};";
        if (code != null)
            setup += $" window.__approvalCode = {JsonSerializer.Serialize(code)};";
        if (codeNote != null)
            setup += $" window.__approvalCodeNote = {JsonSerializer.Serialize(codeNote)};";
        if (toolName != null)
            setup += $" window.__approvalToolName = {JsonSerializer.Serialize(toolName)};";

        await Page.AddInitScriptAsync(setup);
        await GotoWithMockAsync("webview-mock-tool-approval.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.Locator("#userInput").FillAsync("Read the file");
        await Page.Locator("#mainBtn").ClickAsync();

        await Expect(Page.Locator(CardSelector)).ToBeVisibleAsync(new() { Timeout = 5000 });
    }

    private ILocator Button(string decision) => Page.Locator($"{CardSelector} [data-decision=\"{decision}\"]");

    private Task<int> AnswerCountAsync() => Page.EvaluateAsync<int>("() => window.__approvalCalls.length");

    private Task<bool> CardIsInsideGroupAsync() =>
        Page.Locator(CardSelector).EvaluateAsync<bool>($"el => !!el.closest('{ContentSelector}')");

    /// <summary>The card is on its own line under <paramref name="anchor"/>, not beside it.</summary>
    private async Task AssertCardIsUnderAsync(ILocator anchor)
    {
        var anchorBox = await anchor.BoundingBoxAsync();
        var cardBox = await Page.Locator(CardSelector).BoundingBoxAsync();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(anchorBox, Is.Not.Null);
            Assert.That(cardBox, Is.Not.Null);

            Assert.That(cardBox!.Y, Is.GreaterThanOrEqualTo(anchorBox!.Y + anchorBox.Height - 1), "The card must start below the anchor");
            Assert.That(cardBox.X, Is.LessThan(anchorBox.X + anchorBox.Width), "The card must not sit to the right of the anchor");
        }
    }

    [Test]
    [Category("ToolApproval")]
    public async Task Flat_CardSitsUnderTheStatusOfItsCall()
    {
        await StartApprovalAsync();

        var status = Page.Locator($"[data-tool-call-id=\"{CallId}\"]");
        var card = Page.Locator($"[data-tool-call-id=\"{CallId}\"] + {CardSelector}");
        await Expect(card).ToHaveCountAsync(1);
        await Expect(card).ToHaveAttributeAsync("data-tool-approval-id", CallId);
        await AssertCardIsUnderAsync(status);

        await Expect(card.Locator(".tool-approval-title")).ToContainTextAsync("read_text_file");
        await Expect(card.Locator(".tool-approval-title")).ToContainTextAsync("filesystem");
        await Expect(card.Locator(".tool-approval-args")).ToContainTextAsync("\"path\": \"src/app.js\"");

        var decisions = await card.Locator("[data-decision]").EvaluateAllAsync<string[]>(
            "els => els.map(el => el.getAttribute('data-decision'))");
        Assert.That(decisions, Is.EqualTo(Decisions));
    }

    [Test]
    [Category("ToolApproval")]
    public async Task CommandCard_OffersThreeButtonsWithTheCommandTooltip()
    {
        await StartApprovalAsync(
            argumentsJson: "{\"program\":\"npm\",\"args\":[\"test\"]}",
            code: "npm test",
            codeNote: "Folder: D:\\Work\\MyApp",
            toolName: "run_command",
            exactCallOnly: true);

        await Expect(Page.Locator($"{CardSelector} .tool-approval-title")).ToHaveTextAsync("Run this command?");
        await Expect(Page.Locator($"{CardSelector} .tool-approval-command")).ToHaveTextAsync("npm test");
        await Expect(Page.Locator($"{CardSelector} .tool-approval-code-note")).ToHaveTextAsync("Folder: D:\\Work\\MyApp");

        var decisions = await Page.Locator($"{CardSelector} [data-decision]").EvaluateAllAsync<string[]>(
            "els => els.map(el => el.getAttribute('data-decision'))");
        Assert.That(decisions, Is.EqualTo(CommandDecisions), "a command card has no permanent permission");

        await Expect(Button("once")).ToHaveTextAsync("Allow once");
        await Expect(Button("session")).ToHaveTextAsync("Allow for this session");
        await Expect(Button("deny")).ToHaveTextAsync("Deny");
        await Expect(Button("session")).ToHaveAttributeAsync("title", "Run this exact command in this folder without asking again in this chat.");
    }

    [Test]
    [Category("ToolApproval")]
    public async Task CommandCard_SessionAnswerReachesTheHost()
    {
        await StartApprovalAsync(
            argumentsJson: "{\"program\":\"npm\",\"args\":[\"test\"]}",
            code: "npm test",
            codeNote: "Folder: D:\\Work\\MyApp",
            toolName: "run_command",
            exactCallOnly: true);

        await Button("session").ClickAsync();

        await Expect(Page.Locator(CardSelector)).ToHaveCountAsync(0, new() { Timeout = 3000 });

        var answer = await Page.EvaluateAsync<JsonElement>("() => window.__approvalCalls[0]");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(answer.GetProperty("callId").GetString(), Is.EqualTo(CallId));
            Assert.That(answer.GetProperty("decision").GetString(), Is.EqualTo("session"));
        }
    }

    [Test]
    [Category("ToolApproval")]
    public async Task Collapsed_CardIsVisibleAndTheGroupStaysClosed()
    {
        await StartApprovalAsync(display: "collapsed");

        await Expect(Page.Locator($"{SlotSelector} {CardSelector}")).ToBeVisibleAsync();
        Assert.That(await CardIsInsideGroupAsync(), Is.False, "The card must not live inside the closed group");
        await AssertCardIsUnderAsync(Page.Locator(BlockSelector));

        // The collapsed mode never opens the group, and the card is no exception; checked over several frames.
        var block = Page.Locator(BlockSelector);
        for (var i = 0; i < 5; i++)
        {
            var isExpanded = await block.EvaluateAsync<bool>("el => el.classList.contains('expanded')");
            Assert.That(isExpanded, Is.False, "The card must not open the group");
            await Page.WaitForTimeoutAsync(80);
        }

        await Expect(Page.Locator(ContentSelector)).ToBeHiddenAsync();
    }

    [Test]
    [Category("ToolApproval")]
    public async Task Expanded_CardSitsUnderTheGroup()
    {
        await StartApprovalAsync(display: "expanded");

        await Expect(Page.Locator($"{SlotSelector} {CardSelector}")).ToBeVisibleAsync();
        Assert.That(await CardIsInsideGroupAsync(), Is.False, "A group closed by hand must not hide the card");
        await AssertCardIsUnderAsync(Page.Locator(BlockSelector));
    }

    [TestCase("flat", "once", ".tool-status-completed")]
    [TestCase("flat", "session", ".tool-status-completed")]
    [TestCase("flat", "always", ".tool-status-completed")]
    [TestCase("flat", "deny", ".tool-status-error")]
    [TestCase("collapsed", "once", ".tool-status-completed")]
    [TestCase("collapsed", "deny", ".tool-status-error")]
    [Category("ToolApproval")]
    public async Task Answer_ReachesTheHostAndTheCardGoesAway(string display, string decision, string endStatus)
    {
        await StartApprovalAsync(display: display);

        await Button(decision).ClickAsync();

        await Expect(Page.Locator(CardSelector)).ToHaveCountAsync(0, new() { Timeout = 3000 });

        var answer = await Page.EvaluateAsync<JsonElement>("() => window.__approvalCalls[0]");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(await AnswerCountAsync(), Is.EqualTo(1));
            Assert.That(answer.GetProperty("callId").GetString(), Is.EqualTo(CallId));
            Assert.That(answer.GetProperty("decision").GetString(), Is.EqualTo(decision));
        }

        await Expect(Page.Locator($"[data-tool-call-id=\"{CallId}\"]{endStatus}")).ToBeAttachedAsync(new() { Timeout = 3000 });
        await Expect(Page.Locator("#mainBtn")).ToHaveTextAsync("Send", new() { Timeout = 5000 });
    }

    [Test]
    [Category("ToolApproval")]
    public async Task AnswerOnItsWay_LocksTheCardSoASecondClickSendsNothing()
    {
        await StartApprovalAsync(hostDelayMs: 500);

        await Button("once").DblClickAsync();

        await Expect(Page.Locator($"{CardSelector} .tool-approval-status"))
            .ToHaveTextAsync("Waiting for the extension…", new() { Timeout = 2000 });
        await Expect(Button("session")).ToBeDisabledAsync();
        await Expect(Button("deny")).ToBeDisabledAsync();

        await Expect(Page.Locator(CardSelector)).ToHaveCountAsync(0, new() { Timeout = 3000 });
        Assert.That(await AnswerCountAsync(), Is.EqualTo(1), "A double click must answer the call once");
    }

    [Test]
    [Category("ToolApproval")]
    public async Task HostNoLongerWaiting_LocksTheCardAndSaysWhy()
    {
        await StartApprovalAsync(hostResult: "false");

        await Button("once").ClickAsync();

        await Expect(Page.Locator($"{CardSelector} .tool-approval-status"))
            .ToHaveTextAsync("The call is no longer waiting for an answer.", new() { Timeout = 2000 });

        foreach (var decision in Decisions)
            await Expect(Button(decision)).ToBeDisabledAsync();
    }

    [Test]
    [Category("ToolApproval")]
    public async Task HostFailure_UnlocksTheCardForAnotherAnswer()
    {
        await StartApprovalAsync(hostResult: "'throw'");

        await Button("once").ClickAsync();

        await Expect(Page.Locator($"{CardSelector} .tool-approval-status"))
            .ToHaveTextAsync("Failed to answer: the call is still waiting.", new() { Timeout = 2000 });
        await Expect(Button("once")).ToBeEnabledAsync();

        // The host is back: the same card answers the call.
        await Page.EvaluateAsync("() => { window.__approvalHostResult = true; }");
        await Button("deny").ClickAsync();

        await Expect(Page.Locator(CardSelector)).ToHaveCountAsync(0, new() { Timeout = 3000 });
        Assert.That(await AnswerCountAsync(), Is.EqualTo(2));
    }

    [TestCase("flat")]
    [TestCase("collapsed")]
    [Category("ToolApproval")]
    public async Task Stop_RemovesTheCard(string display)
    {
        await StartApprovalAsync(display: display);

        await Page.Locator("#mainBtn").ClickAsync();

        await Expect(Page.Locator(CardSelector)).ToHaveCountAsync(0, new() { Timeout = 3000 });
        await Expect(Page.Locator($"[data-tool-call-id=\"{CallId}\"].tool-status-stopped")).ToBeAttachedAsync(new() { Timeout = 3000 });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(await Page.EvaluateAsync<int>("() => window.__stopCallCount || 0"), Is.EqualTo(1));
            Assert.That(await AnswerCountAsync(), Is.Zero, "Stop answers nothing: the backend cancels the wait itself");
        }
    }

    [TestCase("flat")]
    [TestCase("collapsed")]
    [Category("ToolApproval")]
    public async Task CallEndedWithoutAnAnswer_RemovesTheCard(string display)
    {
        await StartApprovalAsync(display: display);

        await Page.EvaluateAsync(
            $"() => window.__emitBridgeMessage({{ Type: 'StreamToolEnd', FunctionName: 'read_text_file', CallId: '{CallId}', Message: 'Ended', IsError: true }})");

        await Expect(Page.Locator(CardSelector)).ToHaveCountAsync(0, new() { Timeout = 3000 });
        Assert.That(await AnswerCountAsync(), Is.Zero);
    }

    [TestCase("{\"html\":\"<img src=x onerror=\\\"window.__xss = 1\\\">\"}", "<img src=x")]
    [TestCase("not json <img src=x onerror=\"window.__xss = 1\">", "not json <img")]
    [Category("ToolApproval")]
    public async Task Arguments_AreShownAsText(string argumentsJson, string expectedText)
    {
        await StartApprovalAsync(argumentsJson: argumentsJson);

        var args = Page.Locator($"{CardSelector} .tool-approval-args");
        await Expect(args).ToContainTextAsync(expectedText);
        await Expect(args.Locator("img")).ToHaveCountAsync(0);

        await Page.WaitForTimeoutAsync(100);
        Assert.That(await Page.EvaluateAsync<bool>("() => window.__xss === undefined"), Is.True,
            "Arguments come from the model and must never run as HTML");
    }

    [Test]
    [Category("ToolApproval")]
    public async Task Card_DoesNotTakeTheFocus()
    {
        await StartApprovalAsync();

        var focusInCard = await Page.EvaluateAsync<bool>(
            "() => !!document.activeElement?.closest('.tool-approval')");
        Assert.That(focusInCard, Is.False, "Enter in the input must never answer the card");
    }

    [Test]
    [Category("ToolApproval")]
    public async Task ScriptCode_IsShownAsCodeWithItsDetails()
    {
        const string code = "var lines = Files.ReadAllText(\"logs:a.log\").Split('\\n');\nConsole.WriteLine(lines.Length);";
        await StartApprovalAsync(
            argumentsJson: "{\"code\":\"ignored\",\"args\":[\"a\",\"b\"],\"save_as\":\"count-lines.cs\"}",
            code: code);

        var shown = Page.Locator($"{CardSelector} .tool-approval-code");
        await Expect(shown).ToHaveCountAsync(1);
        Assert.That(await shown.TextContentAsync(), Is.EqualTo(code), "the code is shown as it is, lines included");

        var details = Page.Locator($"{CardSelector} .tool-approval-code-details");
        await Expect(details).ToContainTextAsync("args: a, b");
        await Expect(details).ToContainTextAsync("save as: count-lines.cs");
        await Expect(Page.Locator($"{CardSelector} [data-decision]")).ToHaveCountAsync(Decisions.Length);
    }

    [Test]
    [Category("ToolApproval")]
    public async Task ScriptCode_SaysItIsAScriptAndWhereAlwaysIsStored()
    {
        await StartApprovalAsync(argumentsJson: "{\"path\":\"count.cs\"}", code: "Console.WriteLine(1);");

        await Expect(Page.Locator($"{CardSelector} .tool-approval-title")).ToHaveTextAsync("Run this C# script?");
        string? always = await Page.Locator($"{CardSelector} [data-decision='always']").GetAttributeAsync("title");
        Assert.That(always, Does.Contain("C# Scripts settings"));
    }

    [Test]
    [Category("ToolApproval")]
    public async Task ScriptByPath_ShowsThePath()
    {
        await StartApprovalAsync(argumentsJson: "{\"path\":\"count-errors.cs\"}", code: "Console.WriteLine(1);");

        await Expect(Page.Locator($"{CardSelector} .tool-approval-code-details")).ToHaveTextAsync("path: count-errors.cs");
    }

    [Test]
    [Category("ToolApproval")]
    public async Task ScriptCard_ShowsTheActionAndTheSavedDestination()
    {
        await StartApprovalAsync(
            argumentsJson: "{\"action\":\"run_and_save\",\"path\":\"count-lines.cs\"}",
            code: "Console.WriteLine(1);",
            codeNote: "Replaces the existing file 'count-lines.cs'.");

        var details = Page.Locator($"{CardSelector} .tool-approval-code-details");
        await Expect(details).ToContainTextAsync("action: run_and_save");
        await Expect(details).ToContainTextAsync("save to: count-lines.cs");
        await Expect(Page.Locator($"{CardSelector} .tool-approval-code-note")).ToHaveTextAsync("Replaces the existing file 'count-lines.cs'.");
    }

    [Test]
    [Category("ToolApproval")]
    public async Task ScriptCard_WithoutANote_ShowsNoNoteLine()
    {
        await StartApprovalAsync(argumentsJson: "{\"action\":\"run\",\"path\":\"count.cs\"}", code: "Console.WriteLine(1);");

        await Expect(Page.Locator($"{CardSelector} .tool-approval-code-note")).ToHaveCountAsync(0);
    }

    [Test]
    [Category("ToolApproval")]
    public async Task ScriptCard_OfASaveOnlyCall_SaysThatNothingRuns()
    {
        await StartApprovalAsync(argumentsJson: "{\"action\":\"save\",\"path\":\"hello.cs\"}", code: "Console.WriteLine(1);");

        await Expect(Page.Locator($"{CardSelector} .tool-approval-title")).ToHaveTextAsync("Save this C# script without running it?");
    }

    [Test]
    [Category("ToolApproval")]
    public async Task ScriptCode_IsShownAsText()
    {
        await StartApprovalAsync(
            argumentsJson: "{\"save_as\":\"<img src=x onerror=\\\"window.__xss = 2\\\">.cs\"}",
            code: "// <img src=x onerror=\"window.__xss = 1\">\nConsole.WriteLine(1);");

        await Expect(Page.Locator($"{CardSelector} .tool-approval-code")).ToContainTextAsync("<img src=x");
        await Expect(Page.Locator($"{CardSelector} img")).ToHaveCountAsync(0);

        await Page.WaitForTimeoutAsync(100);
        Assert.That(await Page.EvaluateAsync<bool>("() => window.__xss === undefined"), Is.True,
            "Script code and its details come from the model and must never run as HTML");
    }

    [Test]
    [Category("ToolApproval")]
    public async Task ScriptCode_ArrowInTheStatusLineOpensAndClosesTheBlock()
    {
        await StartApprovalAsync(code: "var a = 1;\nConsole.WriteLine(a);\n");

        var block = Page.Locator($".tool-code[data-tool-code-id=\"{CallId}\"]");
        var toggle = Page.Locator($"[data-tool-call-id=\"{CallId}\"] .tool-code-toggle");
        await Expect(block).ToHaveCountAsync(1);
        await Expect(toggle).ToHaveTextAsync("▸");
        await Expect(block).ToBeHiddenAsync();
        Assert.That(await block.EvaluateAsync<bool>(
            $"el => el.previousElementSibling?.getAttribute('data-tool-call-id') === '{CallId}'"), Is.True,
            "The code block follows the status line of its call");

        await toggle.ClickAsync();

        await Expect(toggle).ToHaveTextAsync("▾");
        await Expect(toggle).ToHaveAttributeAsync("aria-expanded", "true");
        await Expect(block.Locator("pre code")).ToBeVisibleAsync();
        await Expect(block.Locator("pre code")).ToContainTextAsync("Console.WriteLine(a);");

        await toggle.ClickAsync();

        await Expect(toggle).ToHaveTextAsync("▸");
        await Expect(block).ToBeHiddenAsync();
    }

    [Test]
    [Category("ToolApproval")]
    public async Task ScriptCode_BlockStaysAfterTheCallEnds()
    {
        await StartApprovalAsync(code: "Console.WriteLine(1);");

        await Button("once").ClickAsync();
        await Expect(Page.Locator(".tool-status-completed")).ToHaveCountAsync(1, new() { Timeout = 3000 });

        await Expect(Page.Locator($".tool-status-completed[data-tool-call-id=\"{CallId}\"] .tool-code-toggle")).ToHaveCountAsync(1);
        await Expect(Page.Locator($".tool-code[data-tool-code-id=\"{CallId}\"]")).ToHaveCountAsync(1);
    }

    [TestCase("expanded")]
    [TestCase("collapsed")]
    [Category("ToolApproval")]
    public async Task ScriptCode_BlockStaysInsideTheGroup(string display)
    {
        await StartApprovalAsync(display: display, code: "Console.WriteLine(1);");

        var block = Page.Locator($".tool-code[data-tool-code-id=\"{CallId}\"]");
        await Expect(block).ToHaveCountAsync(1);
        Assert.That(await block.EvaluateAsync<bool>($"el => !!el.closest('{ContentSelector}')"), Is.True,
            "The code block belongs to the call inside the group, unlike the card");
    }

    [Test]
    [Category("ToolApproval")]
    public async Task ScriptCode_BlockShowsHtmlAsText()
    {
        await StartApprovalAsync(code: "// <img src=x onerror=\"window.__xss = 1\">\nConsole.WriteLine(1);");

        var block = Page.Locator($".tool-code[data-tool-code-id=\"{CallId}\"]");
        await Page.Locator($"[data-tool-call-id=\"{CallId}\"] .tool-code-toggle").ClickAsync();

        await Expect(block.Locator("pre code")).ToContainTextAsync("<img src=x");
        await Page.WaitForTimeoutAsync(200);
        await Expect(block.Locator("img")).ToHaveCountAsync(0);
        Assert.That(await Page.EvaluateAsync<bool>("() => window.__xss === undefined"), Is.True,
            "Script code comes from the model and must never run as HTML, highlighted or not");
    }

    [Test]
    [Category("ToolApproval")]
    public async Task McpCall_HasNoCodeBlock()
    {
        await StartApprovalAsync();

        await Expect(Page.Locator(".tool-code")).ToHaveCountAsync(0);
    }

    [Test]
    [Category("ToolApproval")]
    public async Task ScriptCode_AnswerReachesTheHost()
    {
        await StartApprovalAsync(code: "Console.WriteLine(1);");

        await Button("once").ClickAsync();

        await Expect(Page.Locator(CardSelector)).ToHaveCountAsync(0, new() { Timeout = 3000 });
        Assert.That(await Page.EvaluateAsync<string>("() => window.__approvalCalls[0].decision"), Is.EqualTo("once"));
    }
}
