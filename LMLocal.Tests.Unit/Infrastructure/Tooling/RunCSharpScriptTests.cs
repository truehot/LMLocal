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
    /// <summary>Tests of <c>csharp_script</c> with a fake sandbox: the access level, the three actions and the code it saves.</summary>
    [TestFixture]
    public class RunCSharpScriptTests
    {
        private const string Code = "System.Console.WriteLine(1);";

        /// <summary>A script that may be saved: a header is required for every write.</summary>
        private const string HeaderCode = "/// <summary>Prints the arguments.</summary>\nSystem.Console.WriteLine(1);";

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

            _run = new ScriptHostRunResult { Completion = new ScriptCompletionMessage { Done = true, Output = "1" }, DurationMs = 5, ProcessStarted = true };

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
        public void ToolInfo_NamesEveryActionAndTheHelpOfScriptFiles()
        {
            ToolDefinition definition = _tool.GetToolInfo();

            Assert.That(_tool.ToolName, Is.EqualTo("csharp_script"));
            Assert.That(definition.Parameters.Required, Does.Contain(ScriptPreparer.ActionParameter));
            Assert.That(definition.Parameters.Properties[ScriptPreparer.ActionParameter].Type, Is.EqualTo("string"));

            foreach (string action in ScriptPreparer.Actions)
            {
                Assert.That(definition.Description, Does.Contain("'" + action + "'"));
                Assert.That(definition.Parameters.Properties[ScriptPreparer.ActionParameter].Description, Does.Contain("'" + action + "'"));
            }

            Assert.That(definition.Description, Does.Contain("describe_script"));
            Assert.That(definition.Description, Does.Contain("get_api"));
            Assert.That(definition.Parameters.Properties.ContainsKey("save_as"), Is.False);
        }

        [Test]
        public void ToolInfo_ReadFolders_PointToListFolders()
        {
            string description = _tool.GetToolInfo().Description;

            Assert.That(description, Does.Contain("'list_folders'"));
            Assert.That(description, Does.Not.Contain("chathistory:2026-12"));
        }

        [Test]
        public async Task Run_WithCode_RunsAndSavesNothing()
        {
            var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(Parameters(ScriptPreparer.RunAction, code: Code));

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(response.Action, Is.EqualTo(ScriptPreparer.RunAction));
            Assert.That(response.Executed, Is.True);
            Assert.That(response.Output, Is.EqualTo("1"));
            Assert.That(response.SavedAs, Is.Null);
            Assert.That(Directory.GetFiles(_scriptFolder, "*", SearchOption.AllDirectories), Is.Empty);
        }

        [Test]
        public async Task Save_WritesTheFileWithoutASandboxOrABroker()
        {
            var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(Parameters(ScriptPreparer.SaveAction, code: HeaderCode, path: "sub/new.cs"));

            string saved = Path.Combine(_scriptFolder, "sub", "new.cs");
            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(response.Action, Is.EqualTo(ScriptPreparer.SaveAction));
            Assert.That(response.Executed, Is.False);
            Assert.That(response.SavedAs, Is.EqualTo("sub/new.cs"));
            Assert.That(response.Saved, Is.EqualTo("created"));
            Assert.That(response.Output, Is.Null);
            Assert.That(File.ReadAllText(saved), Is.EqualTo(HeaderCode));

            _sandbox.Verify(
                s => s.RunAsync(It.IsAny<byte[]>(), It.IsAny<byte[]>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<long>(), It.IsAny<IScriptCallHandler>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()),
                Times.Never);
            _sandbox.Verify(s => s.CheckAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
            Assert.That(Directory.Exists(Path.Combine(_root, "chat", ScriptScratch.FolderName)), Is.False, "a save-only call creates no scratch");
            _snapshots.Verify(s => s.SnapshotFileAsync(saved, SnapshotChangeStatus.BeforeCreate, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public async Task Save_ExistingScript_IsUpdated()
        {
            string existing = Path.Combine(_scriptFolder, "count.cs");
            File.WriteAllText(existing, "int old = 0;");

            var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(Parameters(ScriptPreparer.SaveAction, code: HeaderCode, path: "count.cs"));

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(response.Saved, Is.EqualTo("updated"));
            Assert.That(File.ReadAllText(existing), Is.EqualTo(HeaderCode));
            _snapshots.Verify(s => s.SnapshotFileAsync(existing, SnapshotChangeStatus.BeforeModify, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public async Task Save_FileThatCannotBeWritten_ReturnsSuccessFalse()
        {
            string existing = Path.Combine(_scriptFolder, "locked.cs");
            File.WriteAllText(existing, "int old = 0;");

            using (new FileStream(existing, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(Parameters(ScriptPreparer.SaveAction, code: HeaderCode, path: "locked.cs"));

                Assert.That(response.Success, Is.False);
                Assert.That(response.Executed, Is.False);
                Assert.That(response.ErrorMessage, Does.Contain("locked.cs"));
                Assert.That(response.SaveError, Is.Not.Null);
            }

            Assert.That(File.ReadAllText(existing), Is.EqualTo("int old = 0;"));
        }

        [Test]
        public async Task Save_WithoutAHeader_IsRejectedBeforeAnythingIsWritten()
        {
            var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(Parameters(ScriptPreparer.SaveAction, code: Code, path: "new.cs"));

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Does.Contain("no header"));
            Assert.That(File.Exists(Path.Combine(_scriptFolder, "new.cs")), Is.False);
        }

        [Test]
        public async Task Save_WithArgs_IsRejected()
        {
            var parameters = Parameters(ScriptPreparer.SaveAction, code: HeaderCode, path: "new.cs");
            parameters[ScriptPreparer.ArgsParameter] = new List<string> { "a" };

            var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(parameters);

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Does.Contain("'args'"));
        }

        [Test]
        public async Task Run_WithoutAnAction_IsRejectedAndRunsNothing()
        {
            var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(new Dictionary<string, object> { ["code"] = Code });

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Does.Contain("action"));
            _sandbox.Verify(
                s => s.RunAsync(It.IsAny<byte[]>(), It.IsAny<byte[]>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<long>(), It.IsAny<IScriptCallHandler>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [TestCase("explode")]
        [TestCase("save_all")]
        public async Task Run_WithAnUnknownAction_IsRejected(string action)
        {
            var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(Parameters(action, code: Code));

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Does.Contain(ScriptPreparer.RunAndSaveAction));
        }

        [Test]
        public async Task LegacySaveAs_IsRejectedWithTheNewAction()
        {
            var parameters = Parameters(ScriptPreparer.RunAction, code: Code);
            parameters["save_as"] = "new.cs";

            var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(parameters);

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Does.Contain(ScriptPreparer.RunAndSaveAction));
            Assert.That(File.Exists(Path.Combine(_scriptFolder, "new.cs")), Is.False);
        }

        [Test]
        public async Task RunAndSave_AfterASuccessfulRun_SavesTheCodeWithASnapshot()
        {
            var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(Parameters(ScriptPreparer.RunAndSaveAction, code: HeaderCode, path: "sub/new.cs"));

            string saved = Path.Combine(_scriptFolder, "sub", "new.cs");
            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(response.Executed, Is.True);
            Assert.That(response.SavedAs, Is.EqualTo("sub/new.cs"));
            Assert.That(response.Saved, Is.EqualTo("created"));
            Assert.That(File.ReadAllText(saved), Is.EqualTo(HeaderCode));
            _snapshots.Verify(s => s.SnapshotFileAsync(saved, SnapshotChangeStatus.BeforeCreate, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public async Task RunAndSave_ExistingScript_IsUpdated()
        {
            string existing = Path.Combine(_scriptFolder, "count.cs");
            File.WriteAllText(existing, "int old = 0;");

            var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(Parameters(ScriptPreparer.RunAndSaveAction, code: HeaderCode, path: "count.cs"));

            Assert.That(response.Saved, Is.EqualTo("updated"));
            Assert.That(File.ReadAllText(existing), Is.EqualTo(HeaderCode));
            _snapshots.Verify(s => s.SnapshotFileAsync(existing, SnapshotChangeStatus.BeforeModify, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public async Task RunAndSave_ScriptThrew_SavesNothing()
        {
            _run = new ScriptHostRunResult
            {
                Completion = new ScriptCompletionMessage { Done = true, Output = string.Empty, Error = new ScriptErrorMessage { Type = "System.InvalidOperationException", Message = "boom", Line = 1 } }
            };

            var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(Parameters(ScriptPreparer.RunAndSaveAction, code: HeaderCode, path: "new.cs"));

            Assert.That(response.Success, Is.False);
            Assert.That(response.SavedAs, Is.Null);
            Assert.That(File.Exists(Path.Combine(_scriptFolder, "new.cs")), Is.False);
        }

        [Test]
        public async Task RunAndSave_TimedOut_SavesNothing()
        {
            _run = new ScriptHostRunResult { TimedOut = true };

            var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(Parameters(ScriptPreparer.RunAndSaveAction, code: HeaderCode, path: "new.cs"));

            Assert.That(response.Success, Is.False);
            Assert.That(File.Exists(Path.Combine(_scriptFolder, "new.cs")), Is.False);
        }

        [Test]
        public async Task RunAndSave_FolderOutsideTheSolution_IsSavedWithoutASnapshot()
        {
            string external = Path.Combine(_root, "external");
            _config.ScriptFolder = external;

            var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(Parameters(ScriptPreparer.RunAndSaveAction, code: HeaderCode, path: "x.cs"));

            Assert.That(response.Saved, Is.EqualTo("created"));
            Assert.That(File.Exists(Path.Combine(external, "x.cs")), Is.True);
            _snapshots.Verify(s => s.SnapshotFileAsync(It.IsAny<string>(), It.IsAny<SnapshotChangeStatus>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [TestCase("{\"action\":\"run\",\"code\":\"var a = 1;\\nConsole.WriteLine(a);\\n\"}", "Running inline C# script (2 lines)... ")]
        [TestCase("{\"action\":\"run\",\"code\":\"Console.WriteLine(1);\"}", "Running inline C# script (1 line)... ")]
        [TestCase("{\"action\":\"run\",\"path\":\"count-errors.cs\",\"args\":[\"a\",\"b\"]}", "Running 'count-errors.cs' (args: a, b)... ")]
        [TestCase("{\"action\":\"run\",\"path\":\"count-errors.cs\",\"args\":[]}", "Running 'count-errors.cs'... ")]
        [TestCase("{\"action\":\"run_and_save\",\"path\":\"x.cs\",\"code\":\"Console.WriteLine(1);\"}", "Running inline C# script (1 line) → saves as 'x.cs'... ")]
        [TestCase("{\"action\":\"save\",\"path\":\"x.cs\",\"code\":\"Console.WriteLine(1);\"}", "Saving 'x.cs' without running it... ")]
        public void ProcessingMessage_NamesTheActionScriptArgsAndDestination(string argumentsJson, string expected)
        {
            var parameters = JObject.Parse(argumentsJson).ToObject<Dictionary<string, object>>();

            Assert.That(_tool.GetProcessingMessage(parameters), Is.EqualTo(expected));
        }

        [Test]
        public void ProcessingMessage_LongArgs_AreCut()
        {
            var parameters = JObject.Parse("{\"action\":\"run\",\"path\":\"a.cs\",\"args\":[\"" + new string('x', 200) + "\"]}").ToObject<Dictionary<string, object>>();

            Assert.That(_tool.GetProcessingMessage(parameters), Is.EqualTo("Running 'a.cs' (args: " + new string('x', 80) + "...)... "));
        }

        [Test]
        public void CompletionMessage_SaysWhenNothingRan()
        {
            var saved = new RunCSharpScriptResponse { Success = true, Action = ScriptPreparer.SaveAction, Executed = false, SavedAs = "x.cs", Saved = "created" };
            var failed = new RunCSharpScriptResponse { Success = false, Action = ScriptPreparer.SaveAction, Executed = false, ErrorMessage = "'x.cs' could not be saved: denied" };

            Assert.That(_tool.GetCompletionMessage(saved), Is.EqualTo("Saved 'x.cs' without running it."));
            Assert.That(_tool.GetCompletionMessage(failed), Does.StartWith("Saving failed: "));
        }

        [Test]
        public async Task Run_ProcessWithoutACompletion_ReportsTheExitCodeWithoutClaimingMemoryLimit()
        {
            _run = new ScriptHostRunResult { ExitCode = 1, ProcessStarted = true };

            var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(Parameters(ScriptPreparer.RunAction, code: Code));

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Does.Contain("exit code 0x00000001"));
            Assert.That(response.ErrorMessage, Does.Not.Contain("memory limit"));
        }

        [Test]
        public async Task Run_CleanupError_IsAddedToTheFailureMessage()
        {
            _run = new ScriptHostRunResult { ExitCode = 1, CleanupError = "The script host process did not confirm its exit after it was stopped." };

            var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(Parameters(ScriptPreparer.RunAction, code: Code));

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Does.Contain("did not confirm its exit"));
        }

        [Test]
        public async Task Run_CompletionWithCleanupError_IsNotASuccessAndKeepsTheOutput()
        {
            _run = new ScriptHostRunResult
            {
                Completion = new ScriptCompletionMessage { Done = true, Output = "1" },
                ProcessStarted = true,
                CleanupError = "The script host process did not confirm its exit after it was stopped."
            };

            var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(Parameters(ScriptPreparer.RunAndSaveAction, code: HeaderCode, path: "new.cs"));

            Assert.That(response.Success, Is.False);
            Assert.That(response.Output, Is.EqualTo("1"));
            Assert.That(response.ErrorMessage, Does.Contain("did not confirm its exit"));
            Assert.That(File.Exists(Path.Combine(_scriptFolder, "new.cs")), Is.False, "a run that was not cleaned up saves nothing");
        }

        [Test]
        public async Task Run_CompletionWithErrorAndCleanupError_ReportsBoth()
        {
            _run = new ScriptHostRunResult
            {
                Completion = new ScriptCompletionMessage { Done = true, Output = string.Empty, Error = new ScriptErrorMessage { Type = "System.InvalidOperationException", Message = "boom", Line = 1 } },
                ProcessStarted = true,
                CleanupError = "The script host output watcher did not stop in time."
            };

            var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(Parameters(ScriptPreparer.RunAction, code: Code));

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Does.Contain("System.InvalidOperationException"));
            Assert.That(response.ErrorMessage, Does.Contain("watcher did not stop"));
        }

        [Test]
        public async Task Run_NoFreeSlotWithinTheTimeLimit_IsNotExecuted()
        {
            _run = new ScriptHostRunResult { TimedOut = true, ProcessStarted = false, HostError = "The script did not start: 2 other scripts ran for the whole time limit. Run it again when they end." };

            var response = (RunCSharpScriptResponse)await _tool.ExecuteAsync(Parameters(ScriptPreparer.RunAction, code: Code));

            Assert.That(response.Success, Is.False);
            Assert.That(response.Executed, Is.False, "no script process was created");
            Assert.That(_tool.GetCompletionMessage(response), Does.StartWith("Failed: "), "a run that did not start is not reported as a failed save");
        }

        private static Dictionary<string, object> Parameters(string action, string code = null, string path = null)
        {
            var parameters = new Dictionary<string, object> { [ScriptPreparer.ActionParameter] = action };

            if (code != null)
                parameters[ScriptPreparer.CodeParameter] = code;

            if (path != null)
                parameters[ScriptPreparer.PathParameter] = path;

            return parameters;
        }
    }
}
