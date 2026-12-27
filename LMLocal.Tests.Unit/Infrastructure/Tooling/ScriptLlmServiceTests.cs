using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.SubAgents;
using LMLocal.Application.Tool;
using LMLocal.Application.Usage;
using LMLocal.Core.Models;
using LMLocal.Core.Models.Usage;
using LMLocal.Infrastructure.Tooling.BuiltInVs;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;
using LMLocal.Infrastructure.Tooling.Scripts;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>Tests of <see cref="ScriptLlmService"/>: the checks before a call, the request sent to the sub-agent service and the one Usage record of a script run.</summary>
    [TestFixture]
    public class ScriptLlmServiceTests
    {
        private const string ChatFolder = @"C:\chat";

        private Mock<ISubAgentsService> _subAgents;
        private Mock<IBuiltInVsToolProvider> _builtInTools;
        private Mock<IUsageRecorder> _usageRecorder;
        private List<SubAgentRunRequest> _requests;
        private List<UsageRecord> _records;

        [SetUp]
        public void SetUp()
        {
            _requests = new List<SubAgentRunRequest>();
            _records = new List<UsageRecord>();

            _subAgents = new Mock<ISubAgentsService>();
            _subAgents
                .Setup(s => s.ExecutePromptAsync(It.IsAny<SubAgentRunRequest>(), It.IsAny<CancellationToken>()))
                .Returns((SubAgentRunRequest request, CancellationToken token) =>
                {
                    _requests.Add(request);
                    request.Usage?.Add(new StreamCompletionResult
                    {
                        ContentResponse = "answer",
                        TokenUsage = new TokenUsageMetadata { PromptTokens = 10, CompletionTokens = 5, TotalTokens = 15 }
                    });

                    return Task.FromResult(new SubAgentsRunResponse { Success = true, Content = "answer" });
                });

            _builtInTools = new Mock<IBuiltInVsToolProvider>();
            _builtInTools.Setup(t => t.GetAllToolDefinitions()).Returns(new List<ToolDefinition>());
            _builtInTools.Setup(t => t.ToolExists(It.IsAny<string>())).Returns(false);

            _usageRecorder = new Mock<IUsageRecorder>();
            _usageRecorder
                .Setup(r => r.AppendAsync(It.IsAny<UsageRecord>(), It.IsAny<CancellationToken>()))
                .Callback<UsageRecord, CancellationToken>((record, token) => _records.Add(record))
                .Returns(Task.CompletedTask);
        }

        private static ScriptsConfigFile CreateConfig(bool enabled = true)
        {
            var config = ScriptsConfigFile.CreateDefault();
            config.EnableModelCalls = enabled;
            config.Model = new ScriptsModelConfig
            {
                ProviderType = "lmstudio",
                BaseUrl = "http://localhost:1234",
                ApiKey = "sk-script",
                Headers = new Dictionary<string, string> { ["X-Title"] = "scripts" },
                ModelId = "gemma4"
            };
            config.MaxModelCalls = 1000;
            return config;
        }

        private ScriptLlmService CreateService(ScriptsConfigFile config, IProgress<ToolActivityEvent> progress = null)
        {
            return new ScriptLlmService(config, () => _subAgents.Object, () => _builtInTools.Object, _usageRecorder.Object, ChatFolder, progress);
        }

        private static ScriptCallMessage Ask(string system, string text, params string[] tools)
        {
            var arguments = new List<string> { system, text, "{}" };
            arguments.AddRange(tools);

            return new ScriptCallMessage { Call = ScriptLlmService.AskCall, Id = 7, Arguments = arguments };
        }

        private void SetupReadOnlyTool(string name, bool switchedOn = true)
        {
            _builtInTools.Setup(t => t.ToolExists(name)).Returns(true);
            _builtInTools.Setup(t => t.GetToolAccessLevel(name)).Returns(ToolAccessLevel.ReadOnly);
            _builtInTools
                .Setup(t => t.GetAllToolDefinitions())
                .Returns(switchedOn
                    ? new List<ToolDefinition> { new ToolDefinition { Name = name, Description = "reads" } }
                    : new List<ToolDefinition>());
        }

        [Test]
        public async Task Ask_WhenModelCallsAreOff_FailsWithoutARequest()
        {
            ScriptReplyMessage reply = await CreateService(CreateConfig(enabled: false)).HandleAsync(Ask("sys", "text"), CancellationToken.None);

            Assert.That(reply.Ok, Is.False);
            Assert.That(reply.Error, Is.EqualTo(ScriptLlmService.DisabledMessage));
            Assert.That(_requests, Is.Empty, "no request is sent while model calls are off");
        }

        [TestCase("", "http://localhost:1234")]
        [TestCase("lmstudio", "")]
        public async Task Ask_WithoutTypeOrAddress_FailsWithoutARequest(string providerType, string baseUrl)
        {
            ScriptsConfigFile config = CreateConfig();
            config.Model.ProviderType = providerType;
            config.Model.BaseUrl = baseUrl;

            ScriptReplyMessage reply = await CreateService(config).HandleAsync(Ask("sys", "text"), CancellationToken.None);

            Assert.That(reply.Ok, Is.False);
            Assert.That(reply.Error, Does.Contain("connection"));
            Assert.That(_requests, Is.Empty, "a script never falls back to the chat connection");
        }

        [Test]
        public async Task Ask_WithEmptySystemPrompt_FailsWithoutARequest()
        {
            ScriptReplyMessage reply = await CreateService(CreateConfig()).HandleAsync(Ask("   ", "text"), CancellationToken.None);

            Assert.That(reply.Ok, Is.False);
            Assert.That(reply.Error, Does.Contain("system prompt"));
            Assert.That(_requests, Is.Empty, "an empty prompt would silently use the prompt of the main chat");
        }

        [Test]
        public async Task Ask_WithoutAKey_SendsAnEmptyKey_NotTheChatKey()
        {
            ScriptsConfigFile config = CreateConfig();
            config.Model.ApiKey = null;

            ScriptReplyMessage reply = await CreateService(config).HandleAsync(Ask("sys", "text"), CancellationToken.None);

            Assert.That(reply.Ok, Is.True);
            Assert.That(_requests.Single().ApiKey, Is.EqualTo(string.Empty), "an empty string keeps the chat key away from a foreign server");
        }

        [Test]
        public async Task Ask_UsesTheConnectionHeadersAndLogFolderOfScriptsJson()
        {
            Dictionary<string, string> headers = new Dictionary<string, string> { ["X-Title"] = "scripts" };
            ScriptsConfigFile config = CreateConfig();
            config.Model.Headers = headers;

            ScriptReplyMessage reply = await CreateService(config).HandleAsync(Ask("sys", "text"), CancellationToken.None);

            Assert.That(reply.Ok, Is.True);
            Assert.That(reply.Value, Is.EqualTo("answer"));

            SubAgentRunRequest request = _requests.Single();
            Assert.That(request.AgentName, Is.EqualTo(ScriptLlmService.AgentName));
            Assert.That(request.System, Is.EqualTo("sys"));
            Assert.That(request.Prompt, Is.EqualTo("text"));
            Assert.That(request.ProviderType, Is.EqualTo("lmstudio"));
            Assert.That(request.BaseUrl, Is.EqualTo("http://localhost:1234"));
            Assert.That(request.Model, Is.EqualTo("gemma4"));
            Assert.That(request.Headers, Is.SameAs(headers));
            Assert.That(request.LogsFolder, Is.EqualTo(System.IO.Path.Combine(ChatFolder, ScriptLlmService.LogsFolderName)));
            Assert.That(request.SkipModelProfile, Is.True, "the settings of the chat model do not belong to the script model");
            Assert.That(request.Usage, Is.Not.Null, "the service accumulates the tokens and writes no record of its own");
        }

        [Test]
        public async Task Ask_OverTheCallLimit_FailsWithoutARequest()
        {
            ScriptsConfigFile config = CreateConfig();
            config.MaxModelCalls = 2;
            ScriptLlmService service = CreateService(config);

            Assert.That((await service.HandleAsync(Ask("sys", "one"), CancellationToken.None)).Ok, Is.True);
            Assert.That((await service.HandleAsync(Ask("sys", "two"), CancellationToken.None)).Ok, Is.True);

            ScriptReplyMessage third = await service.HandleAsync(Ask("sys", "three"), CancellationToken.None);

            Assert.That(third.Ok, Is.False);
            Assert.That(third.Error, Does.Contain("limit of 2"));
            Assert.That(_requests.Count, Is.EqualTo(2));
        }

        [Test]
        public async Task Ask_WithATool_WhenToolsAreOff_FailsWithTheToolsMessage()
        {
            ScriptsConfigFile config = CreateConfig();
            config.ModelToolAccess = ScriptsModelToolAccess.None;
            SetupReadOnlyTool("read_file_lines");

            ScriptReplyMessage reply = await CreateService(config).HandleAsync(Ask("sys", "text", "read_file_lines"), CancellationToken.None);

            Assert.That(reply.Ok, Is.False);
            Assert.That(reply.Error, Is.EqualTo(ScriptLlmService.ToolsDisabledMessage));
            Assert.That(_requests, Is.Empty);
        }

        [Test]
        public async Task Ask_WithAWriteTool_WhenReadOnly_FailsNamingTheTool()
        {
            ScriptsConfigFile config = CreateConfig();
            config.ModelToolAccess = ScriptsModelToolAccess.Read;
            _builtInTools.Setup(t => t.ToolExists("replace_file_lines")).Returns(true);
            _builtInTools.Setup(t => t.GetToolAccessLevel("replace_file_lines")).Returns(ToolAccessLevel.FullAccess);

            ScriptReplyMessage reply = await CreateService(config).HandleAsync(Ask("sys", "text", "replace_file_lines"), CancellationToken.None);

            Assert.That(reply.Ok, Is.False);
            Assert.That(reply.Error, Does.Contain("replace_file_lines"));
            Assert.That(_requests, Is.Empty);
        }

        [Test]
        public async Task Ask_WithTodoWrite_WhenReadOnly_FailsNamingTheTool()
        {
            ScriptsConfigFile config = CreateConfig();
            config.ModelToolAccess = ScriptsModelToolAccess.Read;
            SetupReadOnlyTool("todo_write");

            ScriptReplyMessage reply = await CreateService(config).HandleAsync(Ask("sys", "text", "todo_write"), CancellationToken.None);

            Assert.That(reply.Ok, Is.False);
            Assert.That(reply.Error, Does.Contain("todo_write"));
            Assert.That(reply.Error, Does.Contain("task list"));
            Assert.That(_requests, Is.Empty);
        }

        [Test]
        public async Task Ask_WithTheActiveDocumentTool_WhenReadOnly_FailsNamingTheTool()
        {
            ScriptsConfigFile config = CreateConfig();
            config.ModelToolAccess = ScriptsModelToolAccess.Read;
            SetupReadOnlyTool("get_active_document");

            ScriptReplyMessage reply = await CreateService(config).HandleAsync(Ask("sys", "text", "get_active_document"), CancellationToken.None);

            Assert.That(reply.Ok, Is.False);
            Assert.That(reply.Error, Does.Contain("get_active_document"));
            Assert.That(reply.Error, Does.Contain("outside the workspace"));
            Assert.That(_requests, Is.Empty);
        }

        [TestCase("{\"MaxRounds\":0}", "MaxRounds")]
        [TestCase("{\"MaxRounds\":101}", "MaxRounds")]
        [TestCase("{\"TimeoutSeconds\":0}", "TimeoutSeconds")]
        [TestCase("{\"TimeoutSeconds\":-5}", "TimeoutSeconds")]
        [TestCase("{\"TimeoutSeconds\":3601}", "TimeoutSeconds")]
        public async Task Ask_WithAnOptionOutOfRange_FailsWithoutSpendingACall(string options, string option)
        {
            var call = new ScriptCallMessage { Call = ScriptLlmService.AskCall, Id = 7, Arguments = new List<string> { "sys", "text", options } };
            ScriptLlmService service = CreateService(CreateConfig());

            ScriptReplyMessage reply = await service.HandleAsync(call, CancellationToken.None);

            Assert.That(reply.Ok, Is.False);
            Assert.That(reply.Error, Does.Contain(option));
            Assert.That(service.Calls, Is.Zero);
            Assert.That(_requests, Is.Empty);
        }

        [Test]
        public async Task Ask_WithASwitchedOffTool_WhenReadOnly_FailsNamingTheTool()
        {
            ScriptsConfigFile config = CreateConfig();
            config.ModelToolAccess = ScriptsModelToolAccess.Read;
            SetupReadOnlyTool("read_file_lines", switchedOn: false);

            ScriptReplyMessage reply = await CreateService(config).HandleAsync(Ask("sys", "text", "read_file_lines"), CancellationToken.None);

            Assert.That(reply.Ok, Is.False);
            Assert.That(reply.Error, Does.Contain("read_file_lines"));
            Assert.That(_requests, Is.Empty);
        }

        [Test]
        public async Task Ask_WithAReadOnlyTool_PassesTheNameToAllowedTools()
        {
            ScriptsConfigFile config = CreateConfig();
            config.ModelToolAccess = ScriptsModelToolAccess.Read;
            SetupReadOnlyTool("read_file_lines");

            ScriptReplyMessage reply = await CreateService(config).HandleAsync(Ask("sys", "text", "read_file_lines"), CancellationToken.None);

            Assert.That(reply.Ok, Is.True);
            Assert.That(_requests.Single().AllowedTools, Is.EqualTo(new List<string> { "read_file_lines" }));
        }

        [Test]
        public async Task Ask_WhenTheModelFails_ReturnsTheErrorMessageAndCountsTheCall()
        {
            _subAgents
                .Setup(s => s.ExecutePromptAsync(It.IsAny<SubAgentRunRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new SubAgentsRunResponse { Success = false, Error = "Provider API error: quota exceeded" });
            ScriptLlmService service = CreateService(CreateConfig());

            ScriptReplyMessage reply = await service.HandleAsync(Ask("sys", "text"), CancellationToken.None);

            Assert.That(reply.Ok, Is.False);
            Assert.That(reply.Error, Is.EqualTo("Provider API error: quota exceeded"));
            Assert.That(service.Calls, Is.EqualTo(1), "a failed call spends one of the calls of the run");

            await service.RecordUsageAsync(interruption: null);
            Assert.That(_records.Single().Outcome, Is.EqualTo(UsageOutcome.Error));
            Assert.That(_records.Single().Error, Does.Contain("quota exceeded"));
        }

        [Test]
        public async Task Ask_ReportsTheCallCounterToTheProgressSink()
        {
            var recorder = new RecordingProgress();
            ScriptLlmService service = CreateService(CreateConfig(), recorder);

            await service.HandleAsync(Ask("sys", "one"), CancellationToken.None);
            await service.HandleAsync(Ask("sys", "two"), CancellationToken.None);

            Assert.That(recorder.Events, Is.Not.Empty);
            Assert.That(recorder.Events[0].Message, Is.EqualTo("Model calls: 1"));
            Assert.That(recorder.Events.TrueForAll(e => !e.IsTokenEvent), Is.True, "a model call report is not a token event");
        }

        [Test]
        public async Task RecordUsage_ThreeCalls_WriteOneRecordWithTheTokensOfAll()
        {
            ScriptLlmService service = CreateService(CreateConfig());

            for (int i = 0; i < 3; i++)
                await service.HandleAsync(Ask("sys", "text"), CancellationToken.None);

            await service.RecordUsageAsync(interruption: null);

            _usageRecorder.Verify(r => r.AppendAsync(It.IsAny<UsageRecord>(), It.IsAny<CancellationToken>()), Times.Once);

            UsageRecord record = _records.Single();
            Assert.That(record.Source, Is.EqualTo(UsageSource.Script));
            Assert.That(record.Prompt, Is.EqualTo(30));
            Assert.That(record.Completion, Is.EqualTo(15));
            Assert.That(record.Provider, Is.EqualTo("lmstudio"));
            Assert.That(record.BaseUrl, Is.EqualTo("http://localhost:1234"));
            Assert.That(record.Model, Is.EqualTo("gemma4"));
            Assert.That(record.Outcome, Is.EqualTo(UsageOutcome.Ok));
        }

        [TestCase(UsageOutcome.Cancelled)]
        [TestCase(UsageOutcome.Timeout)]
        public async Task RecordUsage_InterruptedRun_KeepsTheInterruptionAndNoError(UsageOutcome interruption)
        {
            ScriptLlmService service = CreateService(CreateConfig());
            await service.HandleAsync(Ask("sys", "text"), CancellationToken.None);
            await service.HandleAsync(Ask("", "text"), CancellationToken.None);

            await service.RecordUsageAsync(interruption);

            Assert.That(_records.Single().Outcome, Is.EqualTo(interruption));
            Assert.That(_records.Single().Error, Is.Null);
        }

        [TestCase("{}", 0)]
        [TestCase("{\"Temperature\":0.2}", 0)]
        [TestCase("{\"TimeoutSeconds\":30}", 30)]
        public async Task Ask_WithoutATimeout_SwitchesTheSubAgentLimitOff(string options, int expected)
        {
            var call = new ScriptCallMessage { Call = ScriptLlmService.AskCall, Id = 7, Arguments = new List<string> { "sys", "text", options } };

            await CreateService(CreateConfig()).HandleAsync(call, CancellationToken.None);

            Assert.That(_requests.Single().TimeoutSeconds, Is.EqualTo(expected), "null would mean the two minute default of a sub-agent");
        }

        [Test]
        public async Task RecordUsage_WhenNoCallWasMade_WritesNothing()
        {
            await CreateService(CreateConfig()).RecordUsageAsync(interruption: null);

            _usageRecorder.Verify(r => r.AppendAsync(It.IsAny<UsageRecord>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Test]
        public async Task RecordUsage_TakesTheSessionAndRequestOfTheScope()
        {
            using (UsageRequestScope.Begin(UsageCallContext.ForChat("session-1", "request-1")))
            {
                ScriptLlmService service = CreateService(CreateConfig());
                await service.HandleAsync(Ask("sys", "text"), CancellationToken.None);
                await service.RecordUsageAsync(interruption: null);
            }

            Assert.That(_records.Single().SessionId, Is.EqualTo("session-1"));
            Assert.That(_records.Single().RequestId, Is.EqualTo("request-1"));
            Assert.That(_records.Single().Origin, Is.EqualTo(UsageOrigins.Chat));
        }

        [Test]
        public async Task Router_SendsLlmCallsToTheModelServiceAndTheRestToTheBroker()
        {
            var broker = new Mock<IScriptCallHandler>();
            broker
                .Setup(b => b.HandleAsync(It.IsAny<ScriptCallMessage>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ScriptReplyMessage { Ok = true, Value = "file" });
            var router = new ScriptCallRouter(broker.Object, CreateService(CreateConfig()));

            ScriptReplyMessage file = await router.HandleAsync(new ScriptCallMessage { Call = "solution.exists", Id = 1 }, CancellationToken.None);
            ScriptReplyMessage model = await router.HandleAsync(Ask("sys", "text"), CancellationToken.None);

            Assert.That(file.Value, Is.EqualTo("file"));
            Assert.That(model.Ok, Is.True);
            Assert.That(model.Value, Is.EqualTo("answer"));
            broker.Verify(b => b.HandleAsync(It.Is<ScriptCallMessage>(c => c.Call == "solution.exists"), It.IsAny<CancellationToken>()), Times.Once);
            broker.Verify(b => b.HandleAsync(It.Is<ScriptCallMessage>(c => c.Call == ScriptLlmService.AskCall), It.IsAny<CancellationToken>()), Times.Never);
        }

        /// <summary>Records every progress event the service reports.</summary>
        private sealed class RecordingProgress : IProgress<ToolActivityEvent>
        {
            internal List<ToolActivityEvent> Events { get; } = new List<ToolActivityEvent>();

            public void Report(ToolActivityEvent value)
            {
                Events.Add(value);
            }
        }
    }
}
