using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Tool;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.Mcp;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Mcp
{
    /// <summary>
    /// The approval rules together with the real tool manager and <c>mcp.json</c>: whatever name the model calls a tool by, the
    /// permission is read and written under the name the server gave it.
    /// </summary>
    [TestFixture]
    public class McpToolApprovalFlowTests
    {
        private McpToolManager _tools;
        private McpConfigManager _config;
        private McpToolApprovalRules _rules;

        [SetUp]
        public void SetUp()
        {
            var settings = new Mock<ISettingsManager>();
            settings.SetupGet(s => s.RequestTimeoutSeconds).Returns(30);
            settings.Setup(s => s.LocalAppDataFolder).Returns("LMLocalChat");
            settings.Setup(s => s.LocalAppMcpFileName).Returns("mcp.json");

            _tools = new McpToolManager(new FakeMcpServers().Add("docs", "search", "fetch"), settings.Object);
            _config = new McpConfigManager(new InMemoryFileSystem(), settings.Object);
            _rules = new McpToolApprovalRules(_tools, _config);
        }

        private async Task ConnectAsync(params string[] permissions)
        {
            await _config.UpdateAsync(FakeMcpServers.Config(FakeMcpServers.Server("docs", permissions)));
            await _tools.RefreshServersAsync(await _config.GetAsync(), CancellationToken.None);
        }

        private Task<ToolApprovalRequirement> RequirementAsync(string tool)
        {
            string description = FakeMcpServers.DescriptionOf("docs", tool);
            string modelName = _tools.GetMcpToolDefinitions().Single(d => d.Description == description).Name;
            return _rules.GetRequirementAsync(modelName);
        }

        [Test]
        public async Task Card_ShowsTheServerAndItsOwnToolName()
        {
            await ConnectAsync();

            ToolApprovalRequirement requirement = await RequirementAsync("search");

            Assert.That(requirement.Required, Is.True);
            Assert.That(requirement.ServerName, Is.EqualTo("docs"));
            Assert.That(requirement.ToolName, Is.EqualTo("search"));
            Assert.That(requirement.AllowedByConfig, Is.False);
        }

        [Test]
        public async Task SavedAllow_AppliesToThatToolOnly()
        {
            await ConnectAsync("search=allow");

            Assert.That((await RequirementAsync("search")).AllowedByConfig, Is.True);
            Assert.That((await RequirementAsync("fetch")).AllowedByConfig, Is.False);
        }

        [Test]
        public async Task AlwaysAllow_IsStoredUnderTheServersNameAndAppliesToTheNextCall()
        {
            await ConnectAsync();
            ToolApprovalRequirement first = await RequirementAsync("search");

            await _rules.SetAlwaysAllowAsync(first);

            McpServerConfig saved = (await _config.GetAsync()).GetServersConfig().Servers["docs"];
            Assert.That(saved.Permissions.Keys, Is.EqualTo(new[] { "search" }));
            Assert.That(saved.Permissions["search"], Is.EqualTo(McpToolApprovalRules.AllowPermission));
            Assert.That((await RequirementAsync("search")).AllowedByConfig, Is.True);
        }
    }
}
