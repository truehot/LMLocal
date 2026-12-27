namespace LMLocal.Tests.E2E.AppTests;

/// <summary>
/// The row of a running SubAgent after its tool finished: the step gets ` · done`, so the row does not look as if the
/// tool still runs while the model works on its result.
/// </summary>
[TestFixture]
public class SubAgentRowDoneTests : AppTestBase
{
    private const string FirstCall = "call_agent_001";
    private const string SecondCall = "call_agent_002";

    private async Task StartAnswerAsync(string toolCallsDisplay = "flat")
    {
        await GotoWithMockAsync("webview-mock-subagent-tokens.js");
        await Expect(Page.Locator("#conn-status"))
            .ToHaveTextAsync("Connected", new() { Timeout = 3000 });

        await Page.EvaluateAsync(
            "mode => import('/js/store/settings.store.js').then(m => m.default.setState({ ToolCallsDisplay: mode }))", toolCallsDisplay);

        // The test sends every message itself, so the timed script of the mock is switched off.
        await Page.EvaluateAsync("() => { window.__bridgeOverride.ExecutePromptAsync = async () => { window.__promptSent = true; }; }");

        await Page.Locator("#userInput").FillAsync("SubAgent row");
        await Page.Locator("#mainBtn").ClickAsync();
        await Page.WaitForFunctionAsync("() => window.__promptSent === true", null, new() { Timeout = 3000 });
    }

    private async Task EmitAsync(object message)
        => await Page.EvaluateAsync("message => window.__emitBridgeMessage(message)", message);

    private Task CallAsync(string callId)
        => EmitAsync(new { Type = "StreamToolCall", FunctionName = "code_explorer_subagent", CallId = callId, ArgumentsJson = "{}", Message = "Running Code explorer..." });

    private Task ToolAsync(string callId, int step, string toolName)
        => EmitAsync(new { Type = "StreamToolStep", FunctionName = toolName, CallId = callId, Message = toolName, Step = step });

    private Task DoneAsync(string callId, int step)
        => EmitAsync(new { Type = "StreamToolStep", CallId = callId, Message = "done", Step = step });

    private ILocator Row(string callId) => Page.Locator($"[data-tool-call-id='{callId}'] .tool-status-step");

    [TestCase("flat", "Step 1: search_file_content · done")]
    [TestCase("expanded", "Step 1: Reading code · search_file_content · done")]
    [TestCase("collapsed", "Step 1: Reading code · search_file_content · done")]
    [Category("Tools")]
    public async Task FinishedTool_IsMarkedDone_WhileTheTokensRun(string toolCallsDisplay, string expected)
    {
        await StartAnswerAsync(toolCallsDisplay);

        await CallAsync(FirstCall);
        await ToolAsync(FirstCall, 1, "search_file_content");
        await DoneAsync(FirstCall, 1);
        await Expect(Row(FirstCall)).ToHaveTextAsync(expected, new() { Timeout = 3000 });

        await EmitAsync(new { Type = "StreamToolTokens", CallId = FirstCall, AgentName = "", Tokens = 1520, TokensPerSecond = 95.3 });
        await Expect(Page.Locator("#token-number")).ToContainTextAsync("1520 tokens", new() { Timeout = 3000 });
        await Expect(Row(FirstCall)).ToHaveTextAsync(expected);
    }

    [Test]
    [Category("Tools")]
    public async Task NextTool_ReplacesTheDoneStep()
    {
        await StartAnswerAsync();

        await CallAsync(FirstCall);
        await ToolAsync(FirstCall, 1, "search_file_content");
        await DoneAsync(FirstCall, 1);
        await Expect(Row(FirstCall)).ToContainTextAsync("done", new() { Timeout = 3000 });

        await ToolAsync(FirstCall, 2, "read_file_lines");
        await Expect(Row(FirstCall)).ToHaveTextAsync("Step 2: read_file_lines", new() { Timeout = 3000 });
    }

    [Test]
    [Category("Tools")]
    public async Task ParallelAgents_HaveTheirOwnDone()
    {
        await StartAnswerAsync();

        await CallAsync(FirstCall);
        await CallAsync(SecondCall);
        await ToolAsync(FirstCall, 1, "search_file_content");
        await ToolAsync(SecondCall, 1, "read_file_lines");
        await DoneAsync(FirstCall, 1);

        await Expect(Row(FirstCall)).ToHaveTextAsync("Step 1: search_file_content · done", new() { Timeout = 3000 });
        await Expect(Row(SecondCall)).ToHaveTextAsync("Step 1: read_file_lines");
    }

    [Test]
    [Category("Tools")]
    public async Task EndOfTheCall_ReplacesTheDoneStep()
    {
        await StartAnswerAsync();

        await CallAsync(FirstCall);
        await ToolAsync(FirstCall, 1, "search_file_content");
        await DoneAsync(FirstCall, 1);
        await Expect(Row(FirstCall)).ToContainTextAsync("done", new() { Timeout = 3000 });

        await EmitAsync(new { Type = "StreamToolEnd", FunctionName = "code_explorer_subagent", CallId = FirstCall, Message = "Done (2 steps)", IsError = false });
        await Expect(Row(FirstCall)).ToHaveTextAsync("Done (2 steps)", new() { Timeout = 3000 });
    }
}
