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

    private static readonly string[] Decisions = { "once", "session", "always", "deny" };

    /// <summary>
    /// Sends a prompt and waits for the card. <paramref name="hostResult"/> is a JS literal: true, false or 'throw'.
    /// </summary>
    private async Task StartApprovalAsync(
        string display = "flat",
        string hostResult = "true",
        int hostDelayMs = 0,
        string? argumentsJson = null)
    {
        var setup = $"window.__approvalDisplay = '{display}'; " +
                    $"window.__approvalHostResult = {hostResult}; " +
                    $"window.__approvalHostDelayMs = {hostDelayMs};";
        if (argumentsJson != null)
            setup += $" window.__approvalArguments = {JsonSerializer.Serialize(argumentsJson)};";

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
        Assert.That(anchorBox, Is.Not.Null);
        Assert.That(cardBox, Is.Not.Null);

        Assert.That(cardBox!.Y, Is.GreaterThanOrEqualTo(anchorBox!.Y + anchorBox.Height - 1), "The card must start below the anchor");
        Assert.That(cardBox.X, Is.LessThan(anchorBox.X + anchorBox.Width), "The card must not sit to the right of the anchor");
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
        Assert.That(await AnswerCountAsync(), Is.EqualTo(1));
        Assert.That(answer.GetProperty("callId").GetString(), Is.EqualTo(CallId));
        Assert.That(answer.GetProperty("decision").GetString(), Is.EqualTo(decision));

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

        Assert.That(await Page.EvaluateAsync<int>("() => window.__stopCallCount || 0"), Is.EqualTo(1));
        Assert.That(await AnswerCountAsync(), Is.EqualTo(0), "Stop answers nothing: the backend cancels the wait itself");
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
        Assert.That(await AnswerCountAsync(), Is.EqualTo(0));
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
}
