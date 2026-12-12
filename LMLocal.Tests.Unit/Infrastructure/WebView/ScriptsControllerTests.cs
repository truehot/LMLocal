using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;
using LMLocal.Infrastructure.Tooling.Scripts;
using LMLocal.Infrastructure.WebView.Controllers;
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
    }
}
