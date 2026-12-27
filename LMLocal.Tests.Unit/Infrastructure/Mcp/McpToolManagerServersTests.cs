using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.Mcp;
using LMLocal.Infrastructure.Tooling.Mcp.Models;
using Moq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Mcp
{
    /// <summary>
    /// The MCP tools of servers that answer: which tools reach the model, which server a call goes to and what is left after a
    /// refresh. A tool is found by its description, so these tests do not depend on the name the model sees.
    /// </summary>
    [TestFixture]
    public class McpToolManagerServersTests
    {
        private FakeMcpServers _servers;
        private McpToolManager _manager;

        [SetUp]
        public void SetUp()
        {
            _servers = new FakeMcpServers();

            var settings = new Mock<ISettingsManager>();
            settings.SetupGet(s => s.RequestTimeoutSeconds).Returns(30);

            _manager = new McpToolManager(_servers, settings.Object);
        }

        private Task RefreshAsync(params JProperty[] servers)
        {
            return _manager.RefreshServersAsync(FakeMcpServers.Config(servers), CancellationToken.None);
        }

        private string[] Descriptions()
        {
            return _manager.GetMcpToolDefinitions().Select(d => d.Description).ToArray();
        }

        private McpDynamicTool Tool(string server, string tool)
        {
            string description = FakeMcpServers.DescriptionOf(server, tool);
            return _manager.GetTool(_manager.GetMcpToolDefinitions().Single(d => d.Description == description).Name);
        }

        private McpServerStatus Status(string server)
        {
            return _manager.GetServerStatuses().Single(s => s.ServerName == server);
        }

        private static Dictionary<string, object> Query(string value)
        {
            return new Dictionary<string, object> { ["query"] = value };
        }

        [Test]
        public async Task Refresh_ConnectedServer_GivesItsToolsWithTheirParameters()
        {
            _servers.Add("docs", "search", "fetch");

            await RefreshAsync(FakeMcpServers.Server("docs"));

            Assert.That(Descriptions(), Is.EquivalentTo(new[] { "search on docs", "fetch on docs" }));
            ToolParameters parameters = Tool("docs", "search").GetToolInfo().Parameters;
            Assert.That(parameters.Type, Is.EqualTo("object"));
            Assert.That(parameters.Properties["query"].Description, Is.EqualTo("What to find"));
            Assert.That(parameters.Required, Is.EqualTo(new[] { "query" }));
            Assert.That(Status("docs").Status, Is.EqualTo("connected"));
            Assert.That(Status("docs").ToolCount, Is.EqualTo(2));
        }

        [Test]
        public async Task Refresh_EveryDefinition_IsFoundByItsNameInAnyCase()
        {
            _servers.Add("docs", "search", "fetch");

            await RefreshAsync(FakeMcpServers.Server("docs"));

            foreach (ToolDefinition definition in _manager.GetMcpToolDefinitions())
            {
                Assert.That(_manager.ToolExists(definition.Name), Is.True);
                Assert.That(_manager.ToolExists(definition.Name.ToUpperInvariant()), Is.True);
                Assert.That(_manager.GetTool(definition.Name).ToolName, Is.EqualTo(definition.Name));
                Assert.That(_manager.GetTool(definition.Name).GetServerId(), Is.EqualTo("docs"));
            }
        }

        [Test]
        public async Task Refresh_DisabledServer_IsNotContacted()
        {
            _servers.Add("docs", "search").Add("wiki", "lookup");

            await RefreshAsync(FakeMcpServers.Server("docs"), FakeMcpServers.DisabledServer("wiki"));

            Assert.That(Descriptions(), Is.EqualTo(new[] { "search on docs" }));
            Assert.That(_servers.Requests.Any(r => r.StartsWith("wiki ")), Is.False);
        }

        [TestCase("disable")]
        [TestCase("Disable")]
        public async Task Refresh_DisabledTool_IsHidden(string permission)
        {
            _servers.Add("docs", "search", "delete_page");

            await RefreshAsync(FakeMcpServers.Server("docs", "delete_page=" + permission, "search=allow"));

            Assert.That(Descriptions(), Is.EqualTo(new[] { "search on docs" }));
            Assert.That(Status("docs").ToolCount, Is.EqualTo(1));
        }

        [Test]
        public async Task Refresh_ToolDisabledOnOneServer_StaysOnTheOther()
        {
            _servers.Add("docs", "search").Add("wiki", "search");

            await RefreshAsync(FakeMcpServers.Server("docs", "search=disable"), FakeMcpServers.Server("wiki"));

            Assert.That(Descriptions(), Is.EqualTo(new[] { "search on wiki" }));
        }

        [Test]
        public async Task Refresh_McpOff_ContactsNoServer()
        {
            _servers.Add("docs", "search");
            McpConfigFile config = FakeMcpServers.Config(FakeMcpServers.Server("docs"));
            config.EnableMcp = false;

            await _manager.RefreshServersAsync(config, CancellationToken.None);

            Assert.That(_manager.GetMcpToolDefinitions(), Is.Empty);
            Assert.That(_servers.Requests, Is.Empty);
        }

        [TestCase("initialize")]
        [TestCase("tools/list")]
        public async Task Refresh_FailingServer_ReportsTheErrorAndKeepsTheOther(string failingMethod)
        {
            _servers.Add("docs", "search").Add("wiki", "lookup").Fail("wiki", failingMethod);

            await RefreshAsync(FakeMcpServers.Server("wiki"), FakeMcpServers.Server("docs"));

            Assert.That(Descriptions(), Is.EqualTo(new[] { "search on docs" }));
            Assert.That(Status("docs").Status, Is.EqualTo("connected"));
            Assert.That(Status("wiki").Status, Is.EqualTo("error"));
            Assert.That(Status("wiki").ErrorMessage, Does.Contain("wiki is down"));
        }

        [Test]
        public async Task Refresh_ServerWithoutAUrl_IsReportedWithoutARequest()
        {
            await RefreshAsync(new JProperty("docs", new JObject(new JProperty("type", "http"))));

            Assert.That(Status("docs").Status, Is.EqualTo("error"));
            Assert.That(Status("docs").ErrorMessage, Does.Contain("'url'"));
            Assert.That(_servers.Requests, Is.Empty);
        }

        [Test]
        public async Task Refresh_Again_ReplacesTheToolsAndEndsTheOldSession()
        {
            _servers.Add("docs", "search").Add("wiki", "lookup");
            await RefreshAsync(FakeMcpServers.Server("docs"));

            await RefreshAsync(FakeMcpServers.Server("wiki"));

            Assert.That(Descriptions(), Is.EqualTo(new[] { "lookup on wiki" }));
            Assert.That(_manager.GetServerStatuses().Select(s => s.ServerName), Is.EqualTo(new[] { "wiki" }));
            Assert.That(_servers.Requests, Does.Contain("docs DELETE"));
        }

        [Test]
        public async Task Disconnect_RemovesTheToolsOfThatServerOnly()
        {
            _servers.Add("docs", "search").Add("wiki", "lookup");
            await RefreshAsync(FakeMcpServers.Server("docs"), FakeMcpServers.Server("wiki"));

            await _manager.DisconnectAsync("docs", CancellationToken.None);

            Assert.That(Descriptions(), Is.EqualTo(new[] { "lookup on wiki" }));
            Assert.That(_servers.Requests, Does.Contain("docs DELETE"));
            Assert.That(_servers.Requests, Does.Not.Contain("wiki DELETE"));
        }

        [Test]
        public async Task Execute_SendsTheServersOwnToolNameAndTheArguments()
        {
            _servers.Add("docs", "search");
            await RefreshAsync(FakeMcpServers.Server("docs"));

            object result = await Tool("docs", "search").ExecuteAsync(Query("prefix"), CancellationToken.None);

            Assert.That(result, Is.EqualTo("answer of search on docs"));
            FakeMcpCall call = _servers.Calls.Single();
            Assert.That(call.Tool, Is.EqualTo("search"));
            Assert.That((string)call.Arguments["query"], Is.EqualTo("prefix"));
        }

        [Test]
        public async Task Execute_GoesToTheServerOfTheTool()
        {
            _servers.Add("docs", "search").Add("wiki", "lookup");
            await RefreshAsync(FakeMcpServers.Server("docs"), FakeMcpServers.Server("wiki"));

            await Tool("wiki", "lookup").ExecuteAsync(Query("a"), CancellationToken.None);
            await Tool("docs", "search").ExecuteAsync(Query("b"), CancellationToken.None);

            Assert.That(_servers.Calls.Select(c => c.Server + " " + c.Tool), Is.EqualTo(new[] { "wiki lookup", "docs search" }));
        }

        [Test]
        public async Task Execute_ToolError_ThrowsWithItsText()
        {
            _servers.Add("docs", "search");
            await RefreshAsync(FakeMcpServers.Server("docs"));
            _servers.ToolError = "index is locked";
            McpDynamicTool tool = Tool("docs", "search");

            var ex = Assert.ThrowsAsync<InvalidOperationException>(() => tool.ExecuteAsync(Query("a"), CancellationToken.None));

            Assert.That(ex.Message, Does.Contain("index is locked"));
        }

        [Test]
        public void GetTool_UnknownName_Throws()
        {
            Assert.Throws<ArgumentException>(() => _manager.GetTool("search"));
        }

        [Test]
        public async Task TestConnection_ListsTheServersOwnNamesAndConnectsNothing()
        {
            _servers.Add("docs", "search", "delete_page");
            McpServerConfig server = FakeMcpServers.Config(FakeMcpServers.Server("docs", "delete_page=disable")).GetServersConfig().Servers["docs"];

            IReadOnlyList<ToolDefinition> tools = await _manager.TestConnectionAsync(server, CancellationToken.None);

            Assert.That(tools.Select(t => t.Name), Is.EqualTo(new[] { "search", "delete_page" }), "the dialog shows the names used in the permissions, disabled ones too");
            Assert.That(_manager.GetMcpToolDefinitions(), Is.Empty);
            Assert.That(_servers.Requests.Last(), Is.EqualTo("docs DELETE"));
        }

        [Test]
        public void TestConnection_FailingServer_Throws()
        {
            _servers.Add("docs", "search").Fail("docs", "initialize");
            McpServerConfig server = FakeMcpServers.Config(FakeMcpServers.Server("docs")).GetServersConfig().Servers["docs"];

            var ex = Assert.ThrowsAsync<InvalidOperationException>(() => _manager.TestConnectionAsync(server, CancellationToken.None));

            Assert.That(ex.Message, Does.Contain("docs is down"));
        }

        [Test]
        public async Task Refresh_Definitions_AreNamedAfterTheirServer()
        {
            _servers.Add("docs", "search", "fetch");

            await RefreshAsync(FakeMcpServers.Server("docs"));

            Assert.That(
                _manager.GetMcpToolDefinitions().Select(d => d.Name),
                Is.EquivalentTo(new[] { "mcp__docs__search", "mcp__docs__fetch" }));
            Assert.That(Tool("docs", "search").ServerToolName, Is.EqualTo("search"));
        }

        [Test]
        public async Task Refresh_TwoServersWithOneToolName_GiveTwoTools()
        {
            _servers.Add("docs", "search").Add("wiki", "search");

            await RefreshAsync(FakeMcpServers.Server("docs"), FakeMcpServers.Server("wiki"));

            Assert.That(Descriptions(), Is.EquivalentTo(new[] { "search on docs", "search on wiki" }));

            await Tool("docs", "search").ExecuteAsync(Query("a"), CancellationToken.None);
            await Tool("wiki", "search").ExecuteAsync(Query("b"), CancellationToken.None);

            Assert.That(_servers.Calls.Select(c => c.Server + " " + c.Tool), Is.EqualTo(new[] { "docs search", "wiki search" }));
        }

        [Test]
        public async Task Refresh_ToolsThatDifferOnlyInCase_AreBothOfferedAndCalled()
        {
            _servers.Add("docs", "Search", "search", "fetch");

            await RefreshAsync(FakeMcpServers.Server("docs"));

            Assert.That(Descriptions(), Is.EquivalentTo(new[] { "Search on docs", "search on docs", "fetch on docs" }));
            Assert.That(Tool("docs", "fetch").ToolName, Is.EqualTo("mcp__docs__fetch"), "other tools of the server keep plain names");

            await Tool("docs", "Search").ExecuteAsync(Query("a"), CancellationToken.None);
            await Tool("docs", "search").ExecuteAsync(Query("b"), CancellationToken.None);

            Assert.That(_servers.Calls.Select(c => c.Tool), Is.EqualTo(new[] { "Search", "search" }));
        }

        [Test]
        public async Task Refresh_ServersThatDifferOnlyInCase_ConnectTheFirstOnly()
        {
            _servers.Add("docs", "search");

            await RefreshAsync(FakeMcpServers.Server("Docs"), FakeMcpServers.Server("docs"));

            Assert.That(_manager.GetMcpToolDefinitions().Select(d => d.Name), Is.EqualTo(new[] { "mcp__Docs__search" }));
            Assert.That(_servers.Requests.Count(r => r == "docs initialize"), Is.EqualTo(1), "a second connection would never be closed");
            Assert.That(Status("Docs").Status, Is.EqualTo("connected"));
            Assert.That(Status("docs").ErrorMessage, Does.Contain("only in letter case"));
        }

        [Test]
        public async Task Refresh_DisabledServer_DoesNotHideTheOneThatDiffersInCase()
        {
            _servers.Add("docs", "search");

            await RefreshAsync(FakeMcpServers.DisabledServer("Docs"), FakeMcpServers.Server("docs"));

            Assert.That(_manager.GetMcpToolDefinitions().Select(d => d.Name), Is.EqualTo(new[] { "mcp__docs__search" }));
        }

        [Test]
        public async Task FindByFormerName_FindsEveryServerInAnyCase()
        {
            _servers.Add("docs", "search").Add("wiki", "search");

            await RefreshAsync(FakeMcpServers.Server("docs"), FakeMcpServers.Server("wiki"));

            Assert.That(
                _manager.FindByFormerName("SEARCH").Select(t => t.GetServerId()),
                Is.EquivalentTo(new[] { "docs", "wiki" }));
            Assert.That(_manager.FindByFormerName("missing"), Is.Empty);
        }

        [Test]
        public async Task Disconnect_NameInAnyCase_RemovesItsToolsAndStatus()
        {
            _servers.Add("docs", "search").Add("wiki", "lookup");
            await RefreshAsync(FakeMcpServers.Server("docs"), FakeMcpServers.Server("wiki"));

            await _manager.DisconnectAsync("DOCS", CancellationToken.None);

            Assert.That(Descriptions(), Is.EqualTo(new[] { "lookup on wiki" }));
            Assert.That(_manager.GetServerStatuses().Select(s => s.ServerName), Is.EqualTo(new[] { "wiki" }));
            Assert.That(_servers.Requests, Does.Contain("docs DELETE"));
            Assert.That(_servers.Requests, Does.Not.Contain("wiki DELETE"));
        }

        [Test]
        public async Task FindByFormerName_PlainModelNameAfterAToolThatDiffersInCaseAppeared_GivesThatTool()
        {
            _servers.Add("docs", "Search", "search");

            await RefreshAsync(FakeMcpServers.Server("docs"));

            Assert.That(_manager.ToolExists("mcp__docs__search"), Is.False, "the tool is now called by a name with a hash");
            Assert.That(
                _manager.FindByFormerName("mcp__docs__search").Select(t => t.ServerToolName),
                Is.EqualTo(new[] { "search" }));
        }

        [Test]
        public async Task FindByFormerName_HashedModelNameAfterTheOtherToolWentAway_GivesThePlainTool()
        {
            _servers.Add("docs", "Search", "search");
            await RefreshAsync(FakeMcpServers.Server("docs"));
            string formerName = Tool("docs", "search").ToolName;

            _servers.Add("docs", "search");
            await RefreshAsync(FakeMcpServers.Server("docs"));

            Assert.That(
                _manager.FindByFormerName(formerName).Select(t => t.ToolName),
                Is.EqualTo(new[] { "mcp__docs__search" }));
        }

        [Test]
        public async Task FindByFormerName_DisabledToolThatDiffersInCase_IsNotGivenInstead()
        {
            _servers.Add("docs", "Search", "search");

            await RefreshAsync(FakeMcpServers.Server("docs", "search=disable"));

            Assert.That(_manager.FindByFormerName("mcp__docs__search"), Is.Empty);
        }
    }
}
