using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Infrastructure.Tooling.Scripts;
using LMLocal.Tests.Unit.Infrastructure;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>Tests of the <c>script_files</c> catalogue: the pages of <c>list_scripts</c>, <c>describe_script</c> and the <c>get_api</c> reference.</summary>
    [TestFixture]
    public class ScriptFilesCatalogueTests
    {
        private const string CountLinesCode =
            "/// <summary>Counts the lines of a solution file that contain a text.</summary>\n" +
            "/// <param name=\"file\" type=\"solution-path\">Path relative to the solution root.</param>\n" +
            "/// <param name=\"text\" default=\"TODO\">Text to look for.</param>\n" +
            "/// <returns>The number of matching lines, printed.</returns>\n" +
            "/// <example><arg>README.md</arg><arg>known issues</arg></example>\n" +
            "var count = Solution.ReadLines(args[0]).Count(line => line.IndexOf(args[1], StringComparison.OrdinalIgnoreCase) >= 0);\n" +
            "Console.WriteLine(count);\n";

        private string _root;
        private string _solution;
        private string _scriptFolder;
        private ScriptsConfigFile _config;
        private ScriptFiles _tool;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "lmlocal-catalogue-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            _solution = Path.Combine(_root, "solution");
            _scriptFolder = Path.Combine(_solution, "Script");
            Directory.CreateDirectory(_scriptFolder);
            Directory.CreateDirectory(Path.Combine(_root, "chat"));

            _config = ScriptsConfigFile.CreateDefault();
            _config.EnableScripts = true;
            _config.ScriptFolder = "Script";

            var sandbox = new Mock<IScriptSandbox>();
            sandbox.SetupGet(s => s.Status).Returns(new ScriptSandboxStatus(ScriptSandboxState.Ready, "ready"));

            var configManager = new Mock<IScriptsConfigManager>();
            configManager.SetupGet(c => c.Current).Returns(() => _config);
            configManager.SetupGet(c => c.ChatFolder).Returns(Path.Combine(_root, "chat"));

            var vs = new Mock<IVsDependencies>();
            vs.SetupGet(v => v.IsSolutionOpen).Returns(true);
            vs.Setup(v => v.GetSolutionDirectory()).Returns(_solution);

            var chatPersistence = new Mock<IChatPersistenceService>();
            chatPersistence.SetupGet(c => c.CurrentSessionId).Returns(Guid.NewGuid());

            _tool = new ScriptFiles(configManager.Object, sandbox.Object, vs.Object, chatPersistence.Object);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, true);
        }

        [Test]
        public async Task ListScripts_FiftyOneScripts_GiveAPageAndTheRest()
        {
            WriteScripts(51);

            ScriptFiles.ListResponse first = await ListAsync();
            ScriptFiles.ListResponse second = await ListAsync("offset", 50);

            Assert.That(first.Scripts.Count, Is.EqualTo(ScriptFiles.DefaultListLimit));
            Assert.That(first.Total, Is.EqualTo(51));
            Assert.That(first.HasMore, Is.True);
            Assert.That(first.NextOffset, Is.EqualTo(ScriptFiles.DefaultListLimit));

            Assert.That(second.Scripts.Count, Is.EqualTo(1));
            Assert.That(second.HasMore, Is.False);
            Assert.That(second.NextOffset, Is.Null);
        }

        [Test]
        public async Task ListScripts_ExactlyThePage_ReportsNoMore()
        {
            WriteScripts(50);

            ScriptFiles.ListResponse response = await ListAsync();

            Assert.That(response.Scripts.Count, Is.EqualTo(50));
            Assert.That(response.HasMore, Is.False);
            Assert.That(response.Truncated, Is.False);
        }

        [Test]
        public async Task ListScripts_LimitAndOffset_BothCount()
        {
            WriteScripts(120);

            ScriptFiles.ListResponse second = await ListAsync("offset", 100);

            Assert.That(second.Scripts.Count, Is.EqualTo(20));
            Assert.That(second.HasMore, Is.False);
        }

        [TestCase(0, 0, false)]
        [TestCase(49, 49, false)]
        [TestCase(100, 100, false)]
        [TestCase(101, 100, true)]
        [TestCase(200, 100, true)]
        public async Task ListScripts_FirstPageOfTheLargestLimit(int count, int expectedPage, bool expectedMore)
        {
            WriteScripts(count);

            ScriptFiles.ListResponse response = await ListAsync("limit", ScriptFiles.MaxListLimit);

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(response.Scripts.Count, Is.EqualTo(expectedPage));
            Assert.That(response.Total, Is.EqualTo(count));
            Assert.That(response.HasMore, Is.EqualTo(expectedMore));
            Assert.That(response.NextOffset, Is.EqualTo(expectedMore ? expectedPage : (int?)null));
            Assert.That(response.Truncated, Is.False);
        }

        [Test]
        public async Task ListScripts_TwoHundredAndOneScripts_LastPageEndsTheCutCatalogue()
        {
            WriteScripts(ScriptLibrary.MaxScripts + 1);

            ScriptFiles.ListResponse last = await ListAsync("limit", ScriptFiles.MaxListLimit, "offset", ScriptFiles.MaxListLimit);

            Assert.That(last.Total, Is.EqualTo(ScriptLibrary.MaxScripts));
            Assert.That(last.Scripts.Count, Is.EqualTo(ScriptLibrary.MaxScripts - ScriptFiles.MaxListLimit));
            Assert.That(last.HasMore, Is.False, "no page is promised beyond the walked catalogue");
            Assert.That(last.Truncated, Is.True);
        }

        [Test]
        public async Task ListScripts_ScannedEntryLimit_IsTheBoundaryOfTheWalk()
        {
            WriteScript("first.cs", "// First");
            for (int i = 1; i < ScriptLibrary.MaxScannedEntries; i++)
                File.WriteAllText(Path.Combine(_scriptFolder, "note" + i.ToString("D4") + ".txt"), string.Empty);

            ScriptFiles.ListResponse full = await ListAsync();

            Assert.That(full.Truncated, Is.False, "exactly the limit of entries is still walked whole");
            Assert.That(full.Total, Is.EqualTo(1));

            File.WriteAllText(Path.Combine(_scriptFolder, "one-more.txt"), string.Empty);

            ScriptFiles.ListResponse cut = await ListAsync();

            Assert.That(cut.Truncated, Is.True);
        }

        [Test]
        public async Task ListScripts_ReadsTheHeadersOfThePageOnly()
        {
            WriteScripts(120);
            var read = new List<string>();
            _tool.HeaderReader = path =>
            {
                read.Add(Path.GetFileName(path));
                return ScriptLibrary.ReadHeaderOfFile(path);
            };

            ScriptFiles.ListResponse response = await ListAsync("limit", 10, "offset", 20);

            Assert.That(response.Scripts.Count, Is.EqualTo(10));
            Assert.That(read, Is.EqualTo(response.Scripts.Select(script => script.Name).ToList()));
        }

        [TestCase(0)]
        [TestCase(101)]
        public async Task ListScripts_LimitOutsideTheRange_IsRejected(int limit)
        {
            WriteScripts(1);

            ScriptFiles.ListResponse response = await ListAsync("limit", limit);

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Does.Contain("limit"));
        }

        [Test]
        public async Task ListScripts_NegativeOffset_IsRejected()
        {
            WriteScripts(1);

            ScriptFiles.ListResponse response = await ListAsync("offset", -1);

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Does.Contain("offset"));
        }

        [Test]
        public async Task ListScripts_OffsetBeyondTheCatalogue_IsAnEmptyPage()
        {
            WriteScripts(3);

            ScriptFiles.ListResponse response = await ListAsync("offset", 10);

            Assert.That(response.Scripts, Is.Empty);
            Assert.That(response.HasMore, Is.False);
            Assert.That(response.Total, Is.EqualTo(3));
        }

        [Test]
        public async Task ListScripts_PagesCoverTheCatalogueWithoutDuplicates()
        {
            WriteScripts(120);

            var listed = new List<string>();
            int offset = 0;
            ScriptFiles.ListResponse page;

            do
            {
                page = await ListAsync("offset", offset);
                listed.AddRange(page.Scripts.Select(script => script.Name));
                offset = page.NextOffset ?? listed.Count;
            }
            while (page.HasMore);

            Assert.That(listed.Count, Is.EqualTo(120));
            Assert.That(listed.Distinct(StringComparer.OrdinalIgnoreCase).Count(), Is.EqualTo(120));
            Assert.That(listed, Is.EqualTo(listed.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList()));
        }

        [Test]
        public async Task ListScripts_TwoHundredScripts_AreNotTruncatedAndMoreAre()
        {
            WriteScripts(ScriptLibrary.MaxScripts);

            ScriptFiles.ListResponse all = await ListAsync("limit", 100);

            Assert.That(all.Total, Is.EqualTo(ScriptLibrary.MaxScripts));
            Assert.That(all.Truncated, Is.False);

            WriteScript("zzz-extra.cs", "// extra");

            ScriptFiles.ListResponse cut = await ListAsync("limit", 100);

            Assert.That(cut.Total, Is.EqualTo(ScriptLibrary.MaxScripts));
            Assert.That(cut.Truncated, Is.True);
        }

        [Test]
        public async Task ListScripts_SummaryIsOneCutLine()
        {
            WriteScript("long.cs", "/// <summary>" + new string('x', 400) + "</summary>\nConsole.WriteLine(1);");

            ScriptFiles.ListResponse response = await ListAsync();

            string summary = response.Scripts.Single().Summary;
            Assert.That(summary.Length, Is.EqualTo(ScriptLibrary.MaxSummaryChars));
            Assert.That(summary, Does.EndWith("..."));
        }

        [Test]
        public async Task ListScripts_DamagedHeader_IsReportedAndTheOthersStay()
        {
            WriteScript("broken.cs", "/// <summary>Counts.</summary>\n/// <param name=\"a\" type=\"number\">A.</param>\nConsole.WriteLine(1);");
            WriteScript("fine.cs", "/// <summary>Works.</summary>\nConsole.WriteLine(1);");

            ScriptFiles.ListResponse response = await ListAsync();

            ScriptFiles.ScriptEntry broken = response.Scripts.Single(script => script.Name == "broken.cs");
            ScriptFiles.ScriptEntry fine = response.Scripts.Single(script => script.Name == "fine.cs");

            Assert.That(broken.Summary, Is.Null);
            Assert.That(broken.HeaderError, Does.Contain("line 2"));
            Assert.That(fine.Summary, Is.EqualTo("Works."));
            Assert.That(fine.HeaderError, Is.Null);
        }

        [Test]
        public async Task ListScripts_UnreadableRootFolder_IsStillAnEmptySuccess()
        {
            WriteScript("count.cs", "/// <summary>Counts.</summary>\nConsole.WriteLine(1);");

            using (new UnreadableFolder(_scriptFolder))
            {
                ScriptFiles.ListResponse response = await ListAsync();

                Assert.That(response.Success, Is.True, response.ErrorMessage);
                Assert.That(response.Scripts, Is.Empty);
            }
        }

        [Test]
        public async Task DescribeScript_ReturnsParametersDefaultsAndReadyCalls()
        {
            WriteScript("count-lines.cs", CountLinesCode);

            ScriptFiles.DescribeResponse response = (ScriptFiles.DescribeResponse)await _tool.ExecuteAsync(
                Args("action", ScriptFiles.DescribeScriptAction, "name", "count-lines.cs"));

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(response.Name, Is.EqualTo("count-lines.cs"));
            Assert.That(response.HasMetadata, Is.True);
            Assert.That(response.Summary, Is.EqualTo("Counts the lines of a solution file that contain a text."));
            Assert.That(response.Returns, Is.EqualTo("The number of matching lines, printed."));

            Assert.That(response.Parameters.Count, Is.EqualTo(2));
            Assert.That(response.Parameters[0].Index, Is.EqualTo(0));
            Assert.That(response.Parameters[0].Name, Is.EqualTo("file"));
            Assert.That(response.Parameters[0].Type, Is.EqualTo(ScriptParameterTypes.SolutionPath));
            Assert.That(response.Parameters[0].Required, Is.True);
            Assert.That(response.Parameters[0].Default, Is.Null);
            Assert.That(response.Parameters[1].Name, Is.EqualTo("text"));
            Assert.That(response.Parameters[1].Required, Is.False);
            Assert.That(response.Parameters[1].Default, Is.EqualTo("TODO"));

            Assert.That(response.Examples.Count, Is.EqualTo(1));
            Assert.That(response.Examples[0].Action, Is.EqualTo(ScriptPreparer.RunAction));
            Assert.That(response.Examples[0].Path, Is.EqualTo("count-lines.cs"));
            Assert.That(response.Examples[0].Args, Is.EqualTo(new[] { "README.md", "known issues" }));

            Assert.That(response.SizeBytes, Is.GreaterThan(0));
            Assert.That(response.ModifiedUtc, Is.Not.Null);
        }

        [Test]
        public async Task DescribeScript_ReturnsTheWholeSummary()
        {
            string summary = "Counts " + new string('x', 400) + " lines.";
            WriteScript("long.cs", "/// <summary>" + summary + "\n/// across two lines.</summary>\nConsole.WriteLine(1);");

            ScriptFiles.DescribeResponse response = (ScriptFiles.DescribeResponse)await _tool.ExecuteAsync(
                Args("action", ScriptFiles.DescribeScriptAction, "name", "long.cs"));

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(response.Summary, Is.EqualTo(summary + " across two lines."), "the list cuts a summary, the description does not");
        }

        [Test]
        public async Task DescribeScript_WithoutAHeader_SaysSoAndPointsToTheSource()
        {
            WriteScript("old.cs", "// Counts lines\nConsole.WriteLine(args.Length);");

            ScriptFiles.DescribeResponse response = (ScriptFiles.DescribeResponse)await _tool.ExecuteAsync(
                Args("action", ScriptFiles.DescribeScriptAction, "name", "old.cs"));

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(response.HasMetadata, Is.False);
            Assert.That(response.Summary, Is.EqualTo("Counts lines"));
            Assert.That(response.Parameters, Is.Empty);
            Assert.That(response.Note, Does.Contain("get_script"));
        }

        [Test]
        public async Task DescribeScript_DamagedHeader_NamesItsLineAndKeepsTheSourceReachable()
        {
            WriteScript("broken.cs", "/// <summary>Counts.</summary>\n/// <param name=\"a\" type=\"number\">A.</param>\nConsole.WriteLine(1);");

            ScriptFiles.DescribeResponse response = (ScriptFiles.DescribeResponse)await _tool.ExecuteAsync(
                Args("action", ScriptFiles.DescribeScriptAction, "name", "broken.cs"));

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(response.HasMetadata, Is.False);
            Assert.That(response.Note, Does.Contain("line 2"));
            Assert.That(response.Note, Does.Contain("get_script"));
        }

        [TestCase("../outside.cs")]
        [TestCase("missing.cs")]
        public async Task DescribeScript_MissingOrOutside_IsRejected(string name)
        {
            File.WriteAllText(Path.Combine(_solution, "outside.cs"), "// x");

            ScriptFiles.DescribeResponse response = (ScriptFiles.DescribeResponse)await _tool.ExecuteAsync(
                Args("action", ScriptFiles.DescribeScriptAction, "name", name));

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Is.Not.Null);
        }

        [Test]
        public async Task DescribeScript_AnswerCarriesNoAbsolutePath()
        {
            WriteScript("count-lines.cs", CountLinesCode);

            var response = (ScriptFiles.DescribeResponse)await _tool.ExecuteAsync(
                Args("action", ScriptFiles.DescribeScriptAction, "name", "count-lines.cs"));
            string json = Newtonsoft.Json.JsonConvert.SerializeObject(response);

            Assert.That(json, Does.Not.Contain(_root.Replace("\\", "\\\\")));
            Assert.That(json, Does.Contain("count-lines.cs"));
        }

        [Test]
        public async Task GetApi_Overview_ListsTheSections()
        {
            ScriptFiles.ApiResponse response = (ScriptFiles.ApiResponse)await _tool.ExecuteAsync(Args("action", ScriptFiles.GetApiAction));

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(response.Section, Is.Null);
            Assert.That(response.Sections, Is.EqualTo(ScriptApiHelp.Sections));

            foreach (string section in ScriptApiHelp.Sections)
                Assert.That(response.Text, Does.Contain(section));
        }

        [TestCase("authoring", "<summary>")]
        [TestCase("files", "Solution.FindFiles(string glob) → FileEntry[]")]
        [TestCase("data", "Json.Parse(string text) → JToken")]
        [TestCase("bench", "Bench.Measure")]
        [TestCase("limits", "characters")]
        public async Task GetApi_Section_ReturnsItsReference(string section, string expected)
        {
            ScriptFiles.ApiResponse response = (ScriptFiles.ApiResponse)await _tool.ExecuteAsync(
                Args("action", ScriptFiles.GetApiAction, "section", section));

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(response.Section, Is.EqualTo(section));
            Assert.That(response.Text, Does.Contain(expected));
        }

        [Test]
        public async Task GetApi_LimitsFollowTheSettings()
        {
            _config.TimeoutSeconds = 42;
            _config.MemoryLimitMb = 256;

            ScriptFiles.ApiResponse response = (ScriptFiles.ApiResponse)await _tool.ExecuteAsync(
                Args("action", ScriptFiles.GetApiAction, "section", "limits"));

            Assert.That(response.Text, Does.Contain("42 s"));
            Assert.That(response.Text, Does.Contain("256 MB"));
        }

        [Test]
        public async Task GetApi_UnknownSection_ListsTheAllowedOnes()
        {
            ScriptFiles.ApiResponse response = (ScriptFiles.ApiResponse)await _tool.ExecuteAsync(
                Args("action", ScriptFiles.GetApiAction, "section", "everything"));

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Does.Contain("authoring"));
            Assert.That(response.Sections, Is.EqualTo(ScriptApiHelp.Sections));
        }

        [Test]
        public void ToolInfo_MentionsTheNewActions()
        {
            ToolDefinition definition = _tool.GetToolInfo();

            Assert.That(definition.Description, Does.Contain("'describe_script'"));
            Assert.That(definition.Description, Does.Contain("'get_api'"));
            Assert.That(definition.Parameters.Properties["action"].Description, Does.Contain("describe_script"));
            Assert.That(definition.Parameters.Properties["action"].Description, Does.Contain("get_api"));
            Assert.That(definition.Parameters.Properties.ContainsKey("limit"), Is.True);
            Assert.That(definition.Parameters.Properties.ContainsKey("offset"), Is.True);
            Assert.That(definition.Parameters.Properties.ContainsKey("section"), Is.True);
        }

        [TestCase("find-dead-code.cs — heuristic dead-code finder.", "heuristic dead-code finder.")]
        [TestCase("find-dead-code.cs - heuristic dead-code finder.", "heuristic dead-code finder.")]
        [TestCase("find-dead-code — heuristic dead-code finder.", "heuristic dead-code finder.")]
        [TestCase("find-dead-code: heuristic dead-code finder.", "heuristic dead-code finder.")]
        [TestCase("FIND-DEAD-CODE.CS — heuristic dead-code finder.", "heuristic dead-code finder.")]
        [TestCase("heuristic dead-code finder.", "heuristic dead-code finder.")]
        [TestCase("find-dead-code heuristic finder.", "find-dead-code heuristic finder.")]
        [TestCase("find-dead-code.cs", "find-dead-code.cs")]
        public void Catalogue_Summary_DropsTheScriptNameRepeatedAtTheStart(string summary, string expected)
        {
            WriteScript("find-dead-code.cs", "/// <summary>" + summary + "</summary>" + Environment.NewLine + "Console.WriteLine(1);");
            ScriptCatalogue catalogue = ScriptCatalogue.Resolve("Script", _solution);
            catalogue.List(CancellationToken.None);

            Assert.That(catalogue.ReadSummary("find-dead-code.cs"), Is.EqualTo(expected));
        }

        [TestCase("Bench/SearchBench.cs — benchmarks the search.", "benchmarks the search.")]
        [TestCase("SearchBench.cs: benchmarks the search.", "benchmarks the search.")]
        [TestCase("SearchBench - benchmarks the search.", "benchmarks the search.")]
        public void Catalogue_Summary_DropsTheRepeatedRelativePathOrFileName(string summary, string expected)
        {
            WriteScript("Bench/SearchBench.cs", "/// <summary>" + summary + "</summary>" + Environment.NewLine + "Console.WriteLine(1);");
            ScriptCatalogue catalogue = ScriptCatalogue.Resolve("Script", _solution);
            catalogue.List(CancellationToken.None);

            Assert.That(catalogue.ReadSummary("Bench/SearchBench.cs"), Is.EqualTo(expected));
        }

        private async Task<ScriptFiles.ListResponse> ListAsync(params object[] pairs)
        {
            var parameters = Args(pairs);
            parameters["action"] = ScriptFiles.ListScriptsAction;

            return (ScriptFiles.ListResponse)await _tool.ExecuteAsync(parameters);
        }

        private void WriteScripts(int count)
        {
            for (int i = 0; i < count; i++)
                WriteScript("script" + i.ToString("D3") + ".cs", "// Script number " + i);
        }

        private void WriteScript(string relativePath, string content)
        {
            string path = Path.Combine(_scriptFolder, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, content);
        }

        private static Dictionary<string, object> Args(params object[] pairs)
        {
            var parameters = new Dictionary<string, object>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
                parameters[(string)pairs[i]] = pairs[i + 1];
            return parameters;
        }
    }
}
