using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Cpp;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Cpp
{
    /// <summary>Exercises the real process plumbing with cmd.exe standing in for a C++ test binary (no toolchain needed).</summary>
    [TestFixture]
    public class CppProcessRunnerTests
    {
        private CppProcessRunner _runner;
        private string _cmd;
        private string _workingDirectory;

        [SetUp]
        public void SetUp()
        {
            _cmd = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
            _runner = new CppProcessRunner();
            _workingDirectory = Path.GetTempPath();
        }

        [Test]
        public async Task RunAsync_ReturnsTheRealExitCode()
        {
            CppProcessResult result = await _runner.RunAsync(_cmd, new[] { "/c", "exit 3" }, _workingDirectory, TimeSpan.FromSeconds(30), CancellationToken.None);

            Assert.That(result.ExitCode, Is.EqualTo(3));
            Assert.That(result.TimedOut, Is.False);
        }

        [Test]
        public async Task RunAsync_CapturesStdoutAndStderrSeparately()
        {
            CppProcessResult result = await _runner.RunAsync(
                _cmd, new[] { "/c", "echo out & echo err 1>&2" }, _workingDirectory, TimeSpan.FromSeconds(30), CancellationToken.None);

            Assert.That(result.StdOut, Does.Contain("out"));
            Assert.That(result.StdOut, Does.Not.Contain("err"));
            Assert.That(result.StdErr, Does.Contain("err"));
            Assert.That(result.Combined, Does.Contain("out").And.Contain("err"));
        }

        [Test]
        public async Task RunAsync_OutputBeyondTheCap_IsTruncated()
        {
            CppProcessResult result = await _runner.RunAsync(
                _cmd, new[] { "/c", "for /L %i in (1,1,500) do @echo 0123456789" }, _workingDirectory, TimeSpan.FromSeconds(30), CancellationToken.None, null, 200);

            Assert.That(result.OutputTruncated, Is.True);
            Assert.That(result.ExitCode, Is.EqualTo(0));
        }

        [Test]
        public async Task RunAsync_Timeout_KillsTheProcessAndReportsTimedOut()
        {
            var stopwatch = Stopwatch.StartNew();
            CppProcessResult result = await _runner.RunAsync(
                _cmd, new[] { "/c", "ping -n 20 127.0.0.1 >nul" }, _workingDirectory, TimeSpan.FromMilliseconds(300), CancellationToken.None);

            stopwatch.Stop();
            Assert.That(result.TimedOut, Is.True);
            Assert.That(result.ExitCode, Is.EqualTo(-1));
            Assert.That(stopwatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)));
        }

        [Test]
        public void RunAsync_Cancellation_ThrowsAndDoesNotWaitForTheProcess()
        {
            var stopwatch = Stopwatch.StartNew();
            using (var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(300)))
            {
                Assert.CatchAsync<OperationCanceledException>(async () =>
                    await _runner.RunAsync(
                        _cmd, new[] { "/c", "ping -n 20 127.0.0.1 >nul" }, _workingDirectory, TimeSpan.FromSeconds(60), cancellation.Token));
            }

            stopwatch.Stop();
            Assert.That(stopwatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)));
        }

        [Test]
        public void RunAsync_AlreadyCancelledToken_ThrowsWithoutStartingTheProcess()
        {
            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();

                Assert.ThrowsAsync<OperationCanceledException>(async () =>
                    await _runner.RunAsync(_cmd, new[] { "/c", "exit 0" }, _workingDirectory, TimeSpan.FromSeconds(30), cancellation.Token));
            }
        }

        [Test]
        public void CreateStartInfo_ClosesStdinAndKeepsDiagnosticsInEnglish()
        {
            ProcessStartInfo startInfo = CppProcessRunner.CreateStartInfo(_cmd, new[] { "/c", "exit 0" }, _workingDirectory, null);

            Assert.That(startInfo.UseShellExecute, Is.False);
            Assert.That(startInfo.CreateNoWindow, Is.True);
            Assert.That(startInfo.RedirectStandardInput, Is.True);
            Assert.That(startInfo.EnvironmentVariables["VSLANG"], Is.EqualTo("1033"));
            Assert.That(startInfo.EnvironmentVariables["DOTNET_CLI_UI_LANGUAGE"], Is.EqualTo("en"));
            Assert.That(startInfo.EnvironmentVariables["LC_ALL"], Is.EqualTo("C"));
        }

        [Test]
        public void CreateStartInfo_AppliesEnvironmentOverrides()
        {
            var overrides = new Dictionary<string, string> { ["VSLANG"] = "1049", ["LMLOCAL_TEST"] = "1" };

            ProcessStartInfo startInfo = CppProcessRunner.CreateStartInfo(_cmd, new[] { "/c", "exit 0" }, _workingDirectory, overrides);

            Assert.That(startInfo.EnvironmentVariables["VSLANG"], Is.EqualTo("1049"));
            Assert.That(startInfo.EnvironmentVariables["LMLOCAL_TEST"], Is.EqualTo("1"));
        }

        [Test]
        public void CreateStartInfo_QuotesArgumentsWithSpaces()
        {
            ProcessStartInfo startInfo = CppProcessRunner.CreateStartInfo(_cmd, new[] { "/c", "echo two words" }, _workingDirectory, null);

            Assert.That(startInfo.Arguments, Is.EqualTo("/c \"echo two words\""));
        }

        [Test]
        public void CreateStartInfo_MissingWorkingDirectory_FallsBackToTemp()
        {
            ProcessStartInfo startInfo = CppProcessRunner.CreateStartInfo(
                _cmd, new[] { "/c", "exit 0" }, Path.Combine(Path.GetTempPath(), "lmlocal_missing_" + Guid.NewGuid().ToString("N")), null);

            Assert.That(startInfo.WorkingDirectory, Is.EqualTo(Path.GetTempPath()));
        }
    }
}
