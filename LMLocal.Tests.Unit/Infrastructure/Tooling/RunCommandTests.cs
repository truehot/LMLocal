using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Python;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Infrastructure.Tooling.ConsoleCommands;
using LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Python;
using LMLocal.Tests.Unit.Internal.TestHelpers;
using Moq;
using Newtonsoft.Json;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>The <c>run_command</c> tool: a non-zero exit code, a timeout and a stop each become a result, and the search cache is dropped whatever happens to the process.</summary>
    [TestFixture]
    public class RunCommandTests
    {
        private const string DotnetPath = @"C:\tools\dotnet\dotnet.exe";

        private TempFolder _folder;
        private FakeToolProcessRunner _runner;
        private Mock<ISearchResultCache> _cache;
        private AppSettings _settings;
        private RunCommand _tool;

        [SetUp]
        public void SetUp()
        {
            _folder = new TempFolder();
            _runner = new FakeToolProcessRunner();
            _cache = new Mock<ISearchResultCache>();
            _settings = new AppSettings { EnableAiTools = true, EnableAiWriteTools = true, EnableRunCommand = true };

            var settings = new Mock<ISettingsManager>();
            settings.SetupGet(s => s.Current).Returns(() => _settings);

            _tool = new RunCommand(
                new RunCommandPreparer(name => DotnetPath),
                _runner,
                TestWorkspaceContext.ForSolution(_folder.Path),
                settings.Object,
                _cache.Object);
        }

        [TearDown]
        public void TearDown()
        {
            _folder.Dispose();
        }

        private static Dictionary<string, object> Parameters(params object[] args)
        {
            return new Dictionary<string, object>
            {
                ["program"] = "dotnet",
                ["args"] = new List<object>(args)
            };
        }

        [Test]
        public async Task NonZeroExitCode_ReturnsTheOutputAsANormalAnswer()
        {
            _runner.DefaultResult = new ToolProcessResult { ExitCode = 1, StdOut = "src/app.js: 1 error", StdErr = string.Empty };

            var result = (RunCommandResponse)await _tool.ExecuteAsync(Parameters("eslint", "src"));

            Assert.That(result.Success, Is.False);
            Assert.That(result.ExitCode, Is.EqualTo(1));
            Assert.That(result.Output, Does.Contain("1 error"));
            Assert.That(result.TimedOut, Is.False);
            Assert.That(result.ErrorMessage, Is.Null);
            Assert.That(result.WorkingDirectory, Is.EqualTo(Path.GetFullPath(_folder.Path)));
        }

        [Test]
        public async Task Timeout_IsReportedWithTheAccumulatedOutput()
        {
            _runner.DefaultResult = new ToolProcessResult { ExitCode = -1, StdOut = "partial output", TimedOut = true };

            var result = (RunCommandResponse)await _tool.ExecuteAsync(Parameters("build"));

            Assert.That(result.Success, Is.False);
            Assert.That(result.TimedOut, Is.True);
            Assert.That(result.Output, Is.EqualTo("partial output"));
        }

        [Test]
        public void Cancelled_ThrowsAndClearsTheSearchCache()
        {
            _runner.DefaultResult = new ToolProcessResult { ExitCode = -1, Cancelled = true };

            Assert.CatchAsync<OperationCanceledException>(async () => await _tool.ExecuteAsync(Parameters("build")));
            _cache.Verify(c => c.Clear(), Times.Once);
        }

        [Test]
        public async Task Success_ClearsTheSearchCache()
        {
            _runner.DefaultResult = new ToolProcessResult { ExitCode = 0, StdOut = "done" };

            await _tool.ExecuteAsync(Parameters("format"));

            _cache.Verify(c => c.Clear(), Times.Once);
        }

        [Test]
        public async Task Timeout_ClearsTheSearchCache()
        {
            _runner.DefaultResult = new ToolProcessResult { ExitCode = -1, TimedOut = true };

            await _tool.ExecuteAsync(Parameters("build"));

            _cache.Verify(c => c.Clear(), Times.Once);
        }

        [Test]
        public async Task RunsDotnet_WithItsArgumentsEnvironmentAndTimeout()
        {
            _runner.DefaultResult = new ToolProcessResult { ExitCode = 0, StdOut = "ok" };

            await _tool.ExecuteAsync(Parameters("format"), TimeSpan.FromMinutes(3), CancellationToken.None);

            PythonInvocation call = _runner.Invocations.Single();
            Assert.That(call.ExecutablePath, Is.EqualTo(DotnetPath));
            Assert.That(call.Arguments, Is.EqualTo(new[] { "format" }));
            Assert.That(call.WorkingDirectory, Is.EqualTo(Path.GetFullPath(_folder.Path)));
            Assert.That(call.EnvironmentVariables["DOTNET_CLI_UI_LANGUAGE"], Is.EqualTo("en"));
            Assert.That(call.EnvironmentVariables["NO_COLOR"], Is.EqualTo("1"));
        }

        [Test]
        public async Task SettingOff_ToolIsUnavailableAndDoesNotRun()
        {
            _settings.EnableRunCommand = false;

            Assert.That(_tool.IsAvailable, Is.False);

            var result = (RunCommandResponse)await _tool.ExecuteAsync(Parameters("format"));

            Assert.That(result.Success, Is.False);
            Assert.That(result.ErrorMessage, Does.Contain("switched off"));
            Assert.That(JsonConvert.SerializeObject(result), Does.Not.Contain("exit_code"), "a command that did not start has no exit code");
            Assert.That(_runner.Invocations, Is.Empty);
        }

        [Test]
        public void Tool_AlwaysNeedsConfirmationAndRunsTenMinutesAtMost()
        {
            Assert.That(_tool.IsAvailable, Is.True);
            Assert.That(_tool.RequiresConfirmation, Is.True);
            Assert.That(_tool.AccessLevel, Is.EqualTo(ToolAccessLevel.FullAccess));
            Assert.That(_tool.TimeoutLimits.DefaultTimeout, Is.EqualTo(TimeSpan.FromMinutes(10)));
            Assert.That(_tool.ToolName, Is.EqualTo("run_command"));
        }
    }
}
