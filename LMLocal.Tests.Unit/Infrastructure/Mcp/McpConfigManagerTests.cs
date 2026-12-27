using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.Mcp;
using LMLocal.Tests.Unit.Infrastructure;
using Moq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Mcp
{
    /// <summary>
    /// Reading and writing mcp.json: the approval mode of a file that predates the setting, and the single-key write that
    /// "Always allow" performs.
    /// </summary>
    [TestFixture]
    public class McpConfigManagerTests
    {
        private InMemoryFileSystem _fileSystem;
        private string _filePath;
        private McpConfigManager _manager;

        [SetUp]
        public void SetUp()
        {
            _fileSystem = new InMemoryFileSystem();

            var settings = new Mock<ISettingsManager>();
            settings.Setup(s => s.LocalAppDataFolder).Returns("LMLocalChat");
            settings.Setup(s => s.LocalAppMcpFileName).Returns("mcp.json");

            _filePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LMLocalChat",
                "mcp.json");

            _manager = new McpConfigManager(_fileSystem, settings.Object);
        }

        private void Seed(string content)
        {
            _fileSystem.WriteAllBytesAsync(_filePath, System.Text.Encoding.UTF8.GetBytes(content)).GetAwaiter().GetResult();
        }

        private string Read()
        {
            return _fileSystem.ReadAllText(_filePath);
        }

        private const string TwoServers =
            "{\"EnableMcp\":true,\"McpServersJson\":\"{\\\"mcpServers\\\":{\\\"github\\\":{\\\"type\\\":\\\"http\\\",\\\"url\\\":\\\"https://example.com/mcp\\\"},\\\"files\\\":{\\\"type\\\":\\\"stdio\\\",\\\"command\\\":\\\"files.exe\\\",\\\"permissions\\\":{\\\"write_file\\\":\\\"disable\\\"}}}}\"}";

        [Test]
        public async Task Get_WithoutAFile_Asks()
        {
            var config = await _manager.GetAsync();

            Assert.That(config.McpApprovalMode, Is.EqualTo(ToolApprovalModes.Ask), "a new installation asks on the first card");
        }

        [Test]
        public async Task Get_FileWithoutTheMode_KeepsTheOldBehaviour()
        {
            Seed(TwoServers);

            var config = await _manager.GetAsync();

            Assert.That(config.McpApprovalMode, Is.EqualTo(ToolApprovalModes.Allow), "every tool ran without a card there");
            Assert.That(config.EnableMcp, Is.True);
        }

        [TestCase("session")]
        [TestCase("allow")]
        [TestCase("ask")]
        public async Task Get_FileWithTheMode_ReturnsIt(string mode)
        {
            Seed("{\"EnableMcp\":true,\"McpApprovalMode\":\"" + mode + "\"}");

            var config = await _manager.GetAsync();

            Assert.That(config.McpApprovalMode, Is.EqualTo(mode));
        }

        [Test]
        public async Task Get_UnknownMode_Asks()
        {
            Seed("{\"EnableMcp\":true,\"McpApprovalMode\":\"whatever\"}");

            var config = await _manager.GetAsync();

            Assert.That(config.McpApprovalMode, Is.EqualTo(ToolApprovalModes.Ask));
        }

        [Test]
        public async Task Get_BrokenFile_Asks()
        {
            Seed("{not json at all");

            var config = await _manager.GetAsync();

            Assert.That(config.McpApprovalMode, Is.EqualTo(ToolApprovalModes.Ask));
        }

        [Test]
        public async Task SetToolPermission_ChangesOneKeyAndKeepsTheRest()
        {
            Seed(TwoServers);

            await _manager.SetToolPermissionAsync("github", "create_issue", "allow");

            var config = await _manager.GetAsync();
            var servers = config.GetServersConfig().Servers;

            Assert.That(config.EnableMcp, Is.True, "the enable flag is untouched");
            Assert.That(servers["github"].Permissions["create_issue"], Is.EqualTo("allow"));
            Assert.That(servers["files"].Permissions["write_file"], Is.EqualTo("disable"), "another server keeps its permissions");
            Assert.That(servers["files"].Command, Is.EqualTo("files.exe"));
            Assert.That(servers["github"].Url, Is.EqualTo("https://example.com/mcp"));
        }

        [Test]
        public async Task SetToolPermission_ToolThatDiffersInCase_KeepsItsOwnPermission()
        {
            Seed(TwoServers);

            await _manager.SetToolPermissionAsync("files", "Write_File", "allow");

            var permissions = (await _manager.GetAsync()).GetServersConfig().Servers["files"].Permissions;
            Assert.That(permissions, Is.EquivalentTo(new Dictionary<string, string> { ["write_file"] = "disable", ["Write_File"] = "allow" }));
        }

        [Test]
        public void Update_ServerNamesThatDifferOnlyInCase_AreRejected()
        {
            McpConfigFile config = FakeMcpServers.Config(FakeMcpServers.Server("docs"), FakeMcpServers.Server("Docs"));

            var error = Assert.ThrowsAsync<InvalidOperationException>(async () => await _manager.UpdateAsync(config));

            Assert.That(error.Message, Does.Contain("'Docs'"));
            Assert.That(_fileSystem.FileExists(_filePath), Is.False);
        }

        [Test]
        public async Task Update_OneOfTwoServersThatDifferOnlyInCaseIsDisabled_IsStored()
        {
            McpConfigFile config = FakeMcpServers.Config(FakeMcpServers.DisabledServer("Docs"), FakeMcpServers.Server("docs"));

            await _manager.UpdateAsync(config);

            Assert.That((await _manager.GetAsync()).McpServersJson, Is.EqualTo(config.McpServersJson));
        }

        [Test]
        public async Task SetToolPermission_EnabledServerOfTwoThatDifferOnlyInCase_ChangesOnlyIt()
        {
            Seed(FakeMcpServers.Config(FakeMcpServers.DisabledServer("Docs"), FakeMcpServers.Server("docs")).ToJson());

            await _manager.SetToolPermissionAsync("docs", "search", "allow");

            var servers = (await _manager.GetAsync()).GetServersConfig().Servers;
            Assert.That(servers["docs"].Permissions["search"], Is.EqualTo("allow"));
            Assert.That(servers["Docs"].Permissions, Is.Empty, "the disabled server keeps its permissions");
        }

        [TestCase("{\"mcpServers\":{\"docs\":{\"url\":\"https://a\"},\"Docs\":{\"url\":\"https://b\"}}}")]
        [TestCase("{\"mcpServers\":{\"docs\":{\"type\":\"http\"}}}")]
        [TestCase("{ broken")]
        public async Task Update_WithMcpOff_StoresAListThatWouldBeRejected(string servers)
        {
            await _manager.UpdateAsync(new McpConfigFile { EnableMcp = false, McpServersJson = servers });

            McpConfigFile stored = await _manager.GetAsync();
            Assert.That(stored.EnableMcp, Is.False);
            Assert.That(stored.McpServersJson, Is.EqualTo(servers));
        }

        [Test]
        public async Task Update_ListWithAComment_IsStored()
        {
            const string servers = "{\n  // my server\n  \"mcpServers\": { \"docs\": { \"url\": \"https://a\" } }\n}";

            await _manager.UpdateAsync(new McpConfigFile { EnableMcp = true, McpServersJson = servers });

            Assert.That((await _manager.GetAsync()).McpServersJson, Is.EqualTo(servers));
        }

        [Test]
        public async Task SetToolPermission_KeepsTheModeAndFillsItWhenMissing()
        {
            Seed(TwoServers);

            await _manager.SetToolPermissionAsync("github", "create_issue", "allow");

            var written = JObject.Parse(Read());

            Assert.That((string)written["McpApprovalMode"], Is.EqualTo(ToolApprovalModes.Allow),
                "the file that had no value keeps the behaviour it had");
        }

        [Test]
        public async Task SetToolPermission_PreservesTheFormattingOfTheServerList()
        {
            const string indented =
                "{\"EnableMcp\":true,\"McpServersJson\":\"{\\r\\n  \\\"mcpServers\\\": {\\r\\n    \\\"github\\\": {\\r\\n      \\\"type\\\": \\\"http\\\",\\r\\n      \\\"url\\\": \\\"https://example.com/mcp\\\"\\r\\n    }\\r\\n  }\\r\\n}\"}";
            Seed(indented);

            await _manager.SetToolPermissionAsync("github", "create_issue", "allow");

            var serversJson = (string)JObject.Parse(Read())["McpServersJson"];

            Assert.That(serversJson, Does.Contain("\n"), "an indented list stays indented");
        }

        [Test]
        public async Task SetToolPermission_KeepsStringsShapedLikeDates()
        {
            const string servers =
                "// my servers\n{\"mcpServers\":{\"docs\":{\"command\":\"docs.exe\",\"args\":[\"2025-11-25T10:00:00.000Z\"],\"env\":{\"SINCE\":\"2025-11-25T10:00:00+05:00\"}}}}";
            await _manager.UpdateAsync(new McpConfigFile { EnableMcp = true, McpServersJson = servers });

            await _manager.SetToolPermissionAsync("docs", "search", "allow");

            McpServerConfig docs = (await _manager.GetAsync()).GetServersConfig().Servers["docs"];
            Assert.That(docs.Args, Is.EqualTo(new[] { "2025-11-25T10:00:00.000Z" }));
            Assert.That(docs.Env["SINCE"], Is.EqualTo("2025-11-25T10:00:00+05:00"));
            Assert.That(docs.Permissions["search"], Is.EqualTo("allow"));
        }

        [Test]
        public async Task SetToolPermission_UnknownServer_WritesNothing()
        {
            Seed(TwoServers);
            string before = Read();

            await _manager.SetToolPermissionAsync("gitlab", "create_issue", "allow");

            Assert.That(Read(), Is.EqualTo(before));
        }

        [Test]
        public async Task SetToolPermission_WithoutAFile_WritesNothing()
        {
            await _manager.SetToolPermissionAsync("github", "create_issue", "allow");

            Assert.That(_fileSystem.FileExists(_filePath), Is.False);
        }
    }
}
