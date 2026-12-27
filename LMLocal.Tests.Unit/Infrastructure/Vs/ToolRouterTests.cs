using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.SubAgents;
using LMLocal.Application.Tool;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling;
using LMLocal.Infrastructure.Tooling.BuiltInVs;
using LMLocal.Infrastructure.Tooling.Mcp;
using LMLocal.Infrastructure.Tooling.Mcp.Abstractions;
using Moq;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace LMLocal.Tests.Unit.Infrastructure.Vs
{
    [TestFixture]
    public class ToolRouterTests
    {
        private Mock<IBuiltInVsToolProvider> _builtInFactoryMock;
        private Mock<IMcpToolManager> _mcpToolManagerMock;
        private Mock<ISettingsManager> _settingsManagerMock;
        private Mock<LMLocal.Infrastructure.SubAgents.ISubAgentsToolSource> _subAgentsToolSourceMock;
        private ToolRouter _router;

        [SetUp]
        public void SetUp()
        {
            _builtInFactoryMock = new Mock<IBuiltInVsToolProvider>();
            _mcpToolManagerMock = new Mock<IMcpToolManager>();
            _settingsManagerMock = new Mock<ISettingsManager>();
            _subAgentsToolSourceMock = new Mock<LMLocal.Infrastructure.SubAgents.ISubAgentsToolSource>();

            // By default, AI tools are enabled
            var settings = new AppSettings { EnableAiTools = true };
            _settingsManagerMock.SetupGet(s => s.Current).Returns(settings);

            _router = new ToolRouter(
                _builtInFactoryMock.Object,
                _mcpToolManagerMock.Object,
                _settingsManagerMock.Object,
                _subAgentsToolSourceMock.Object);
        }

        private static McpDynamicTool McpTool(string server, string serverToolName, bool sharesName = false)
        {
            string modelName = McpToolNames.Build(server, serverToolName, sharesName);
            return new McpDynamicTool(
                server,
                new ToolDefinition { Name = modelName },
                serverToolName,
                (p, ct) => Task.FromResult<object>("mcp_result"));
        }

        private void GivenMcpTool(McpDynamicTool tool)
        {
            McpDynamicTool returned = tool;
            _mcpToolManagerMock.Setup(m => m.ToolExists(tool.ToolName)).Returns(true);
            _mcpToolManagerMock.Setup(m => m.TryGetTool(tool.ToolName, out returned)).Returns(true);
            _mcpToolManagerMock.Setup(m => m.GetTool(tool.ToolName)).Returns(tool);
        }

        private void GivenMcpToolsOfServerToolName(string serverToolName, params McpDynamicTool[] tools)
        {
            _mcpToolManagerMock
                .Setup(m => m.FindByFormerName(serverToolName))
                .Returns(new List<McpDynamicTool>(tools).AsReadOnly());
        }

        [Test]
        public void ToolExists_ChecksBuiltInFirst()
        {
            _builtInFactoryMock.Setup(f => f.ToolExists("search_in_files")).Returns(true);
            _mcpToolManagerMock.Setup(m => m.ToolExists("search_in_files")).Returns(false);

            var exists = _router.ToolExists("search_in_files");

            Assert.That(exists, Is.True);
            _builtInFactoryMock.Verify(f => f.ToolExists("search_in_files"), Times.Once);
        }

        [Test]
        public void ToolExists_ChecksMcpIfNotInBuiltIn()
        {
            _builtInFactoryMock.Setup(f => f.ToolExists("external_tool")).Returns(false);
            _mcpToolManagerMock.Setup(m => m.ToolExists("external_tool")).Returns(true);

            var exists = _router.ToolExists("external_tool");

            Assert.That(exists, Is.True);
        }

        [Test]
        public async Task ExecuteAsync_ExecutesBuiltInTool()
        {
            var expectedResult = "built_in_result";
            _builtInFactoryMock.Setup(f => f.ToolExists("search_in_files")).Returns(true);
            _builtInFactoryMock.Setup(f => f.ExecuteAsync("search_in_files",
                It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>(), It.IsAny<LMLocal.Application.Tool.ToolExecutionBudget>(), It.IsAny<IProgress<ToolActivityEvent>>()))
                .ReturnsAsync(expectedResult);

            var result = await _router.ExecuteAsync("search_in_files", new Dictionary<string, object>(), CancellationToken.None);

            Assert.That(result, Is.EqualTo(expectedResult));
        }

        [Test]
        public async Task ExecuteAsync_BuiltInTool_ReceivesTheProgressSink()
        {
            var progress = new Mock<IProgress<ToolActivityEvent>>().Object;
            _builtInFactoryMock.Setup(f => f.ToolExists("csharp_script")).Returns(true);

            await _router.ExecuteAsync("csharp_script", new Dictionary<string, object>(), CancellationToken.None, progress);

            _builtInFactoryMock.Verify(
                f => f.ExecuteAsync("csharp_script", It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>(), It.IsAny<LMLocal.Application.Tool.ToolExecutionBudget>(), progress),
                Times.Once);
        }

        [Test]
        public async Task ExecuteAsync_ExecutesMcpTool()
        {
            McpDynamicTool expectedMcpTool = McpTool("server1", "external_tool");

            _builtInFactoryMock.Setup(f => f.ToolExists(expectedMcpTool.ToolName)).Returns(false);
            GivenMcpTool(expectedMcpTool);

            var result = await _router.ExecuteAsync(expectedMcpTool.ToolName, new Dictionary<string, object>(), CancellationToken.None);

            Assert.That(result, Is.EqualTo("mcp_result"));
        }

        [Test]
        public async Task ExecuteAsync_NameOfBothSources_GoesToTheBuiltInTool()
        {
            _builtInFactoryMock.Setup(f => f.ToolExists("run_command")).Returns(true);
            _builtInFactoryMock.Setup(f => f.GetToolAccessLevel("run_command")).Returns(ToolAccessLevel.ReadOnly);
            _mcpToolManagerMock.Setup(m => m.ToolExists("run_command")).Returns(true);

            await _router.ExecuteAsync("run_command", new Dictionary<string, object>(), CancellationToken.None);

            _mcpToolManagerMock.Verify(m => m.GetTool(It.IsAny<string>()), Times.Never);
        }

        [Test]
        public async Task ExecuteAsync_BuiltInAndMcpToolOfOneServerName_EachRunsByItsOwnName()
        {
            McpDynamicTool mcpTool = McpTool("github", "run_command");

            _builtInFactoryMock.Setup(f => f.ToolExists("run_command")).Returns(true);
            _builtInFactoryMock.Setup(f => f.GetToolAccessLevel("run_command")).Returns(ToolAccessLevel.ReadOnly);
            _builtInFactoryMock.Setup(f => f.ExecuteAsync(
                    "run_command",
                    It.IsAny<Dictionary<string, object>>(),
                    It.IsAny<CancellationToken>(),
                    It.IsAny<LMLocal.Application.Tool.ToolExecutionBudget>(),
                    It.IsAny<IProgress<ToolActivityEvent>>()))
                .ReturnsAsync("built_in_result");
            GivenMcpTool(mcpTool);

            object builtIn = await _router.ExecuteAsync("run_command", new Dictionary<string, object>(), CancellationToken.None);
            object mcp = await _router.ExecuteAsync(mcpTool.ToolName, new Dictionary<string, object>(), CancellationToken.None);

            Assert.That(builtIn, Is.EqualTo("built_in_result"));
            Assert.That(mcp, Is.EqualTo("mcp_result"));
        }

        [Test]
        public void ExecuteAsync_NameOfNoSource_Throws()
        {
            Assert.ThrowsAsync<ArgumentException>(
                () => _router.ExecuteAsync("unknown_tool", new Dictionary<string, object>(), CancellationToken.None));
        }

        [Test]
        public void GetUnavailableReason_OldMcpName_GivesTheNewName()
        {
            _builtInFactoryMock.Setup(f => f.ToolExists("search")).Returns(false);
            GivenMcpToolsOfServerToolName("search", McpTool("docs", "search"));

            string reason = _router.GetUnavailableReason("search");

            Assert.That(reason, Is.EqualTo("Tool 'search' is now named 'mcp__docs__search'. Call it by that name."));
        }

        [Test]
        public void GetUnavailableReason_OldMcpNameOfTwoServers_ListsEveryName()
        {
            _builtInFactoryMock.Setup(f => f.ToolExists("search")).Returns(false);
            GivenMcpToolsOfServerToolName("search", McpTool("docs", "search"), McpTool("wiki", "search"));

            string reason = _router.GetUnavailableReason("search");

            Assert.That(reason, Is.EqualTo(
                "Tool 'search' has several MCP tools: 'mcp__docs__search', 'mcp__wiki__search'. Call it by one of those names."));
        }

        [Test]
        public void GetUnavailableReason_OldMcpNameAfterAToolThatDiffersInCase_GivesTheHashedName()
        {
            McpDynamicTool tool = McpTool("docs", "search", sharesName: true);
            _builtInFactoryMock.Setup(f => f.ToolExists("mcp__docs__search")).Returns(false);
            GivenMcpToolsOfServerToolName("mcp__docs__search", tool);

            Assert.That(_router.GetUnavailableReason("mcp__docs__search"), Does.Contain("'mcp__docs__search_868e475b'"));
        }

        [Test]
        public void GetUnavailableReason_BuiltInToolsOff_StillGivesTheNewName()
        {
            _settingsManagerMock.SetupGet(s => s.Current).Returns(new AppSettings { EnableAiTools = false });
            _builtInFactoryMock.Setup(f => f.ToolExists("search")).Returns(true);
            GivenMcpToolsOfServerToolName("search", McpTool("docs", "search"));

            Assert.That(_router.GetUnavailableReason("search"),
                Is.EqualTo("Tool 'search' is now named 'mcp__docs__search'. Call it by that name."));
        }

        [Test]
        public void GetUnavailableReason_BuiltInToolName_GivesNoMcpHint()
        {
            _builtInFactoryMock.Setup(f => f.ToolExists("run_command")).Returns(true);
            GivenMcpToolsOfServerToolName("run_command", McpTool("github", "run_command"));

            Assert.That(_router.GetUnavailableReason("run_command"), Is.Null);
        }

        [Test]
        public void GetProcessingMessage_UsesBuiltInFactory()
        {
            _builtInFactoryMock.Setup(f => f.ToolExists("search_in_files")).Returns(true);
            _builtInFactoryMock.Setup(f => f.GetProcessingMessage("search_in_files", It.IsAny<Dictionary<string, object>>()))
                .Returns("Searching...");

            var message = _router.GetProcessingMessage("search_in_files", new Dictionary<string, object>());

            Assert.That(message, Is.EqualTo("Searching..."));
        }

        [Test]
        public void Messages_McpToolAndAgentOfOneName_DescribeTheMcpToolThatRuns()
        {
            McpDynamicTool tool = McpTool("docs", "search");
            GivenMcpTool(tool);
            _subAgentsToolSourceMock.Setup(s => s.ToolExists(tool.ToolName)).Returns(true);
            _subAgentsToolSourceMock.Setup(s => s.GetDisplayName(tool.ToolName)).Returns("Agent");

            Assert.That(_router.GetProcessingMessage(tool.ToolName, new Dictionary<string, object>()), Is.EqualTo("Executing tool 'search' (docs)..."));
            Assert.That(_router.GetCompletionMessage(tool.ToolName, null), Is.EqualTo("Tool 'search' (docs) execution completed."));
        }

        [Test]
        public void GetToolLabel_McpToolGoesByItsServer_OthersByTheirName()
        {
            McpDynamicTool tool = McpTool("docs", "search");
            GivenMcpTool(tool);

            Assert.That(_router.GetToolLabel(tool.ToolName), Is.EqualTo("'search' (docs)"));
            Assert.That(_router.GetToolLabel("read_file_lines"), Is.EqualTo("'read_file_lines'"));
        }

        [Test]
        public void GetProcessingMessage_McpTool_ShowsTheServersOwnNameAndTheServer()
        {
            McpDynamicTool tool = McpTool("docs", "search");
            GivenMcpTool(tool);

            var message = _router.GetProcessingMessage(tool.ToolName, new Dictionary<string, object>());

            Assert.That(message, Is.EqualTo("Executing tool 'search' (docs)..."));
        }

        [Test]
        public void GetProcessingMessage_UsesSubAgentDisplayName()
        {
            _builtInFactoryMock.Setup(f => f.ToolExists("researcher")).Returns(false);
            _mcpToolManagerMock.Setup(m => m.ToolExists("researcher")).Returns(false);
            _subAgentsToolSourceMock.Setup(s => s.ToolExists("researcher")).Returns(true);
            _subAgentsToolSourceMock.Setup(s => s.GetDisplayName("researcher")).Returns("Researcher");

            var message = _router.GetProcessingMessage("researcher", new Dictionary<string, object>());

            Assert.That(message, Is.EqualTo("Running Researcher..."));
        }

        [Test]
        public void GetCompletionMessage_UsesBuiltInFactory()
        {
            _builtInFactoryMock.Setup(f => f.ToolExists("search_in_files")).Returns(true);
            _builtInFactoryMock.Setup(f => f.GetCompletionMessage("search_in_files", It.IsAny<object>()))
                .Returns("Search completed.");

            var message = _router.GetCompletionMessage("search_in_files", null);

            Assert.That(message, Is.EqualTo("Search completed."));
        }

        [Test]
        public void GetCompletionMessage_McpTool_ShowsTheServersOwnNameAndTheServer()
        {
            McpDynamicTool tool = McpTool("docs", "search");
            GivenMcpTool(tool);

            var message = _router.GetCompletionMessage(tool.ToolName, null);

            Assert.That(message, Is.EqualTo("Tool 'search' (docs) execution completed."));
        }

        [Test]
        public void ToolExists_ExcludesBuiltInWhenDisabled()
        {
            // Disable built-in tools
            var settings = new AppSettings { EnableAiTools = false };
            _settingsManagerMock.SetupGet(s => s.Current).Returns(settings);

            _builtInFactoryMock.Setup(f => f.ToolExists("search_in_files")).Returns(true);
            _mcpToolManagerMock.Setup(m => m.ToolExists("search_in_files")).Returns(false);

            var exists = _router.ToolExists("search_in_files");

            Assert.That(exists, Is.False);
        }

        [Test]
        public void ToolExists_FindsMcpWhenBuiltInDisabled()
        {
            // Disable built-in tools
            var settings = new AppSettings { EnableAiTools = false };
            _settingsManagerMock.SetupGet(s => s.Current).Returns(settings);

            _builtInFactoryMock.Setup(f => f.ToolExists("external_tool")).Returns(false);
            _mcpToolManagerMock.Setup(m => m.ToolExists("external_tool")).Returns(true);

            var exists = _router.ToolExists("external_tool");

            Assert.That(exists, Is.True);
        }

        [Test]
        public void ExecuteAsync_ThrowsForBuiltInWhenDisabled()
        {
            // Disable built-in tools
            var settings = new AppSettings { EnableAiTools = false };
            _settingsManagerMock.SetupGet(s => s.Current).Returns(settings);

            _builtInFactoryMock.Setup(f => f.ToolExists("search_in_files")).Returns(true);
            _mcpToolManagerMock.Setup(m => m.ToolExists("search_in_files")).Returns(false);

            Assert.ThrowsAsync<ArgumentException>(
                () => _router.ExecuteAsync("search_in_files", new Dictionary<string, object>(), CancellationToken.None));
        }

        [Test]
        public void ToolExists_ChecksSubAgentsAfterMcp()
        {
            _subAgentsToolSourceMock.Setup(s => s.ToolExists("researcher")).Returns(true);

            Assert.That(_router.ToolExists("researcher"), Is.True);
        }

        [Test]
        public void ExecuteAsync_ExecutesSubAgent()
        {
            var expectedResult = new SubAgentsRunResponse { Success = true, Content = "done" };

            _subAgentsToolSourceMock.Setup(s => s.ToolExists("researcher")).Returns(true);
            _subAgentsToolSourceMock.Setup(s => s.ExecuteAsync("researcher", It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>(), It.IsAny<IProgress<ToolActivityEvent>>(), It.IsAny<LMLocal.Application.Usage.UsageCallContext>()))
                .ReturnsAsync(expectedResult);

            var result = _router.ExecuteAsync("researcher", new Dictionary<string, object>(), CancellationToken.None).GetAwaiter().GetResult();

            Assert.That(result, Is.SameAs(expectedResult));
        }

        [Test]
        public void GetCompletionMessage_UsesSubAgent()
        {
            _subAgentsToolSourceMock.Setup(s => s.ToolExists("researcher")).Returns(true);
            _subAgentsToolSourceMock.Setup(s => s.GetToolTimeout("researcher")).Returns((TimeSpan?)null);
            _subAgentsToolSourceMock.Setup(s => s.GetDisplayName("researcher")).Returns("Researcher");

            var message = _router.GetCompletionMessage(
                "researcher",
                new SubAgentsRunResponse
                {
                    Success = true,
                    Content = new string('a', 300),
                    Rounds = 3,
                    CompletionTokens = 1400,
                    DurationMs = 2100,
                    TokensPerSecond = 45.0
                });

            Assert.That(message, Is.EqualTo("Done (3 steps) • 100 result · 45.0 t/s · 2.1s"));
        }

        [Test]
        public void GetCompletionMessage_SubAgent_EmptyContent_OmitsResultSize()
        {
            _subAgentsToolSourceMock.Setup(s => s.ToolExists("researcher")).Returns(true);
            _subAgentsToolSourceMock.Setup(s => s.GetDisplayName("researcher")).Returns("Researcher");

            var message = _router.GetCompletionMessage(
                "researcher",
                new SubAgentsRunResponse
                {
                    Success = true,
                    Content = string.Empty,
                    Rounds = 3,
                    CompletionTokens = null,
                    DurationMs = 2100
                });

            Assert.That(message, Is.EqualTo("Done (3 steps) • 2.1s"));
        }

        [Test]
        public void GetCompletionMessage_SubAgent_WithoutMeasuredSpeed_OmitsSpeed()
        {
            _subAgentsToolSourceMock.Setup(s => s.ToolExists("researcher")).Returns(true);
            _subAgentsToolSourceMock.Setup(s => s.GetDisplayName("researcher")).Returns("Researcher");

            var message = _router.GetCompletionMessage(
                "researcher",
                new SubAgentsRunResponse
                {
                    Success = true,
                    Content = new string('a', 300),
                    Rounds = 3,
                    CompletionTokens = 1400,
                    DurationMs = 2100,
                    TokensPerSecond = 0
                });

            Assert.That(message, Is.EqualTo("Done (3 steps) • 100 result · 2.1s"));
        }

        [Test]
        public void GetCompletionMessage_SubAgent_ResultSizeComesFromContent()
        {
            _subAgentsToolSourceMock.Setup(s => s.ToolExists("researcher")).Returns(true);
            _subAgentsToolSourceMock.Setup(s => s.GetDisplayName("researcher")).Returns("Researcher");

            var message = _router.GetCompletionMessage(
                "researcher",
                new SubAgentsRunResponse
                {
                    Success = true,
                    Content = new string('a', 4200),
                    Rounds = 3,
                    CompletionTokens = 10,
                    DurationMs = 2100,
                    TokensPerSecond = 0
                });

            Assert.That(message, Is.EqualTo("Done (3 steps) • 1.4k result · 2.1s"));
        }

        [Test]
        public void GetCompletionMessage_SubAgent_WithoutCompletionTokens_KeepsSpeed()
        {
            _subAgentsToolSourceMock.Setup(s => s.ToolExists("researcher")).Returns(true);
            _subAgentsToolSourceMock.Setup(s => s.GetDisplayName("researcher")).Returns("Researcher");

            var message = _router.GetCompletionMessage(
                "researcher",
                new SubAgentsRunResponse
                {
                    Success = true,
                    Content = "ok",
                    Rounds = 3,
                    CompletionTokens = null,
                    DurationMs = 2100,
                    TokensPerSecond = 45.0
                });

            Assert.That(message, Is.EqualTo("Done (3 steps) • 1 result · 45.0 t/s · 2.1s"));
        }

        [Test]
        public void GetToolTimeout_ForSubAgent_ReturnsSourceTimeout()
        {
            var expected = TimeSpan.FromSeconds(125);
            _subAgentsToolSourceMock.Setup(s => s.ToolExists("researcher")).Returns(true);
            _subAgentsToolSourceMock.Setup(s => s.GetToolTimeout("researcher")).Returns(expected);

            var result = _router.GetToolTimeout("researcher");

            Assert.That(result, Is.EqualTo(expected));
        }

        [Test]
        public void GetToolTimeout_ForBuiltIn_ReturnsNull()
        {
            _builtInFactoryMock.Setup(f => f.ToolExists("search_in_files")).Returns(true);

            var result = _router.GetToolTimeout("search_in_files");

            Assert.That(result, Is.Null);
        }
    }
}
