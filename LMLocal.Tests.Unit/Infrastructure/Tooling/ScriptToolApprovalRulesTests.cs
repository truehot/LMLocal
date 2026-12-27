using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Tool;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Infrastructure.Tooling.ConsoleCommands;
using LMLocal.Infrastructure.Tooling.Scripts;
using LMLocal.Infrastructure.WebView.Controllers;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>
    /// Tests of the confirmation rules of <c>csharp_script</c>, of their combination with the MCP rules, and of the
    /// read-folder lines of the Scripts dialog.
    /// </summary>
    [TestFixture]
    public class ScriptToolApprovalRulesTests
    {
        private Mock<IScriptsConfigManager> _config;
        private ScriptsConfigFile _file;

        [SetUp]
        public void SetUp()
        {
            _file = ScriptsConfigFile.CreateDefault();
            _config = new Mock<IScriptsConfigManager>();
            _config.Setup(c => c.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => _file);
            _config.SetupGet(c => c.Current).Returns(() => _file);
        }

        [TestCase(ToolApprovalModes.Ask)]
        [TestCase(ToolApprovalModes.Session)]
        [TestCase(ToolApprovalModes.Allow)]
        public async Task GetRequirement_ScriptTool_CarriesTheModeOfScriptsJson(string mode)
        {
            _file.ApprovalMode = mode;
            var rules = new ScriptToolApprovalRules(_config.Object);

            ToolApprovalRequirement requirement = await rules.GetRequirementAsync(RunCSharpScript.Name);

            Assert.That(requirement.Required, Is.True);
            Assert.That(requirement.Mode, Is.EqualTo(mode));
            Assert.That(requirement.ServerName, Is.EqualTo(ScriptToolApprovalRules.ServerName));
        }

        [Test]
        public async Task GetRequirement_NameInAnotherCase_StillNeedsTheCard()
        {
            var rules = new ScriptToolApprovalRules(_config.Object);

            ToolApprovalRequirement requirement = await rules.GetRequirementAsync("CSharp_Script");

            Assert.That(requirement.Required, Is.True);
            Assert.That(requirement.ToolName, Is.EqualTo(RunCSharpScript.Name));
        }

        [Test]
        public async Task GetRequirement_OtherTool_IsNotRequired()
        {
            var rules = new ScriptToolApprovalRules(_config.Object);

            ToolApprovalRequirement requirement = await rules.GetRequirementAsync("read_file_lines");

            Assert.That(requirement.Required, Is.False);
        }

        [Test]
        public async Task SetAlwaysAllow_SwitchesScriptsToAllow()
        {
            var rules = new ScriptToolApprovalRules(_config.Object);

            await rules.SetAlwaysAllowAsync(new ToolApprovalRequirement { ToolName = RunCSharpScript.Name });

            _config.Verify(c => c.SetApprovalModeAsync(ToolApprovalModes.Allow, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public async Task Composite_AsksEachSourceAndRoutesAlwaysAllowToItsOwner()
        {
            var mcp = new Mock<IToolApprovalRules>();
            mcp.Setup(m => m.GetRequirementAsync("mcp_tool", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ToolApprovalRequirement { Required = true, ServerName = "srv", ToolName = "mcp_tool", Mode = ToolApprovalModes.Ask });
            mcp.Setup(m => m.GetRequirementAsync(It.Is<string>(n => n != "mcp_tool"), It.IsAny<CancellationToken>()))
                .ReturnsAsync(ToolApprovalRequirement.NotRequired());
            var composite = new CompositeToolApprovalRules(mcp.Object, new ScriptToolApprovalRules(_config.Object), new RunCommandApprovalRules(new Mock<ISettingsManager>().Object));

            ToolApprovalRequirement forMcp = await composite.GetRequirementAsync("mcp_tool");
            ToolApprovalRequirement forScript = await composite.GetRequirementAsync(RunCSharpScript.Name);
            ToolApprovalRequirement forOther = await composite.GetRequirementAsync("read_file_lines");
            await composite.SetAlwaysAllowAsync(forMcp);
            await composite.SetAlwaysAllowAsync(forScript);

            Assert.That(forMcp.ServerName, Is.EqualTo("srv"));
            Assert.That(forScript.ServerName, Is.EqualTo(ScriptToolApprovalRules.ServerName));
            Assert.That(forOther.Required, Is.False);
            mcp.Verify(m => m.SetAlwaysAllowAsync(forMcp, It.IsAny<CancellationToken>()), Times.Once);
            mcp.Verify(m => m.SetAlwaysAllowAsync(forScript, It.IsAny<CancellationToken>()), Times.Never);
            _config.Verify(c => c.SetApprovalModeAsync(ToolApprovalModes.Allow, It.IsAny<CancellationToken>()), Times.Once);
        }

        [TestCase(ScriptToolApprovalRules.ServerName)]
        [TestCase(RunCommandApprovalRules.ServerName)]
        public async Task Composite_McpServerNamedLikeABuiltInSource_KeepsItsOwnPermission(string serverName)
        {
            var requirement = new ToolApprovalRequirement { Required = true, ServerName = serverName, ToolName = "search", Journal = ToolApprovalJournals.Mcp };
            var mcp = new Mock<IToolApprovalRules>();
            var composite = new CompositeToolApprovalRules(mcp.Object, new ScriptToolApprovalRules(_config.Object), new RunCommandApprovalRules(new Mock<ISettingsManager>().Object));

            await composite.SetAlwaysAllowAsync(requirement);

            mcp.Verify(m => m.SetAlwaysAllowAsync(requirement, It.IsAny<CancellationToken>()), Times.Once);
            _config.Verify(c => c.SetApprovalModeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Test]
        public void ParseReadFolders_AliasLines_AreRead()
        {
            string error = ScriptsController.ParseReadFolders("logs = C:\\Logs\r\n\r\n usage=\"C:\\Usage dir\" ", out List<ScriptsReadFolder> folders);

            Assert.That(error, Is.Null);
            Assert.That(folders.Count, Is.EqualTo(2));
            Assert.That(folders[0].Alias, Is.EqualTo("logs"));
            Assert.That(folders[0].Path, Is.EqualTo("C:\\Logs"));
            Assert.That(folders[1].Path, Is.EqualTo("C:\\Usage dir"));
        }

        [TestCase("logs =")]
        [TestCase("= C:\\Logs")]
        [TestCase("C:\\")]
        public void ParseReadFolders_LineWithoutAliasOrPath_IsRejected(string text)
        {
            string error = ScriptsController.ParseReadFolders(text, out _);

            Assert.That(error, Does.Contain("line 1"));
        }

        [TestCase("D:\\Data\\Bench", "bench")]
        [TestCase("\"D:\\My Data\\Bench Results\\\"", "bench_results")]
        [TestCase("D:\\Data\\a=b", "a_b")]
        public void ParseReadFolders_PathAlone_GetsTheFolderNameAsAlias(string line, string alias)
        {
            string error = ScriptsController.ParseReadFolders(line, out List<ScriptsReadFolder> folders);

            Assert.That(error, Is.Null);
            Assert.That(folders.Single().Alias, Is.EqualTo(alias));
            Assert.That(folders.Single().Path, Is.EqualTo(line.Trim('"')));
        }

        [Test]
        public void ParseReadFolders_RepeatedFolderName_GivesTheLaterFolderItsParent()
        {
            string error = ScriptsController.ParseReadFolders("D:\\Data\\Logs\nE:\\Other\\Logs\nD:\\Data\\Bench", out List<ScriptsReadFolder> folders);

            Assert.That(error, Is.Null);
            Assert.That(folders.Select(f => f.Alias), Is.EqualTo(new[] { "logs", "other_logs", "bench" }));
        }

        [Test]
        public void ParseReadFolders_FolderNameTakenByAnAlias_GetsItsParentAsPrefix()
        {
            string error = ScriptsController.ParseReadFolders("logs = C:\\Chat\\Logs\nD:\\Data\\Logs", out List<ScriptsReadFolder> folders);

            Assert.That(error, Is.Null);
            Assert.That(folders.Select(f => f.Alias), Is.EqualTo(new[] { "logs", "data_logs" }));
        }

        [TestCase("D:\\Data\\Logs\nE:\\Data\\Logs\nF:\\Data\\Logs", "logs,data_logs,data_logs_2")]
        [TestCase("D:\\Logs\nE:\\Logs", "logs,logs_2")]
        [TestCase("data_logs = C:\\X\nD:\\Data\\Logs\nE:\\Data\\Logs", "data_logs,logs,data_logs_2")]
        public void ParseReadFolders_AliasStillRepeating_GetsANumber(string text, string aliases)
        {
            string error = ScriptsController.ParseReadFolders(text, out List<ScriptsReadFolder> folders);

            Assert.That(error, Is.Null);
            Assert.That(folders.Select(f => f.Alias), Is.EqualTo(aliases.Split(',')));
        }

        [Test]
        public void ParseReadFolders_EditingAnotherLine_KeepsTheSavedAliases()
        {
            var saved = new List<ScriptsReadFolder>
            {
                new ScriptsReadFolder { Alias = "logs", Path = "D:\\A\\Logs" },
                new ScriptsReadFolder { Alias = "b_logs", Path = "E:\\B\\Logs" }
            };

            string error = ScriptsController.ParseReadFolders("x = D:\\A\\Logs\nE:\\B\\Logs", out List<ScriptsReadFolder> folders, saved);

            Assert.That(error, Is.Null);
            Assert.That(folders.Select(f => f.Alias), Is.EqualTo(new[] { "x", "b_logs" }));
        }

        [TestCase("C:\\Chat\\Logs\nD:\\Data\\Logs", "logs,data_logs")]
        [TestCase("D:\\Data\\Logs\nC:\\Chat\\Logs", "data_logs,logs")]
        [TestCase("\"C:\\Chat\\Logs\\\"\nD:\\Data\\Logs", "logs,data_logs")]
        public void ParseReadFolders_NewFolderWithTheSameName_LeavesTheSavedAliasAlone(string text, string aliases)
        {
            var saved = new List<ScriptsReadFolder> { new ScriptsReadFolder { Alias = "logs", Path = "C:\\Chat\\Logs" } };

            string error = ScriptsController.ParseReadFolders(text, out List<ScriptsReadFolder> folders, saved);

            Assert.That(error, Is.Null);
            Assert.That(folders.Select(f => f.Alias), Is.EqualTo(aliases.Split(',')));
        }

        [Test]
        public void ParseReadFolders_SavedAliasTakenByAnExplicitOne_GoesToTheExplicitLine()
        {
            var saved = new List<ScriptsReadFolder> { new ScriptsReadFolder { Alias = "logs", Path = "C:\\Chat\\Logs" } };

            string error = ScriptsController.ParseReadFolders("logs = D:\\X\nC:\\Chat\\Logs", out List<ScriptsReadFolder> folders, saved);

            Assert.That(error, Is.Null);
            Assert.That(folders.Select(f => f.Alias), Is.EqualTo(new[] { "logs", "chat_logs" }));
        }

        [Test]
        public void ParseReadFolders_AliasRemovedFromTheLine_GivesTheFolderName()
        {
            var saved = new List<ScriptsReadFolder> { new ScriptsReadFolder { Alias = "perf", Path = "D:\\Data\\Bench" } };

            string error = ScriptsController.ParseReadFolders("D:\\Data\\Bench", out List<ScriptsReadFolder> folders, saved);

            Assert.That(error, Is.Null);
            Assert.That(folders.Single().Alias, Is.EqualTo("bench"));
        }

        [Test]
        public void ParseReadFolders_DescriptionAfterThePath_IsStored()
        {
            string error = ScriptsController.ParseReadFolders(
                "bench = D:\\Data\\Bench # BenchmarkDotNet results\nD:\\Data\\Logs # log files",
                out List<ScriptsReadFolder> folders);

            Assert.That(error, Is.Null);
            Assert.That(folders.Select(f => f.Alias), Is.EqualTo(new[] { "bench", "logs" }));
            Assert.That(folders[0].Description, Is.EqualTo("BenchmarkDotNet results"));
            Assert.That(folders[1].Description, Is.EqualTo("log files"));
        }

        [Test]
        public void ParseReadFolders_AliasAndDescription_AreBothKept()
        {
            string error = ScriptsController.ParseReadFolders("perf = D:\\Data\\Bench # results", out List<ScriptsReadFolder> folders);

            Assert.That(error, Is.Null);
            Assert.That(folders.Single().Alias, Is.EqualTo("perf"));
            Assert.That(folders.Single().Path, Is.EqualTo("D:\\Data\\Bench"));
            Assert.That(folders.Single().Description, Is.EqualTo("results"));
        }

        [Test]
        public void ParseReadFolders_HashInsideThePath_IsNotADescription()
        {
            string error = ScriptsController.ParseReadFolders("D:\\C#\\Bench", out List<ScriptsReadFolder> folders);

            Assert.That(error, Is.Null);
            Assert.That(folders.Single().Path, Is.EqualTo("D:\\C#\\Bench"));
            Assert.That(folders.Single().Alias, Is.EqualTo("bench"));
            Assert.That(folders.Single().Description, Is.Null);
        }

        [TestCase("chathistory", "D:\\LMLocalChat\\ChatHistory", null, "D:\\LMLocalChat\\ChatHistory")]
        [TestCase("bench", "D:\\Data\\Bench", "BenchmarkDotNet results", "D:\\Data\\Bench # BenchmarkDotNet results")]
        [TestCase("perf", "D:\\Data\\Bench", null, "perf = D:\\Data\\Bench")]
        [TestCase("subagentlogs", "D:\\LMLocalChat\\SubAgentsLogs", null, "subagentlogs = D:\\LMLocalChat\\SubAgentsLogs")]
        [TestCase("logs_2", "E:\\Logs", null, "E:\\Logs")]
        [TestCase("data_logs_3", "D:\\Data\\Logs", null, "D:\\Data\\Logs")]
        [TestCase("data_logs_x", "D:\\Data\\Logs", null, "data_logs_x = D:\\Data\\Logs")]
        public void FormatReadFolders_ShowsTheAliasOnlyWhenItDiffersAndTheDescriptionWhenItHasOne(string alias, string path, string description, string expected)
        {
            var folders = new List<ScriptsReadFolder> { new ScriptsReadFolder { Alias = alias, Path = path, Description = description } };

            Assert.That(ScriptsController.FormatReadFolders(folders), Is.EqualTo(expected));
        }

        [Test]
        public void FormatReadFolders_ParentPrefixedAliasesNeedNoAlias()
        {
            var folders = new List<ScriptsReadFolder>
            {
                new ScriptsReadFolder { Alias = "data_logs", Path = "D:\\Data\\Logs" },
                new ScriptsReadFolder { Alias = "other_logs", Path = "E:\\Other\\Logs" }
            };

            string[] lines = ScriptsController.FormatReadFolders(folders).Split(new[] { Environment.NewLine }, StringSplitOptions.None);

            Assert.That(lines, Is.EqualTo(new[] { "D:\\Data\\Logs", "E:\\Other\\Logs" }));
        }

        [Test]
        public void FormatReadFolders_RoundTripsThroughTheParser()
        {
            var folders = new List<ScriptsReadFolder>
            {
                new ScriptsReadFolder { Alias = "logs", Path = "C:\\Chat\\Logs" },
                new ScriptsReadFolder { Alias = "data_logs", Path = "D:\\Data\\Logs", Description = "bench output" }
            };

            string error = ScriptsController.ParseReadFolders(ScriptsController.FormatReadFolders(folders), out List<ScriptsReadFolder> parsed, folders);

            Assert.That(error, Is.Null);
            Assert.That(parsed.Select(f => f.Alias), Is.EqualTo(new[] { "logs", "data_logs" }));
            Assert.That(parsed[0].Description, Is.Null);
            Assert.That(parsed[1].Description, Is.EqualTo("bench output"));
        }

        [TestCase("my_#1", "D:\\My #1", null, "\"D:\\My #1\"")]
        [TestCase("x", "D:\\My #1", "runs", "x = \"D:\\My #1\" # runs")]
        public void FormatReadFolders_PathWithSpaceHash_IsQuotedAndSurvivesTheParser(string alias, string path, string description, string expected)
        {
            var folders = new List<ScriptsReadFolder> { new ScriptsReadFolder { Alias = alias, Path = path, Description = description } };

            string text = ScriptsController.FormatReadFolders(folders);
            string error = ScriptsController.ParseReadFolders(text, out List<ScriptsReadFolder> parsed, folders);

            Assert.That(text, Is.EqualTo(expected));
            Assert.That(error, Is.Null);
            Assert.That(parsed.Single().Path, Is.EqualTo(path));
            Assert.That(parsed.Single().Alias, Is.EqualTo(alias));
            Assert.That(parsed.Single().Description, Is.EqualTo(description));
        }

        [Test]
        public void ParseReadFolders_OneFolderSavedTwice_KeepsBothAliases()
        {
            var saved = new List<ScriptsReadFolder>
            {
                new ScriptsReadFolder { Alias = "data_logs", Path = "D:\\Data\\Logs" },
                new ScriptsReadFolder { Alias = "data_logs_3", Path = "D:\\Data\\Logs" }
            };

            string error = ScriptsController.ParseReadFolders(ScriptsController.FormatReadFolders(saved), out List<ScriptsReadFolder> folders, saved);

            Assert.That(error, Is.Null);
            Assert.That(folders.Select(f => f.Alias), Is.EqualTo(new[] { "data_logs", "data_logs_3" }));
        }

        [Test]
        public async Task GetRequirement_ScriptFilesTool_IsNotRequired()
        {
            var rules = new ScriptToolApprovalRules(_config.Object);

            ToolApprovalRequirement requirement = await rules.GetRequirementAsync(ScriptFiles.Name);

            Assert.That(requirement.Required, Is.False);
            _config.Verify(c => c.GetAsync(It.IsAny<CancellationToken>()), Times.Never);
        }
    }
}
