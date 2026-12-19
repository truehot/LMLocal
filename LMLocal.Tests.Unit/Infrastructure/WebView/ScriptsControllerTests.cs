using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;
using LMLocal.Infrastructure.Tooling.Scripts;
using LMLocal.Infrastructure.WebView.Controllers;
using LMLocal.Tests.Unit.Infrastructure;
using Moq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.WebView
{
    /// <summary>Tests of the Scripts dialog bridge: the folder picker of the Browse button and the folder created when the dialog is saved.</summary>
    [TestFixture]
    public class ScriptsControllerTests
    {
        private string _root;
        private string _solution;
        private ScriptsConfigFile _config;
        private Mock<IScriptsConfigManager> _configManager;
        private Mock<IVsDependencies> _vs;
        private Mock<IFolderPicker> _picker;
        private ScriptsController _controller;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "lmlocal-scripts-controller-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            _solution = Path.Combine(_root, "solution");
            Directory.CreateDirectory(_solution);

            _config = ScriptsConfigFile.CreateDefault();
            _config.EnableScripts = false;

            _configManager = new Mock<IScriptsConfigManager>();
            _configManager.Setup(c => c.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => _config);
            _configManager.Setup(c => c.UpdateAsync(It.IsAny<ScriptsConfigFile>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

            _vs = new Mock<IVsDependencies>();
            _vs.SetupGet(v => v.IsSolutionOpen).Returns(true);
            _vs.Setup(v => v.GetSolutionDirectory()).Returns(() => _solution);

            _picker = new Mock<IFolderPicker>();
            _picker.Setup(p => p.PickFolderAsync(It.IsAny<string>())).ReturnsAsync((string)null);

            var sandbox = new Mock<IScriptSandbox>();
            sandbox.SetupGet(s => s.Status).Returns(new ScriptSandboxStatus(ScriptSandboxState.Ready, "ready"));
            sandbox.SetupGet(s => s.IsRunning).Returns(false);

            _controller = new ScriptsController(_configManager.Object, sandbox.Object, _vs.Object, _picker.Object);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, true);
        }

        [Test]
        public async Task Update_RelativePreset_CreatesTheFolderInTheSolution()
        {
            await _controller.UpdateScriptsConfigAsync("{\"ScriptFolder\":\".lmlocal/scripts\",\"EnableScripts\":false}");

            Assert.That(Directory.Exists(Path.Combine(_solution, ".lmlocal", "scripts")), Is.True);
        }

        [Test]
        public async Task Update_AbsoluteFolder_CreatesItWithoutSolution()
        {
            string folder = Path.Combine(_root, "scripts");
            _vs.SetupGet(v => v.IsSolutionOpen).Returns(false);

            await _controller.UpdateScriptsConfigAsync("{\"ScriptFolder\":" + JsonConvert.ToString(folder) + ",\"EnableScripts\":false}");

            Assert.That(Directory.Exists(folder), Is.True);
        }

        [TestCase("")]
        [TestCase("auto")]
        public async Task Update_OffOrAuto_CreatesNothing(string folder)
        {
            await _controller.UpdateScriptsConfigAsync("{\"ScriptFolder\":" + JsonConvert.ToString(folder) + ",\"EnableScripts\":false}");

            Assert.That(Directory.Exists(Path.Combine(_solution, ".lmlocal", "scripts")), Is.False);
            Assert.That(Directory.Exists(Path.Combine(_solution, "auto")), Is.False);
        }

        [Test]
        public async Task Update_PresetWithoutSolution_SavesWithoutCreating()
        {
            _vs.SetupGet(v => v.IsSolutionOpen).Returns(false);

            string result = await _controller.UpdateScriptsConfigAsync("{\"ScriptFolder\":\".lmlocal/scripts\",\"EnableScripts\":false}");

            Assert.That(JObject.Parse(result)["Success"].Value<bool>(), Is.True);
            Assert.That(Directory.Exists(Path.Combine(_solution, ".lmlocal", "scripts")), Is.False);
        }

        [Test]
        public async Task Browse_PassesTheCurrentPathAndReturnsTheSelection()
        {
            _picker.Setup(p => p.PickFolderAsync("C:\\Scripts")).ReturnsAsync("C:\\Chosen");

            JObject json = JObject.Parse(await _controller.BrowseScriptFolderAsync("C:\\Scripts"));

            Assert.That(json["SelectedPath"].Value<string>(), Is.EqualTo("C:\\Chosen"));
            Assert.That(json["Cancelled"].Value<bool>(), Is.False);
            _picker.Verify(p => p.PickFolderAsync("C:\\Scripts"), Times.Once);
        }

        [Test]
        public async Task Browse_Cancelled_ReportsCancellation()
        {
            JObject json = JObject.Parse(await _controller.BrowseScriptFolderAsync(string.Empty));

            Assert.That(json["Cancelled"].Value<bool>(), Is.True);
        }

        [Test]
        public async Task ListScripts_Off_ReportsOffAndListsNothing()
        {
            _config.ScriptFolder = "";

            JObject json = JObject.Parse(await _controller.ListScriptsAsync());

            Assert.That(json["State"].Value<string>(), Is.EqualTo("off"));
            Assert.That(((JArray)json["Scripts"]).Count, Is.EqualTo(0));
        }

        [Test]
        public async Task ListScripts_Auto_UsesTheFirstExistingPresetAndShowsItsPath()
        {
            string folder = Path.Combine(_solution, ".lmlocal", "scripts");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "count.cs"), "/// <summary>Counts errors.</summary>\nSystem.Console.WriteLine(1);");
            _config.ScriptFolder = ScriptsFolderPresets.Auto;

            JObject json = JObject.Parse(await _controller.ListScriptsAsync());

            Assert.That(json["State"].Value<string>(), Is.EqualTo("ok"));
            Assert.That(json["Folder"].Value<string>(), Is.EqualTo(folder));
            Assert.That(json["Scripts"][0]["Name"].Value<string>(), Is.EqualTo("count.cs"));
            Assert.That(json["Scripts"][0]["Summary"].Value<string>(), Is.EqualTo("Counts errors."));
        }

        [Test]
        public async Task ListScripts_RelativeFolderWithSolution_IsListed()
        {
            string folder = Path.Combine(_solution, "Script");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "one.cs"), "/// One.");
            _config.ScriptFolder = "Script";

            JObject json = JObject.Parse(await _controller.ListScriptsAsync());

            Assert.That(json["State"].Value<string>(), Is.EqualTo("ok"));
            Assert.That(json["Folder"].Value<string>(), Is.EqualTo(folder));
            Assert.That(json["Scripts"][0]["Summary"].Value<string>(), Is.EqualTo("One."));
        }

        [Test]
        public async Task ListScripts_AbsoluteFolderWithoutSolution_IsListed()
        {
            string folder = Path.Combine(_root, "scripts");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "one.cs"), "/// One.");
            _config.ScriptFolder = folder;
            _vs.SetupGet(v => v.IsSolutionOpen).Returns(false);

            JObject json = JObject.Parse(await _controller.ListScriptsAsync());

            Assert.That(json["State"].Value<string>(), Is.EqualTo("ok"));
            Assert.That(json["Folder"].Value<string>(), Is.EqualTo(folder));
            Assert.That(json["Scripts"][0]["Name"].Value<string>(), Is.EqualTo("one.cs"));
        }

        [TestCase(".lmlocal/scripts")]
        [TestCase("auto")]
        public async Task ListScripts_SolutionFolderWithoutSolution_AsksToOpenIt(string folder)
        {
            _config.ScriptFolder = folder;
            _vs.SetupGet(v => v.IsSolutionOpen).Returns(false);

            JObject json = JObject.Parse(await _controller.ListScriptsAsync());

            Assert.That(json["State"].Value<string>(), Is.EqualTo("solution-required"));
        }

        [Test]
        public async Task ListScripts_ScriptWithoutDescription_StaysInTheList()
        {
            string folder = Path.Combine(_solution, "Script");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "plain.cs"), "System.Console.WriteLine(1);");
            _config.ScriptFolder = "Script";

            JObject json = JObject.Parse(await _controller.ListScriptsAsync());

            Assert.That(json["State"].Value<string>(), Is.EqualTo("ok"));
            Assert.That(json["Scripts"][0]["Name"].Value<string>(), Is.EqualTo("plain.cs"));
            Assert.That(json["Scripts"][0]["Summary"].Type, Is.EqualTo(JTokenType.Null));
        }

        [Test]
        public async Task ListScripts_EmptyFolder_ReportsEmpty()
        {
            string folder = Path.Combine(_solution, "Script");
            Directory.CreateDirectory(folder);
            _config.ScriptFolder = "Script";

            JObject json = JObject.Parse(await _controller.ListScriptsAsync());

            Assert.That(json["State"].Value<string>(), Is.EqualTo("empty"));
            Assert.That(json["Folder"].Value<string>(), Is.EqualTo(folder));
        }

        [Test]
        public async Task ListScripts_UnreadableRootFolder_IsAnError()
        {
            string folder = Path.Combine(_solution, "Script");
            Directory.CreateDirectory(folder);
            _config.ScriptFolder = "Script";

            using (new UnreadableFolder(folder))
            {
                JObject json = JObject.Parse(await _controller.ListScriptsAsync());

                Assert.That(json["State"].Value<string>(), Is.EqualTo("error"));
                Assert.That(json["Error"].Value<string>(), Does.Contain("cannot be read"));
                Assert.That(json["Folder"].Value<string>(), Is.EqualTo(folder));
            }
        }

        [Test]
        public async Task ListScripts_MissingFolder_ReportsMissing()
        {
            _config.ScriptFolder = "Missing";

            JObject json = JObject.Parse(await _controller.ListScriptsAsync());

            Assert.That(json["State"].Value<string>(), Is.EqualTo("missing"));
        }

        [Test]
        public async Task ListScripts_FolderOutsideTheSolution_IsAnError()
        {
            _config.ScriptFolder = "../outside";

            JObject json = JObject.Parse(await _controller.ListScriptsAsync());

            Assert.That(json["State"].Value<string>(), Is.EqualTo("error"));
            Assert.That(json["Error"].Value<string>(), Does.Contain("outside the solution"));
        }

        [Test]
        public async Task ListScripts_WorksWithScriptsSwitchedOff()
        {
            string folder = Path.Combine(_solution, "Script");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "one.cs"), "/// One.");
            _config.EnableScripts = false;
            _config.ScriptFolder = "Script";

            JObject json = JObject.Parse(await _controller.ListScriptsAsync());

            Assert.That(json["State"].Value<string>(), Is.EqualTo("ok"));
        }

        [Test]
        public async Task ListScripts_JunctionInsideTheFolder_IsSkipped()
        {
            string folder = Path.Combine(_solution, "Script");
            Directory.CreateDirectory(folder);
            string outside = Path.Combine(_root, "outside");
            Directory.CreateDirectory(outside);
            File.WriteAllText(Path.Combine(outside, "secret.cs"), "/// Secret.");

            string link = Path.Combine(folder, "link");
            if (!TryCreateJunction(link, outside))
                Assert.Ignore("This machine cannot create a directory junction.");

            try
            {
                _config.ScriptFolder = "Script";

                JObject json = JObject.Parse(await _controller.ListScriptsAsync());

                Assert.That(json["State"].Value<string>(), Is.EqualTo("empty"));
            }
            finally
            {
                Directory.Delete(link, false);
            }
        }

        [Test]
        public async Task ListScripts_OverTheCatalogueLimit_IsMarkedIncomplete()
        {
            string folder = Path.Combine(_solution, "Script");
            Directory.CreateDirectory(folder);
            for (int i = 0; i <= ScriptLibrary.MaxScripts; i++)
                File.WriteAllText(Path.Combine(folder, "s" + i + ".cs"), string.Empty);
            _config.ScriptFolder = "Script";

            JObject json = JObject.Parse(await _controller.ListScriptsAsync());

            Assert.That(json["State"].Value<string>(), Is.EqualTo("ok"));
            Assert.That(json["Truncated"].Value<bool>(), Is.True);
            Assert.That(((JArray)json["Scripts"]).Count, Is.EqualTo(ScriptLibrary.MaxScripts));
        }

        [Test]
        public async Task ListScripts_WalkCutBeforeAnyScript_IsEmptyAndMarkedIncomplete()
        {
            string folder = Path.Combine(_solution, "Script");
            Directory.CreateDirectory(folder);
            for (int i = 0; i <= ScriptLibrary.MaxScannedEntries; i++)
                File.WriteAllText(Path.Combine(folder, "n" + i + ".txt"), string.Empty);
            _config.ScriptFolder = "Script";

            JObject json = JObject.Parse(await _controller.ListScriptsAsync());

            Assert.That(json["State"].Value<string>(), Is.EqualTo("empty"));
            Assert.That(json["Truncated"].Value<bool>(), Is.True);
        }

        [Test]
        public async Task ListScripts_AutoWithNoPresetFolder_IsMissingWithoutAFolder()
        {
            _config.ScriptFolder = "auto";

            JObject json = JObject.Parse(await _controller.ListScriptsAsync());

            Assert.That(json["State"].Value<string>(), Is.EqualTo("missing"));
            Assert.That(json["Folder"].Type, Is.EqualTo(JTokenType.Null));
        }

        [Test]
        public async Task ListScripts_ChosenFolder_ListsItWithoutSavingOrCreating()
        {
            string folder = Path.Combine(_solution, ".agents", "scripts");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "one.cs"), "/// One.");
            _config.ScriptFolder = "";

            JObject json = JObject.Parse(await _controller.ListScriptsAsync(".agents/scripts"));

            Assert.That(json["State"].Value<string>(), Is.EqualTo("ok"));
            Assert.That(json["Folder"].Value<string>(), Is.EqualTo(folder));
            Assert.That(json["Scripts"][0]["Name"].Value<string>(), Is.EqualTo("one.cs"));
            Assert.That(_config.ScriptFolder, Is.EqualTo(""));
            _configManager.Verify(c => c.UpdateAsync(It.IsAny<ScriptsConfigFile>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Test]
        public async Task ListScripts_ChosenMissingFolder_ReportsMissingWithoutCreatingIt()
        {
            _config.ScriptFolder = "Script";
            string folder = Path.Combine(_solution, ".agents", "scripts");

            JObject json = JObject.Parse(await _controller.ListScriptsAsync(".agents/scripts"));

            Assert.That(json["State"].Value<string>(), Is.EqualTo("missing"));
            Assert.That(json["Folder"].Value<string>(), Is.EqualTo(folder));
            Assert.That(Directory.Exists(folder), Is.False);
        }

        [Test]
        public async Task ListScripts_ChosenFolderOutsideTheSolution_IsAnError()
        {
            _config.ScriptFolder = "Script";

            JObject json = JObject.Parse(await _controller.ListScriptsAsync("../outside"));

            Assert.That(json["State"].Value<string>(), Is.EqualTo("error"));
            Assert.That(json["Error"].Value<string>(), Does.Contain("outside the solution"));
            Assert.That(_config.ScriptFolder, Is.EqualTo("Script"));
        }

        [Test]
        public async Task ListScripts_NoChosenFolder_UsesTheSavedOne()
        {
            string folder = Path.Combine(_solution, "Script");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "one.cs"), "/// One.");
            _config.ScriptFolder = "Script";

            JObject json = JObject.Parse(await _controller.ListScriptsAsync(null));

            Assert.That(json["State"].Value<string>(), Is.EqualTo("ok"));
            Assert.That(json["Folder"].Value<string>(), Is.EqualTo(folder));
        }

        [Test]
        public async Task ListScripts_ChosenAuto_ResolvesTheFirstPresetWithoutSaving()
        {
            string folder = Path.Combine(_solution, ".lmlocal", "scripts");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "count.cs"), "/// Counts.");
            _config.ScriptFolder = "";

            JObject json = JObject.Parse(await _controller.ListScriptsAsync(ScriptsFolderPresets.Auto));

            Assert.That(json["State"].Value<string>(), Is.EqualTo("ok"));
            Assert.That(json["Folder"].Value<string>(), Is.EqualTo(folder));
            Assert.That(_config.ScriptFolder, Is.EqualTo(""));
        }

        /// <summary>A directory junction needs no elevation, but a policy or another file system may still refuse it.</summary>
        private static bool TryCreateJunction(string link, string target)
        {
            try
            {
                var start = new System.Diagnostics.ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + target + "\"")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };

                using (var process = System.Diagnostics.Process.Start(start))
                {
                    process.WaitForExit(10000);
                    return process.ExitCode == 0 && Directory.Exists(link);
                }
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
