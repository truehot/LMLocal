using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Tool;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.Mcp;
using LMLocal.Infrastructure.Tooling.Mcp.Abstractions;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Mcp
{
    /// <summary>
    /// What the rules say about a tool call: which server and canonical tool the call belongs to, and which permission the
    /// configuration already carries. The model calls the tool by its prefixed name, the permission stays under the server's.
    /// </summary>
    [TestFixture]
    public class McpToolApprovalRulesTests
    {
        private const string CreateIssue = "mcp__github__create_issue";

        private Mock<IMcpToolManager> _toolManager;
        private Mock<IMcpConfigManager> _configManager;
        private McpToolApprovalRules _rules;

        [SetUp]
        public void SetUp()
        {
            _toolManager = new Mock<IMcpToolManager>();
            _configManager = new Mock<IMcpConfigManager>();

            _configManager
                .Setup(c => c.GetAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new McpConfigFile { EnableMcp = true, McpApprovalMode = ToolApprovalModes.Ask });

            _rules = new McpToolApprovalRules(_toolManager.Object, _configManager.Object);
        }

        private void HasTool(string serverToolName, string serverName = "github")
        {
            string modelName = McpToolNames.Build(serverName, serverToolName);
            _toolManager.Setup(m => m.ToolExists(It.IsAny<string>())).Returns(true);
            _toolManager
                .Setup(m => m.GetTool(It.IsAny<string>()))
                .Returns(new McpDynamicTool(
                    serverName,
                    new ToolDefinition { Name = modelName },
                    serverToolName,
                    (parameters, token) => Task.FromResult<object>(null)));
        }

        private void ConfigWithPermission(string permission, string mode = ToolApprovalModes.Ask)
        {
            _configManager
                .Setup(c => c.GetAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new McpConfigFile
                {
                    EnableMcp = true,
                    McpApprovalMode = mode,
                    McpServersJson = "{\"mcpServers\":{\"github\":{\"type\":\"http\",\"url\":\"https://example.com/mcp\",\"permissions\":{\"create_issue\":\"" + permission + "\"}}}}"
                });
        }

        [Test]
        public async Task ToolThatIsNotOnAServer_NeedsNoApprovalAndReadsNoConfig()
        {
            _toolManager.Setup(m => m.ToolExists(It.IsAny<string>())).Returns(false);

            var requirement = await _rules.GetRequirementAsync("read_file_lines");

            Assert.That(requirement.Required, Is.False);
            _configManager.Verify(c => c.GetAsync(It.IsAny<CancellationToken>()), Times.Never, "a built-in tool costs no file read");
        }

        [Test]
        public async Task McpTool_IsApprovedWithItsServerAndItsOwnName()
        {
            HasTool("create_issue");

            var requirement = await _rules.GetRequirementAsync(CreateIssue);

            Assert.That(requirement.Required, Is.True);
            Assert.That(requirement.ServerName, Is.EqualTo("github"));
            Assert.That(requirement.ToolName, Is.EqualTo("create_issue"), "the card, the journal and the permissions use the server's name");
            Assert.That(requirement.Mode, Is.EqualTo(ToolApprovalModes.Ask));
            Assert.That(requirement.AllowedByConfig, Is.False);
        }

        [Test]
        public async Task AllowPermission_AllowsTheToolWithoutACard()
        {
            HasTool("create_issue");
            ConfigWithPermission("allow");

            var requirement = await _rules.GetRequirementAsync(CreateIssue);

            Assert.That(requirement.AllowedByConfig, Is.True);
        }

        [Test]
        public async Task DisablePermission_IsNotAnAllow()
        {
            HasTool("create_issue");
            ConfigWithPermission("disable");

            var requirement = await _rules.GetRequirementAsync(CreateIssue);

            Assert.That(requirement.AllowedByConfig, Is.False);
        }

        [Test]
        public async Task ModelNameInAnotherCase_IsLookedUpByItsCanonicalName()
        {
            HasTool("create_issue");
            ConfigWithPermission("allow");

            var requirement = await _rules.GetRequirementAsync("MCP__GITHUB__CREATE_ISSUE");

            Assert.That(requirement.ToolName, Is.EqualTo("create_issue"));
            Assert.That(requirement.AllowedByConfig, Is.True, "the permission keys of the file are the canonical names");
        }

        [Test]
        public async Task EveryCall_ReadsTheFileAgain()
        {
            HasTool("create_issue");

            await _rules.GetRequirementAsync(CreateIssue);
            ConfigWithPermission("allow", ToolApprovalModes.Allow);
            var second = await _rules.GetRequirementAsync(CreateIssue);

            Assert.That(second.AllowedByConfig, Is.True, "a permission written by a card applies to the next call");
            Assert.That(second.Mode, Is.EqualTo(ToolApprovalModes.Allow));
            _configManager.Verify(c => c.GetAsync(It.IsAny<CancellationToken>()), Times.Exactly(2));
        }

        [Test]
        public async Task BrokenServerList_DoesNotThrow()
        {
            HasTool("create_issue");
            _configManager
                .Setup(c => c.GetAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new McpConfigFile { EnableMcp = true, McpApprovalMode = ToolApprovalModes.Ask, McpServersJson = "{broken" });

            var requirement = await _rules.GetRequirementAsync(CreateIssue);

            Assert.That(requirement.Required, Is.True);
            Assert.That(requirement.AllowedByConfig, Is.False);
        }

        [Test]
        public async Task SetAlwaysAllow_WritesTheAllowPermission()
        {
            await _rules.SetAlwaysAllowAsync(new ToolApprovalRequirement { ServerName = "github", ToolName = "create_issue" });

            _configManager.Verify(
                c => c.SetToolPermissionAsync("github", "create_issue", McpToolApprovalRules.AllowPermission, It.IsAny<CancellationToken>()),
                Times.Once);
        }
    }
}
