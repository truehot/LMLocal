using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.Mcp;
using LMLocal.Infrastructure.WebView.Controllers;
using LMLocal.Infrastructure.WebView.Models;
using LMLocal.Tests.Unit.Infrastructure.Mcp;
using Moq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.WebView
{
    /// <summary>The MCP dialog: Discover Tools reports every server on its own, and Save stores the configuration and reconnects.</summary>
    [TestFixture]
    public class McpControllerTests
    {
        private FakeMcpServers _servers;
        private McpToolManager _tools;
        private Mock<IMcpConfigManager> _config;
        private McpController _controller;

        [SetUp]
        public void SetUp()
        {
            _servers = new FakeMcpServers().Add("docs", "search").Add("wiki", "lookup");
            _config = new Mock<IMcpConfigManager>();

            var settings = new Mock<ISettingsManager>();
            settings.SetupGet(s => s.RequestTimeoutSeconds).Returns(30);

            _tools = new McpToolManager(_servers, settings.Object);
            _controller = new McpController(_config.Object, _tools, settings.Object);
        }

        private async Task<McpTestConnectionResponse> DiscoverAsync(string payload)
        {
            return (await _controller.TestMcpConnectionAsync(payload)).FromJson<McpTestConnectionResponse>();
        }

        [Test]
        public async Task Discover_ShowsTheServersOwnToolNames()
        {
            McpTestConnectionResponse response = await DiscoverAsync(FakeMcpServers.Config(FakeMcpServers.Server("docs")).ToJson());

            Assert.That(response.HasSuccesses, Is.True);
            Assert.That(response.HasErrors, Is.False);
            DiscoveredTool tool = response.Servers.Single().Tools.Single();
            Assert.That(tool.Name, Is.EqualTo("search"));
            Assert.That(tool.ModelName, Is.EqualTo("mcp__docs__search"));
            Assert.That(tool.Description, Is.EqualTo("search on docs"));
        }

        [Test]
        public async Task Discover_ModelNames_AreTheOnesTheModelGets()
        {
            _servers.Add("files", "Read", "read", "list.all");
            McpConfigFile config = FakeMcpServers.Config(FakeMcpServers.Server("files"));

            McpTestConnectionResponse response = await DiscoverAsync(config.ToJson());
            await _tools.RefreshServersAsync(config, CancellationToken.None);

            Assert.That(response.Servers.Single().Tools.Select(t => t.ModelName),
                Is.EquivalentTo(_tools.GetMcpToolDefinitions().Select(d => d.Name)));
        }

        [Test]
        public async Task GetConfig_ListsTheServersThatAreNotConnected()
        {
            McpConfigFile config = FakeMcpServers.Config(FakeMcpServers.Server("docs"), FakeMcpServers.Server("wiki"));
            _config.Setup(c => c.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(config);
            _servers.Fail("wiki", "initialize");
            await _tools.RefreshServersAsync(config, CancellationToken.None);

            JObject result = JObject.Parse(await _controller.GetMcpConfigAsync());

            Assert.That((bool)result["EnableMcp"], Is.True);
            Assert.That((string)result["McpServersJson"], Is.EqualTo(config.McpServersJson));
            Assert.That(result["ConnectionErrors"].Select(e => (string)e).Single(), Does.StartWith("wiki: ").And.Contain("wiki is down"));
        }

        [Test]
        public async Task Discover_FailingServer_DoesNotHideTheOther()
        {
            _servers.Fail("docs", "initialize");

            McpTestConnectionResponse response = await DiscoverAsync(
                FakeMcpServers.Config(FakeMcpServers.Server("docs"), FakeMcpServers.Server("wiki")).ToJson());

            Assert.That(response.HasErrors, Is.True);
            Assert.That(response.HasSuccesses, Is.True);
            Assert.That(response.Servers.Single(s => s.ServerName == "docs").Error, Does.Contain("docs is down"));
            Assert.That(response.Servers.Single(s => s.ServerName == "wiki").Tools.Single().Name, Is.EqualTo("lookup"));
        }

        [Test]
        public async Task Discover_WithoutAPayloadOrServers_ReturnsAnError()
        {
            Assert.That((await DiscoverAsync(null)).Error, Is.Not.Empty.And.Not.Null);
            Assert.That((await DiscoverAsync(FakeMcpServers.Config().ToJson())).Error, Is.Not.Empty.And.Not.Null);
            Assert.That(_servers.Requests, Is.Empty);
        }

        [Test]
        public async Task Discover_ServersThatDifferOnlyInCase_ContactTheFirstOnly()
        {
            McpTestConnectionResponse response = await DiscoverAsync(
                FakeMcpServers.Config(FakeMcpServers.Server("Docs"), FakeMcpServers.Server("docs")).ToJson());

            Assert.That(response.HasErrors, Is.True);
            Assert.That(response.HasSuccesses, Is.True);
            Assert.That(response.Servers.Single(s => s.ServerName == "Docs").Tools.Single().Name, Is.EqualTo("search"));
            Assert.That(response.Servers.Single(s => s.ServerName == "docs").Error, Is.EqualTo(McpToolNames.NameCaseConflictMessage));
            Assert.That(_servers.Requests.Count(r => r == "docs initialize"), Is.EqualTo(1), "the second server would never be used");
        }

        [Test]
        public async Task Discover_DisabledServerOfTwoThatDifferOnlyInCase_ReportsNoError()
        {
            McpTestConnectionResponse response = await DiscoverAsync(
                FakeMcpServers.Config(FakeMcpServers.DisabledServer("Docs"), FakeMcpServers.Server("docs")).ToJson());

            Assert.That(response.HasErrors, Is.False);
            Assert.That(response.Servers.Single(s => s.ServerName == "docs").Tools.Single().Name, Is.EqualTo("search"));
        }

        private async Task<JObject> SaveAsync(string json)
        {
            return JObject.Parse(await _controller.UpdateMcpConfigAsync(json));
        }

        [Test]
        public async Task Save_StoresTheConfigurationAndConnects()
        {
            string json = FakeMcpServers.Config(FakeMcpServers.Server("docs")).ToJson();

            JObject result = await SaveAsync(json);

            Assert.That((bool)result["success"], Is.True);
            _config.Verify(c => c.UpdateAsync(It.Is<McpConfigFile>(f => f.EnableMcp), It.IsAny<CancellationToken>()), Times.Once);
            Assert.That(_tools.GetMcpToolDefinitions().Select(d => d.Description), Is.EqualTo(new[] { "search on docs" }));
        }

        [Test]
        public async Task Save_RejectedConfiguration_ConnectsNothing()
        {
            _config
                .Setup(c => c.UpdateAsync(It.IsAny<McpConfigFile>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("Invalid server configuration"));

            JObject result = await SaveAsync(FakeMcpServers.Config(FakeMcpServers.Server("docs")).ToJson());

            Assert.That((bool)result["success"], Is.False);
            Assert.That((string)result["error"], Is.EqualTo("Invalid server configuration"), "the dialog shows this text");
            Assert.That(_servers.Requests, Is.Empty);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("{ broken")]
        public async Task Save_UnreadablePayload_ReturnsAnError(string payload)
        {
            JObject result = await SaveAsync(payload);

            Assert.That((bool)result["success"], Is.False);
            Assert.That((string)result["error"], Is.Not.Null.And.Not.Empty);
            _config.Verify(c => c.UpdateAsync(It.IsAny<McpConfigFile>(), It.IsAny<CancellationToken>()), Times.Never);
        }
    }
}
