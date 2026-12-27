using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.SubAgents;
using LMLocal.Application.Tool;
using LMLocal.Core.Models;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Services.Tool
{
    [TestFixture]
    public class ToolExecutionManagerTests
    {
        private Mock<IToolRouter> _toolRouterMock;
        private Mock<IToolQueueProvider> _toolQueueProviderMock;

        [SetUp]
        public void SetUp()
        {
            _toolRouterMock = new Mock<IToolRouter>();
            _toolQueueProviderMock = new Mock<IToolQueueProvider>();
            _toolQueueProviderMock
                .Setup(p => p.GetMainQueue())
                .Returns(ToolQueue.Main(new List<ToolDefinition>()));
        }

        private ToolExecutionManager CreateManager()
        {
            return new ToolExecutionManager(
                _toolRouterMock.Object,
                _toolQueueProviderMock.Object);
        }

        private void AllowToolsInMainQueue(params string[] names)
        {
            var defs = new List<ToolDefinition>();
            foreach (var n in names)
            {
                defs.Add(new ToolDefinition { Name = n });
            }
            _toolQueueProviderMock
                .Setup(p => p.GetMainQueue())
                .Returns(ToolQueue.Main(defs));
        }

        [Test]
        public async Task ExecuteToolAsync_NullToolCall_ReturnsError()
        {
            var mgr = CreateManager();
            var res = await mgr.ExecuteToolAsync(null, CancellationToken.None, (IProgress<ToolActivityEvent>)null);
            Assert.That(res, Is.Not.Null);
            Assert.That(res.Error, Is.EqualTo("Tool call is null"));
        }

        [Test]
        public async Task ExecuteToolAsync_ToolOfAnotherWorkspace_ReturnsTheReasonAndDoesNotRun()
        {
            const string reason = "Tool 'get_symbol_info' did not run: it needs an open solution; a folder is open.";
            _toolRouterMock.Setup(r => r.GetUnavailableReason("get_symbol_info")).Returns(reason);
            var call = new ToolCallRecord { CallId = "id1", FunctionName = "get_symbol_info", ArgumentsJson = null };

            var res = await CreateManager().ExecuteToolAsync(call, CancellationToken.None, (IProgress<ToolActivityEvent>)null);

            Assert.That(res.Error, Is.EqualTo(reason));
            Assert.That(res.IsSuccess, Is.False);
            _toolRouterMock.Verify(r => r.ExecuteAsync(It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>(),
                It.IsAny<IProgress<ToolActivityEvent>>(), It.IsAny<ToolExecutionBudget>(), It.IsAny<LMLocal.Application.Usage.UsageCallContext>()), Times.Never);
        }

        [Test]
        public async Task ExecuteToolAsync_ToolNotFound_ReturnsNotFoundError()
        {
            var call = new ToolCallRecord { CallId = "id1", FunctionName = "nonexist", ArgumentsJson = null };

            var mgr = CreateManager();
            var res = await mgr.ExecuteToolAsync(call, CancellationToken.None, (IProgress<ToolActivityEvent>)null);

            Assert.That(res.ToolId, Is.EqualTo("id1"));
            Assert.That(res.ToolName, Is.EqualTo("nonexist"));
            Assert.That(res.Error, Does.Contain("not found"));
            Assert.That(res.IsSuccess, Is.False);
        }

        [Test]
        public async Task ExecuteToolAsync_NotAllowedByQueue_ReturnsNotFoundError()
        {
            // Tool registered in the router but absent from the queue → blocked by the queue guard.
            var call = new ToolCallRecord { CallId = "id1b", FunctionName = "hidden_tool", ArgumentsJson = null };
            _toolRouterMock.Setup(f => f.ToolExists("hidden_tool")).Returns(true);

            var mgr = CreateManager();
            var res = await mgr.ExecuteToolAsync(call, CancellationToken.None, (IProgress<ToolActivityEvent>)null);

            Assert.That(res.Error, Does.Contain("not allowed"));
            _toolRouterMock.Verify(
                f => f.ExecuteAsync(It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>(), It.IsAny<IProgress<ToolActivityEvent>>(), It.IsAny<ToolExecutionBudget>(), It.IsAny<LMLocal.Application.Usage.UsageCallContext>()),
                Times.Never);
        }

        [Test]
        public async Task ExecuteToolAsync_Success_ParsesArgumentsAndReturnsResult()
        {
            var call = new ToolCallRecord { CallId = "id2", FunctionName = "mytool", ArgumentsJson = "{\"a\":1}" };
            AllowToolsInMainQueue("mytool");

            var expectedResult = new { Value = 123 };
            _toolRouterMock.Setup(f => f.ExecuteAsync("mytool", It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>(), It.IsAny<IProgress<ToolActivityEvent>>(), It.IsAny<ToolExecutionBudget>(), It.IsAny<LMLocal.Application.Usage.UsageCallContext>())).ReturnsAsync(expectedResult);
            _toolRouterMock.Setup(f => f.GetCompletionMessage("mytool", expectedResult)).Returns("done");

            var mgr = CreateManager();
            var res = await mgr.ExecuteToolAsync(call, CancellationToken.None, (IProgress<ToolActivityEvent>)null);

            Assert.That(res.ToolId, Is.EqualTo("id2"));
            Assert.That(res.ToolName, Is.EqualTo("mytool"));
            Assert.That(res.Result, Is.SameAs(expectedResult));
            Assert.That(res.CompletionMessage, Is.EqualTo("done"));
            Assert.That(res.IsSuccess, Is.True);
        }

        [Test]
        public async Task ExecuteToolAsync_OperationCanceledException_ReturnsStoppedError()
        {
            var call = new ToolCallRecord { CallId = "id3", FunctionName = "cancel", ArgumentsJson = null };
            AllowToolsInMainQueue("cancel");
            _toolRouterMock.Setup(f => f.ExecuteAsync("cancel", It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>(), It.IsAny<IProgress<ToolActivityEvent>>(), It.IsAny<ToolExecutionBudget>(), It.IsAny<LMLocal.Application.Usage.UsageCallContext>())).ThrowsAsync(new OperationCanceledException());

            var mgr = CreateManager();
            var res = await mgr.ExecuteToolAsync(call, CancellationToken.None, (IProgress<ToolActivityEvent>)null);

            Assert.That(res.Error, Does.Contain("stopped before completion"));
            Assert.That(res.IsSuccess, Is.False);
        }

        [Test]
        public async Task ExecuteToolAsync_ArgumentException_ReturnsInvalidParametersError()
        {
            var call = new ToolCallRecord { CallId = "id4", FunctionName = "arg", ArgumentsJson = null };
            AllowToolsInMainQueue("arg");
            _toolRouterMock.Setup(f => f.ExecuteAsync("arg", It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>(), It.IsAny<IProgress<ToolActivityEvent>>(), It.IsAny<ToolExecutionBudget>(), It.IsAny<LMLocal.Application.Usage.UsageCallContext>())).ThrowsAsync(new ArgumentException("bad"));

            var mgr = CreateManager();
            var res = await mgr.ExecuteToolAsync(call, CancellationToken.None, (IProgress<ToolActivityEvent>)null);

            Assert.That(res.Error, Does.Contain("Invalid parameters"));
            Assert.That(res.IsSuccess, Is.False);
        }

        [Test]
        public async Task ExecuteToolAsync_GenericException_ReturnsExecutionError()
        {
            var call = new ToolCallRecord { CallId = "id5", FunctionName = "boom", ArgumentsJson = null };
            AllowToolsInMainQueue("boom");
            _toolRouterMock.Setup(f => f.ExecuteAsync("boom", It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>(), It.IsAny<IProgress<ToolActivityEvent>>(), It.IsAny<ToolExecutionBudget>(), It.IsAny<LMLocal.Application.Usage.UsageCallContext>())).ThrowsAsync(new Exception("boom"));

            var mgr = CreateManager();
            var res = await mgr.ExecuteToolAsync(call, CancellationToken.None, (IProgress<ToolActivityEvent>)null);

            Assert.That(res.Error, Does.Contain("Execution error"));
            Assert.That(res.IsSuccess, Is.False);
        }

        [Test]
        public async Task ExecuteToolAsync_BudgetExhausted_ReturnsBudgetMessageWithoutExecutionErrorPrefix()
        {
            var call = new ToolCallRecord { CallId = "id_budget", FunctionName = "slow_tool", ArgumentsJson = null };
            AllowToolsInMainQueue("slow_tool");
            _toolRouterMock
                .Setup(f => f.ExecuteAsync("slow_tool", It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>(), It.IsAny<IProgress<ToolActivityEvent>>(), It.IsAny<ToolExecutionBudget>(), It.IsAny<LMLocal.Application.Usage.UsageCallContext>()))
                .ThrowsAsync(new ToolBudgetExhaustedException("Tool 'slow_tool' was not started: agent budget exhausted (0 s left). Answer with what you have."));

            var mgr = CreateManager();
            var res = await mgr.ExecuteToolAsync(call, CancellationToken.None, (IProgress<ToolActivityEvent>)null);

            Assert.That(res.IsSuccess, Is.False);
            Assert.That(res.Error, Does.StartWith("Tool 'slow_tool' was not started"));
            Assert.That(res.Error, Does.Not.Contain("Execution error"),
                "Budget exhaustion is expected, so it must not be wrapped in the generic execution-error text.");
            Assert.That(res.UserMessage, Does.Contain("Answer with what you have"));
        }

        [Test]
        public async Task ExecuteToolAsync_IsInvalid_ReturnsErrorWithoutExecutingTool()
        {
            var call = new ToolCallRecord { CallId = "id6", FunctionName = "invalid", ArgumentsJson = "{}", IsInvalid = true };
            AllowToolsInMainQueue("invalid");
            _toolRouterMock.Setup(f => f.GetToolLabel("invalid")).Returns("'search' (docs)");

            var mgr = CreateManager();
            var res = await mgr.ExecuteToolAsync(call, CancellationToken.None, (IProgress<ToolActivityEvent>)null);

            Assert.That(res.ToolId, Is.EqualTo("id6"));
            Assert.That(res.ToolName, Is.EqualTo("invalid"));
            Assert.That(res.Error, Does.Contain("not valid JSON"));
            Assert.That(res.Error, Does.StartWith("Tool 'invalid'"), "the model reads the name it called");
            Assert.That(res.UserMessage, Does.StartWith("Tool 'search' (docs):"), "the user reads the name of the server");
            Assert.That(res.IsSuccess, Is.False);
            _toolRouterMock.Verify(
                f => f.ExecuteAsync(It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>(), It.IsAny<IProgress<ToolActivityEvent>>(), It.IsAny<ToolExecutionBudget>(), It.IsAny<LMLocal.Application.Usage.UsageCallContext>()),
                Times.Never);
        }

        [Test]
        public async Task ExecuteToolAsync_ExplicitQueue_AllowsOnlyQueueTools()
        {
            var call = new ToolCallRecord { CallId = "id7", FunctionName = "allowed", ArgumentsJson = null };
            var queue = ToolQueue.ForSubAgent("research", new List<ToolDefinition>
            {
                new ToolDefinition { Name = "allowed" }
            });

            var expectedResult = "subagent_result";
            _toolRouterMock.Setup(f => f.ExecuteAsync("allowed", It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>(), It.IsAny<IProgress<ToolActivityEvent>>(), It.IsAny<ToolExecutionBudget>(), It.IsAny<LMLocal.Application.Usage.UsageCallContext>())).ReturnsAsync(expectedResult);
            _toolRouterMock.Setup(f => f.GetCompletionMessage("allowed", expectedResult)).Returns("done");

            var mgr = CreateManager();
            var res = await mgr.ExecuteToolAsync(call, CancellationToken.None, queue);

            Assert.That(res.IsSuccess, Is.True);
            Assert.That(res.Result, Is.EqualTo(expectedResult));

            // queue for a subagent is passed explicitly; main queue must not be consulted
            _toolQueueProviderMock.Verify(p => p.GetMainQueue(), Times.Never);
        }

        [Test]
        public void GetProcessingMessage_IsInvalid_ReturnsDefault()
        {
            var mgr = CreateManager();
            var call = new ToolCallRecord { FunctionName = "f", ArgumentsJson = "{}", IsInvalid = true };
            Assert.That(mgr.GetProcessingMessage(call), Is.EqualTo("Invalid tool arguments"));
        }

        [Test]
        public void GetProcessingMessage_NullOrInvalidJson_ReturnsDefault()
        {
            var mgr = CreateManager();
            Assert.That(mgr.GetProcessingMessage(null), Is.EqualTo("Processing..."));

            var callBad = new ToolCallRecord { FunctionName = "f", ArgumentsJson = "{bad" };
            Assert.That(mgr.GetProcessingMessage(callBad), Is.EqualTo("Processing..."));
        }

        [Test]
        public void GetProcessingMessage_ValidJson_UsesRouter()
        {
            var call = new ToolCallRecord { FunctionName = "pf", ArgumentsJson = "{\"x\":1}" };
            _toolRouterMock.Setup(f => f.GetProcessingMessage("pf", It.IsAny<Dictionary<string, object>>())).Returns("working");

            var mgr = CreateManager();
            var msg = mgr.GetProcessingMessage(call);

            Assert.That(msg, Is.EqualTo("working"));
        }


        [Test]
        public async Task ExecuteToolAsync_SubAgentOutcomeFailure_MapsToError()
        {
            var call = new ToolCallRecord { CallId = "id_sub_fail", FunctionName = "agent_x", ArgumentsJson = "{}" };
            AllowToolsInMainQueue("agent_x");

            var failed = new SubAgentsRunResponse { Success = false, Error = "SubAgent detected a repeated tool call loop and stopped." };
            _toolRouterMock.Setup(f => f.ExecuteAsync("agent_x", It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>(), It.IsAny<IProgress<ToolActivityEvent>>(), It.IsAny<ToolExecutionBudget>(), It.IsAny<LMLocal.Application.Usage.UsageCallContext>())).ReturnsAsync(failed);
            _toolRouterMock.Setup(f => f.GetCompletionMessage("agent_x", failed)).Returns("Error: SubAgent detected a repeated tool call loop and stopped.");

            var mgr = CreateManager();
            var res = await mgr.ExecuteToolAsync(call, CancellationToken.None, (IProgress<ToolActivityEvent>)null);

            Assert.That(res.ToolId, Is.EqualTo("id_sub_fail"));
            Assert.That(res.Error, Does.Contain("repeated tool call loop"));
            Assert.That(res.UserMessage, Does.Contain("repeated tool call loop"));
            Assert.That(res.Result, Is.Null);
            Assert.That(res.IsSuccess, Is.False);
        }

        [Test]
        public async Task ExecuteToolAsync_SubAgentOutcomeSuccess_UnwrapsToContent()
        {
            var call = new ToolCallRecord { CallId = "id_sub_ok", FunctionName = "agent_x", ArgumentsJson = "{}" };
            AllowToolsInMainQueue("agent_x");

            var ok = new SubAgentsRunResponse { Success = true, Content = "final answer", Rounds = 5 };
            _toolRouterMock.Setup(f => f.ExecuteAsync("agent_x", It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>(), It.IsAny<IProgress<ToolActivityEvent>>(), It.IsAny<ToolExecutionBudget>(), It.IsAny<LMLocal.Application.Usage.UsageCallContext>())).ReturnsAsync(ok);
            _toolRouterMock.Setup(f => f.GetCompletionMessage("agent_x", ok)).Returns("Done (5 steps, 1.4k tokens, 2.1s)");

            var mgr = CreateManager();
            var res = await mgr.ExecuteToolAsync(call, CancellationToken.None, (IProgress<ToolActivityEvent>)null);

            Assert.That(res.Result, Is.EqualTo("final answer"));
            Assert.That(res.CompletionMessage, Is.EqualTo("Done (5 steps, 1.4k tokens, 2.1s)"));
            Assert.That(res.Error, Is.Null);
            Assert.That(res.IsSuccess, Is.True);
        }

        [Test]
        public async Task ExecuteToolAsync_NonOutcomeResult_Unchanged()
        {
            var call = new ToolCallRecord { CallId = "id_plain", FunctionName = "plain", ArgumentsJson = null };
            AllowToolsInMainQueue("plain");

            var plainResult = "plain string result";
            _toolRouterMock.Setup(f => f.ExecuteAsync("plain", It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>(), It.IsAny<IProgress<ToolActivityEvent>>(), It.IsAny<ToolExecutionBudget>(), It.IsAny<LMLocal.Application.Usage.UsageCallContext>())).ReturnsAsync(plainResult);
            _toolRouterMock.Setup(f => f.GetCompletionMessage("plain", plainResult)).Returns("done");

            var mgr = CreateManager();
            var res = await mgr.ExecuteToolAsync(call, CancellationToken.None, (IProgress<ToolActivityEvent>)null);

            Assert.That(res.Result, Is.SameAs(plainResult));
            Assert.That(res.CompletionMessage, Is.EqualTo("done"));
            Assert.That(res.IsSuccess, Is.True);
        }

        [Test]
        public void ToolExecutionResult_IsSuccess_Property_WorksAsExpected()
        {
            var ok = new ToolExecutionResult { Error = null, Result = new object() };
            Assert.That(ok.IsSuccess, Is.True);

            var noResult = new ToolExecutionResult { Error = null, Result = null };
            Assert.That(noResult.IsSuccess, Is.False);

            var error = new ToolExecutionResult { Error = "err", Result = new object() };
            Assert.That(error.IsSuccess, Is.False);
        }

        /// <summary>Response that carries both an outcome and data for the UI.</summary>
        private sealed class OutcomeWithUiData : IToolExecutionOutcome, IToolUiData
        {
            public bool Success { get; set; }

            public string Error { get; set; }

            public object Result => "model payload";

            public object UiData { get; set; }
        }

        [Test]
        public async Task ExecuteToolAsync_UiData_IsCopiedOnSuccess()
        {
            var call = new ToolCallRecord { CallId = "id_ui", FunctionName = "ui_tool", ArgumentsJson = "{}" };
            AllowToolsInMainQueue("ui_tool");

            var uiData = new[] { "one", "two" };
            var response = new OutcomeWithUiData { Success = true, UiData = uiData };
            _toolRouterMock.Setup(f => f.ExecuteAsync("ui_tool", It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>(), It.IsAny<IProgress<ToolActivityEvent>>(), It.IsAny<ToolExecutionBudget>(), It.IsAny<LMLocal.Application.Usage.UsageCallContext>())).ReturnsAsync(response);
            _toolRouterMock.Setup(f => f.GetCompletionMessage("ui_tool", response)).Returns("ok");

            var mgr = CreateManager();
            var res = await mgr.ExecuteToolAsync(call, CancellationToken.None, (IProgress<ToolActivityEvent>)null);

            Assert.That(res.UiData, Is.SameAs(uiData));
            Assert.That(res.Result, Is.EqualTo("model payload"));
            Assert.That(res.IsSuccess, Is.True);
        }

        [Test]
        public async Task ExecuteToolAsync_ReportedFailure_HasNoUiData()
        {
            var call = new ToolCallRecord { CallId = "id_ui_fail", FunctionName = "ui_tool", ArgumentsJson = "{}" };
            AllowToolsInMainQueue("ui_tool");

            var response = new OutcomeWithUiData { Success = false, Error = "rejected", UiData = new[] { "half a list" } };
            _toolRouterMock.Setup(f => f.ExecuteAsync("ui_tool", It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>(), It.IsAny<IProgress<ToolActivityEvent>>(), It.IsAny<ToolExecutionBudget>(), It.IsAny<LMLocal.Application.Usage.UsageCallContext>())).ReturnsAsync(response);
            _toolRouterMock.Setup(f => f.GetCompletionMessage("ui_tool", response)).Returns("Task list not updated: rejected");

            var mgr = CreateManager();
            var res = await mgr.ExecuteToolAsync(call, CancellationToken.None, (IProgress<ToolActivityEvent>)null);

            Assert.That(res.Error, Is.EqualTo("rejected"));
            Assert.That(res.UiData, Is.Null, "a reported failure must not reach the UI");
        }

        [Test]
        public async Task ExecuteToolAsync_ResultWithoutUiData_HasNoUiData()
        {
            var call = new ToolCallRecord { CallId = "id_plain_ui", FunctionName = "plain", ArgumentsJson = null };
            AllowToolsInMainQueue("plain");

            var plainResult = "plain string result";
            _toolRouterMock.Setup(f => f.ExecuteAsync("plain", It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>(), It.IsAny<IProgress<ToolActivityEvent>>(), It.IsAny<ToolExecutionBudget>(), It.IsAny<LMLocal.Application.Usage.UsageCallContext>())).ReturnsAsync(plainResult);
            _toolRouterMock.Setup(f => f.GetCompletionMessage("plain", plainResult)).Returns("done");

            var mgr = CreateManager();
            var res = await mgr.ExecuteToolAsync(call, CancellationToken.None, (IProgress<ToolActivityEvent>)null);

            Assert.That(res.UiData, Is.Null);
        }

        [Test]
        public void ParseArguments_DateShapedString_StaysTheSentText()
        {
            const string date = "2026-12-15T12:00:00Z";

            var parameters = ToolExecutionManager.ParseArguments("{\"expected_line\":\"" + date + "\",\"inserts\":[{\"expected_line\":\"" + date + "\"}]}");

            Assert.That(parameters["expected_line"], Is.TypeOf<string>());
            Assert.That(parameters["expected_line"], Is.EqualTo(date));
            var nested = (Newtonsoft.Json.Linq.JValue)((Newtonsoft.Json.Linq.JArray)parameters["inserts"])[0]["expected_line"];
            Assert.That(nested.Type, Is.EqualTo(Newtonsoft.Json.Linq.JTokenType.String));
            Assert.That(nested.Value, Is.EqualTo(date));
        }

        [Test]
        public void ParseArguments_ReadsScalarsLikeJObjectParse()
        {
            var parameters = ToolExecutionManager.ParseArguments("{\"n\": 5, \"f\": 1.5, \"b\": true, \"s\": \"x\", \"z\": null} /* note */");

            Assert.That(parameters["n"], Is.EqualTo(5L));
            Assert.That(parameters["f"], Is.EqualTo(1.5));
            Assert.That(parameters["b"], Is.EqualTo(true));
            Assert.That(parameters["s"], Is.EqualTo("x"));
            Assert.That(parameters["z"], Is.Null);
        }

        [TestCase("{\"a\": 1} x")]
        [TestCase("{\"a\": 1} {}")]
        [TestCase("[1, 2]")]
        [TestCase("{\"a\": ")]
        public void ParseArguments_NotOneObject_Throws(string json)
        {
            Assert.Throws(Is.InstanceOf<Newtonsoft.Json.JsonException>(), () => ToolExecutionManager.ParseArguments(json));
        }

        [Test]
        public async Task Execute_DateShapedArgument_ReachesTheToolAsAString()
        {
            Dictionary<string, object> received = null;
            AllowToolsInMainQueue("insert_file_lines");
            _toolRouterMock
                .Setup(f => f.ExecuteAsync("insert_file_lines", It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>(), It.IsAny<IProgress<ToolActivityEvent>>(), It.IsAny<ToolExecutionBudget>(), It.IsAny<LMLocal.Application.Usage.UsageCallContext>()))
                .Callback<string, Dictionary<string, object>, CancellationToken, IProgress<ToolActivityEvent>, ToolExecutionBudget, LMLocal.Application.Usage.UsageCallContext>((_, p, __, ___, ____, _____) => received = p)
                .ReturnsAsync("ok");

            var call = new ToolCallRecord { CallId = "id-date", FunctionName = "insert_file_lines", ArgumentsJson = "{\"expected_line\":\"2026-12-15T12:00:00Z\"}" };
            await CreateManager().ExecuteToolAsync(call, CancellationToken.None, (IProgress<ToolActivityEvent>)null);

            Assert.That(received, Is.Not.Null);
            Assert.That(received["expected_line"], Is.EqualTo("2026-12-15T12:00:00Z"));
        }
    }
}
