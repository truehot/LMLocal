using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Tool;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Infrastructure.Tooling.ConsoleCommands;
using LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Python;
using LMLocal.Tests.Unit.Internal.TestHelpers;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>The check before the card of <c>run_command</c>: a call that cannot run is returned to the model, and a valid one brings its command line, folder and npx note to the card.</summary>
    [TestFixture]
    public class RunCommandPreflightTests
    {
        private TempFolder _folder;
        private string _node;
        private AppSettings _settings;
        private RunCommandPreflight _preflight;

        [SetUp]
        public void SetUp()
        {
            _folder = new TempFolder();
            _node = _folder.CreateFile("nodejs/node.exe");
            _folder.CreateFile("nodejs/node_modules/npm/bin/npm-cli.js");
            _folder.CreateFile("nodejs/node_modules/npm/bin/npx-cli.js");

            _settings = new AppSettings { EnableAiTools = true, EnableAiWriteTools = true, EnableRunCommand = true };

            var settings = new Mock<ISettingsManager>();
            settings.SetupGet(s => s.Current).Returns(() => _settings);


            _preflight = new RunCommandPreflight(
                settings.Object,
                TestWorkspaceContext.ForSolution(_folder.Path),
                new RunCommandPreparer(name => _node));
        }

        [TearDown]
        public void TearDown()
        {
            _folder.Dispose();
        }

        [Test]
        public async Task OtherTool_IsNotChecked()
        {
            Assert.That(await _preflight.CheckAsync("read_file_lines", "{}", CancellationToken.None), Is.Null);
        }

        [TestCase(false, true)]
        [TestCase(true, false)]
        public async Task SwitchedOff_IsRejectedBeforeTheCard(bool enableRunCommand, bool enableWriteTools)
        {
            _settings.EnableRunCommand = enableRunCommand;
            _settings.EnableAiWriteTools = enableWriteTools;

            ToolPreflightResult result = await _preflight.CheckAsync(RunCommand.Name, "{\"program\":\"npx\"}", CancellationToken.None);

            Assert.That(result.IsRejected, Is.True);
            Assert.That(result.RejectedMessage, Does.Contain("switched off"));
        }

        [Test]
        public async Task BuiltInToolsOff_IsNotChecked()
        {
            _settings.EnableAiTools = false;

            Assert.That(await _preflight.CheckAsync(RunCommand.Name, "{\"program\":\"npx\"}", CancellationToken.None), Is.Null);
        }

        [Test]
        public async Task NameInAnotherCase_IsChecked()
        {
            ToolPreflightResult result = await _preflight.CheckAsync("Run_Command", "{\"program\":\"npx\",\"args\":[\"eslint\"]}", CancellationToken.None);

            Assert.That(result, Is.Not.Null);
            Assert.That(result.Code, Is.EqualTo("npx eslint"));
        }

        [Test]
        public async Task InvalidCall_IsRejectedBeforeTheCard()
        {
            ToolPreflightResult result = await _preflight.CheckAsync(RunCommand.Name, "{\"program\":\"git\"}", CancellationToken.None);

            Assert.That(result.IsRejected, Is.True);
            Assert.That(result.RejectedMessage, Does.StartWith("Command not run:"));
            var response = result.RejectedResult as RunCommandResponse;
            Assert.That(response, Is.Not.Null);
            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Does.Contain("'git'"));
        }

        [Test]
        public async Task MissingFolder_IsRejectedBeforeTheCard()
        {
            ToolPreflightResult result = await _preflight.CheckAsync(
                RunCommand.Name, "{\"program\":\"npx\",\"args\":[\"eslint\"],\"working_directory\":\"missing\"}", CancellationToken.None);

            Assert.That(result.IsRejected, Is.True);
            Assert.That(result.RejectedMessage, Does.Contain("does not exist"));
        }

        [Test]
        public async Task ValidCall_ShowsTheCommandLineAndTheFolder()
        {
            ToolPreflightResult result = await _preflight.CheckAsync(
                RunCommand.Name, "{\"program\":\"npx\",\"args\":[\"eslint\",\"src\",\"--fix\"],\"working_directory\":\".\"}", CancellationToken.None);

            Assert.That(result.IsRejected, Is.False);
            Assert.That(result.Code, Is.EqualTo("npx eslint src --fix"));
            Assert.That(result.CodeNote, Does.StartWith("Folder: " + _folder.Path));
        }

        [TestCase("{\"program\":\"npx\",\"args\":[\"a b\",\"\"]}", "")]
        [TestCase("{\"program\":\"npx\",\"args\":[\"a b\",\"\"],\"working_directory\":\"nodejs\"}", "nodejs")]
        public async Task SolutionChangedWhileTheCardWaits_TheCommandKeepsItsFolder(string arguments, string folder)
        {
            string shown = Path.GetFullPath(Path.Combine(_folder.Path, folder));
            ToolPreflightResult result = await _preflight.CheckAsync(RunCommand.Name, arguments, CancellationToken.None);

            using (var other = new TempFolder())
            {
                PreparedCommand run = new RunCommandPreparer(name => _node).Prepare(ToolExecutionManager.ParseArguments(result.ApprovedArgumentsJson), other.Path);

                Assert.That(result.CodeNote, Does.StartWith("Folder: " + shown));
                Assert.That(run.WorkingDirectory, Is.EqualTo(shown));
                Assert.That(run.Arguments, Is.EqualTo(new[] { "a b", "" }));
            }
        }

        [Test]
        public async Task NpxCall_AddsTheDownloadNote()
        {
            ToolPreflightResult npx = await _preflight.CheckAsync(
                RunCommand.Name, "{\"program\":\"npx\",\"args\":[\"eslint\"]}", CancellationToken.None);
            ToolPreflightResult npm = await _preflight.CheckAsync(
                RunCommand.Name, "{\"program\":\"npm\",\"args\":[\"install\"]}", CancellationToken.None);

            Assert.That(npx.CodeNote, Does.Contain(RunCommandPreparer.NpxNote));
            Assert.That(npm.CodeNote, Does.Not.Contain(RunCommandPreparer.NpxNote));
        }
    }
}
