using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot;
using LMLocal.Infrastructure.Tooling.Scripts;
using Moq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>Tests of <c>run_csharp_script</c> with a fake sandbox: the access level and saving the code with <c>save_as</c>.</summary>
    [TestFixture]
    public class RunCSharpScriptTests
    {
        private const string Code = "System.Console.WriteLine(1);";

        private string _root;
        private string _solution;
        private string _scriptFolder;
        private ScriptsConfigFile _config;
        private Mock<IScriptSandbox> _sandbox;
        private Mock<ISnapshotManager> _snapshots;
        private ScriptHostRunResult _run;
        private RunCSharpScript _tool;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "lmlocal-runscript-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            _solution = Path.Combine(_root, "solution");
            _scriptFolder = Path.Combine(_solution, "Script");
            Directory.CreateDirectory(_scriptFolder);
            Directory.CreateDirectory(Path.Combine(_root, "chat"));

            _config = ScriptsConfigFile.CreateDefault();
            _config.EnableScripts = true;
            _config.ScriptFolder = "Script";

            _run = new ScriptHostRunResult { Completion = new ScriptCompletionMessage { Done = true, Output = "1" }, DurationMs = 5 };

            var ready = new ScriptSandboxStatus(ScriptSandboxState.Ready, "ready");
            _sandbox = new Mock<IScriptSandbox>();
            _sandbox.SetupGet(s => s.Status).Returns(ready);
            _sandbox.Setup(s => s.CheckAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>())).ReturnsAsync(ready);
            _sandbox
                .Setup(s => s.RunAsync(It.IsAny<byte[]>(), It.IsAny<byte[]>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<long>(), It.IsAny<IScriptCallHandler>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => _run);

            var configManager = new Mock<IScriptsConfigManager>();
            configManager.SetupGet(c => c.Current).Returns(() => _config);
            configManager.Setup(c => c.GetAsync(It.IsAny<CancellationToken>())).ReturnsAsync(() => _config);
            configManager.SetupGet(c => c.ChatFolder).Returns(Path.Combine(_root, "chat"));

            var vs = new Mock<IVsDependencies>();
            vs.SetupGet(v => v.IsSolutionOpen).Returns(true);
            vs.Setup(v => v.GetSolutionDirectory()).Returns(_solution);

            var chatPersistence = new Mock<IChatPersistenceService>();
            chatPersistence.SetupGet(c => c.CurrentSessionId).Returns(Guid.NewGuid());

            _snapshots = new Mock<ISnapshotManager>();
            _snapshots.SetupGet(s => s.IsBatchActive).Returns(true);

            _tool = new RunCSharpScript(configManager.Object, _sandbox.Object, new ScriptPreparer(), vs.Object, chatPersistence.Object, _snapshots.Object);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, true);
        }

        [Test]
        public void AccessLevel_IsExecution()
        {
            Assert.That(_tool.AccessLevel, Is.EqualTo(ToolAccessLevel.Execution));
        }

        [Test]
        public void ToolInfo_ReadFolders_PointToListFolders()
        {
            string description = _tool.GetToolInfo().Description;

            Assert.That(description, Does.Contain("'list_folders'"));
            Assert.That(description, Does.Not.Contain("chathistory:2026-12"));
        }

        [Test]
        public async Task SaveAs_AfterSuccessfulRun_SavesTheCodeWithASnapshot()
        {
            var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(Parameters("sub/new.cs"));

            string saved = Path.Combine(_scriptFolder, "sub", "new.cs");
            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(response.SavedAs, Is.EqualTo("sub/new.cs"));
            Assert.That(response.Saved, Is.EqualTo("created"));
            Assert.That(File.ReadAllText(saved), Is.EqualTo(Code));
            _snapshots.Verify(s => s.SnapshotFileAsync(saved, SnapshotChangeStatus.BeforeCreate, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public async Task SaveAs_ExistingScript_IsUpdated()
        {
            string existing = Path.Combine(_scriptFolder, "count.cs");
            File.WriteAllText(existing, "int old = 0;");

            var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(Parameters("count.cs"));

            Assert.That(response.Saved, Is.EqualTo("updated"));
            Assert.That(File.ReadAllText(existing), Is.EqualTo(Code));
            _snapshots.Verify(s => s.SnapshotFileAsync(existing, SnapshotChangeStatus.BeforeModify, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public async Task SaveAs_ScriptThrew_SavesNothing()
        {
            _run = new ScriptHostRunResult
            {
                Completion = new ScriptCompletionMessage { Done = true, Output = string.Empty, Error = new ScriptErrorMessage { Type = "System.InvalidOperationException", Message = "boom", Line = 1 } }
            };

            var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(Parameters("new.cs"));

            Assert.That(response.Success, Is.False);
            Assert.That(response.SavedAs, Is.Null);
            Assert.That(File.Exists(Path.Combine(_scriptFolder, "new.cs")), Is.False);
        }

        [Test]
        public async Task SaveAs_TimedOut_SavesNothing()
        {
            _run = new ScriptHostRunResult { TimedOut = true };

            var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(Parameters("new.cs"));

            Assert.That(response.Success, Is.False);
            Assert.That(File.Exists(Path.Combine(_scriptFolder, "new.cs")), Is.False);
        }

        [Test]
        public async Task SaveAs_FolderOutsideTheSolution_IsSavedWithoutASnapshot()
        {
            string external = Path.Combine(_root, "external");
            _config.ScriptFolder = external;

            var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(Parameters("x.cs"));

            Assert.That(response.Saved, Is.EqualTo("created"));
            Assert.That(File.Exists(Path.Combine(external, "x.cs")), Is.True);
            _snapshots.Verify(s => s.SnapshotFileAsync(It.IsAny<string>(), It.IsAny<SnapshotChangeStatus>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Test]
        public async Task NoSaveAs_SavesNothing()
        {
            var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(new Dictionary<string, object> { ["code"] = Code });

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(response.SavedAs, Is.Null);
            Assert.That(Directory.GetFiles(_scriptFolder, "*", SearchOption.AllDirectories), Is.Empty);
        }

        [TestCase("{\"code\":\"var a = 1;\\nConsole.WriteLine(a);\\n\"}", "Running inline C# script (2 lines)... ")]
        [TestCase("{\"code\":\"Console.WriteLine(1);\"}", "Running inline C# script (1 line)... ")]
        [TestCase("{\"path\":\"count-errors.cs\",\"args\":[\"a\",\"b\"]}", "Running 'count-errors.cs' (args: a, b)... ")]
        [TestCase("{\"path\":\"count-errors.cs\",\"args\":[]}", "Running 'count-errors.cs'... ")]
        [TestCase("{\"code\":\"Console.WriteLine(1);\",\"save_as\":\"x.cs\"}", "Running inline C# script (1 line) → saves as 'x.cs'... ")]
        public void ProcessingMessage_NamesTheScriptArgsAndSaveAs(string argumentsJson, string expected)
        {
            var parameters = JObject.Parse(argumentsJson).ToObject<Dictionary<string, object>>();

            Assert.That(_tool.GetProcessingMessage(parameters), Is.EqualTo(expected));
        }

        [Test]
        public void ProcessingMessage_LongArgs_AreCut()
        {
            var parameters = JObject.Parse("{\"path\":\"a.cs\",\"args\":[\"" + new string('x', 200) + "\"]}").ToObject<Dictionary<string, object>>();

            Assert.That(_tool.GetProcessingMessage(parameters), Is.EqualTo("Running 'a.cs' (args: " + new string('x', 80) + "...)... "));
        }

        private static Dictionary<string, object> Parameters(string saveAs)
        {
            return new Dictionary<string, object> { ["code"] = Code, ["save_as"] = saveAs };
        }
    }
}
