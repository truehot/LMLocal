using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Python;
using LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Python;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Python
{
    /// <summary>
    /// The start information of a Python process is the security boundary: no shell, UTF-8 streams, a closed stdin and
    /// variables that keep .pyc files and localized messages out of the run.
    /// </summary>
    [TestFixture]
    public class ToolProcessRunnerTests
    {
        [Test]
        public void CreateStartInfo_UsesUtf8StreamsWithoutAShell()
        {
            using (var folder = new TempFolder())
            {
                ProcessStartInfo startInfo = ToolProcessRunner.CreateStartInfo(
                    @"C:\Python313\python.exe", new[] { "-I", "-c", "print(1)" }, folder.Path);

                Assert.Multiple(() =>
                {
                    Assert.That(startInfo.FileName, Is.EqualTo(@"C:\Python313\python.exe"));
                    Assert.That(startInfo.UseShellExecute, Is.False);
                    Assert.That(startInfo.CreateNoWindow, Is.True);
                    Assert.That(startInfo.RedirectStandardInput, Is.True);
                    Assert.That(startInfo.RedirectStandardOutput, Is.True);
                    Assert.That(startInfo.RedirectStandardError, Is.True);
                    Assert.That(startInfo.StandardOutputEncoding.WebName, Is.EqualTo("utf-8"));
                    Assert.That(startInfo.StandardErrorEncoding.WebName, Is.EqualTo("utf-8"));
                    Assert.That(startInfo.StandardOutputEncoding.GetPreamble(), Is.Empty);
                });
            }
        }

        [Test]
        public void CreateStartInfo_SetsTheVariablesThatKeepTheWorkingCopyClean()
        {
            using (var folder = new TempFolder())
            {
                ProcessStartInfo startInfo = ToolProcessRunner.CreateStartInfo(
                    @"C:\Python313\python.exe", new[] { "-c", "print(1)" }, folder.Path);

                Assert.Multiple(() =>
                {
                    Assert.That(startInfo.EnvironmentVariables["PYTHONUTF8"], Is.EqualTo("1"));
                    Assert.That(startInfo.EnvironmentVariables["PYTHONIOENCODING"], Is.EqualTo("utf-8"));
                    Assert.That(startInfo.EnvironmentVariables["PYTHONDONTWRITEBYTECODE"], Is.EqualTo("1"));
                });
            }
        }

        [Test]
        public void CreateStartInfo_ScriptWithLineBreaks_IsQuotedAsOneArgument()
        {
            using (var folder = new TempFolder())
            {
                ProcessStartInfo startInfo = ToolProcessRunner.CreateStartInfo(
                    @"C:\Python313\python.exe", new[] { "-I", "-c", "import sys\nprint(1)" }, folder.Path);

                Assert.That(startInfo.Arguments, Does.StartWith("-I "));
                Assert.That(startInfo.Arguments, Does.Contain("\"import sys"));
                Assert.That(startInfo.Arguments, Does.EndWith("print(1)\""));
            }
        }

        [Test]
        public async Task RunExecutableAsync_MissingWorkingDirectory_DoesNotStartInAnotherFolder()
        {
            using (var folder = new TempFolder())
            {
                ToolProcessResult result = await new ToolProcessRunner().RunExecutableAsync(
                    ComSpec(), new[] { "/c", "cd" }, Path.Combine(folder.Path, "missing"), TimeSpan.FromSeconds(10), CancellationToken.None);

                Assert.That(result.ExitCode, Is.EqualTo(-1));
                Assert.That(result.StdOut, Is.Empty);
                Assert.That(result.StdErr, Does.StartWith("Failed to start"));
            }
        }

        [Test]
        public void CreateStartInfo_MissingWorkingDirectory_FallsBackToTheTempFolder()
        {
            using (var folder = new TempFolder())
            {
                ProcessStartInfo startInfo = ToolProcessRunner.CreateStartInfo(
                    @"C:\Python313\python.exe", new[] { "-c", "print(1)" }, Path.Combine(folder.Path, "missing"));

                Assert.That(startInfo.WorkingDirectory, Is.EqualTo(Path.GetTempPath()));
            }
        }

        [Test]
        public void Combined_JoinsStdoutAndStderr()
        {
            var result = new ToolProcessResult { StdOut = "out", StdErr = "err" };

            Assert.That(result.Combined, Is.EqualTo("out" + Environment.NewLine + "err"));
        }

        [Test]
        public void Combined_WithoutStderr_IsStdout()
        {
            Assert.That(new ToolProcessResult { StdOut = "out", StdErr = string.Empty }.Combined, Is.EqualTo("out"));
        }

        [Test]
        public void DisplayVersion_FullAndShortVersions()
        {
            Assert.That(new PythonExecutable("python.exe", new Version(3, 13, 15), PythonExecutable.PathSource).DisplayVersion, Is.EqualTo("3.13.15"));
            Assert.That(new PythonExecutable("python.exe", new Version(3, 8), PythonExecutable.PathSource).DisplayVersion, Is.EqualTo("3.8"));
            Assert.That(new PythonExecutable("python.exe", null, PythonExecutable.PathSource).DisplayVersion, Is.EqualTo("unknown"));
        }

        [Test]
        public void PrefixArgs_AreEmptyByDefault()
        {
            Assert.That(new PythonExecutable("python.exe", new Version(3, 13, 0), PythonExecutable.PathSource).PrefixArgs, Is.Empty);
        }

        [Test]
        public void RunSync_RealProcess_CapturesTheOutput()
        {
            var runner = new ToolProcessRunner();
            var shell = new PythonExecutable(ComSpec(), null, "test");

            ToolProcessResult result = runner.RunSync(
                shell, new[] { "/c", "echo hello" }, Path.GetTempPath(), TimeSpan.FromSeconds(20));

            Assert.Multiple(() =>
            {
                Assert.That(result.ExitCode, Is.EqualTo(0));
                Assert.That(result.StdOut, Does.Contain("hello"));
                Assert.That(result.TimedOut, Is.False);
                Assert.That(result.Cancelled, Is.False);
            });
        }

        [Test]
        public void RunSync_ProcessThatOutlivesTheTimeout_IsKilledAndReportedAsTimedOut()
        {
            var runner = new ToolProcessRunner();
            var powershell = new PythonExecutable(PowerShell(), null, "test");

            ToolProcessResult result = runner.RunSync(
                powershell, new[] { "-NoProfile", "-NonInteractive", "-Command", "Start-Sleep -Seconds 30" }, Path.GetTempPath(), TimeSpan.FromMilliseconds(700));

            Assert.Multiple(() =>
            {
                Assert.That(result.TimedOut, Is.True);
                Assert.That(result.Cancelled, Is.False);
                Assert.That(result.ExitCode, Is.EqualTo(-1));
            });
        }

        [Test]
        public void RunSync_LargeStandardInputOnSilentProcess_HonoursTimeoutWithoutDeadlock()
        {
            var runner = new ToolProcessRunner();
            var powershell = new PythonExecutable(PowerShell(), null, "test");
            string largeInput = new string('x', 32 * 1024);

            ToolProcessResult result = runner.RunSync(
                powershell, new[] { "-NoProfile", "-NonInteractive", "-Command", "Start-Sleep -Seconds 30" }, Path.GetTempPath(), TimeSpan.FromMilliseconds(700), largeInput);

            Assert.That(result.TimedOut, Is.True);
            Assert.That(result.ExitCode, Is.EqualTo(-1));
        }

        [Test]
        public void RunSync_MissingExecutable_IsAStartFailure()
        {
            var runner = new ToolProcessRunner();
            var missing = new PythonExecutable(
                Path.Combine(Path.GetTempPath(), "lmlocal_missing_" + Guid.NewGuid().ToString("N") + ".exe"),
                null,
                "test");

            ToolProcessResult result = runner.RunSync(missing, new[] { "--version" }, Path.GetTempPath(), TimeSpan.FromSeconds(5));

            Assert.That(result.ExitCode, Is.EqualTo(-1));
            Assert.That(result.StdErr, Does.Contain("Failed to start"));
        }

        [Test]
        public void MergeArguments_IsolatedMode_InjectsBytecodeAndUtf8OptionsWithoutDuplication()
        {
            var injected = ToolProcessRunner.MergeArguments(new[] { "-3" }, new[] { "-I", "-c", "pass" });
            Assert.That(injected, Is.EqualTo(new[] { "-3", "-I", "-B", "-X", "utf8", "-c", "pass" }));

            var alreadyPresent = ToolProcessRunner.MergeArguments(null, new[] { "-I", "-B", "-X", "utf8", "-c", "pass" });
            Assert.That(alreadyPresent, Is.EqualTo(new[] { "-I", "-B", "-X", "utf8", "-c", "pass" }));
        }

        [Test]
        public async Task RunExecutableAsync_PassesEnvironmentVariablesToTheProcess()
        {
            var runner = new ToolProcessRunner();
            var variables = new Dictionary<string, string> { { "LMLOCAL_TEST_VARIABLE", "hello-env" } };

            ToolProcessResult result = await runner.RunExecutableAsync(
                ComSpec(), new[] { "/c", "echo %LMLOCAL_TEST_VARIABLE%" }, Path.GetTempPath(), TimeSpan.FromSeconds(20), CancellationToken.None, ToolProcessRunner.DefaultMaxOutputChars, variables);

            Assert.That(result.ExitCode, Is.EqualTo(0));
            Assert.That(result.StdOut, Does.Contain("hello-env"));
        }

        [Test]
        public void RunExecutableSync_RealProcess_PassesStandardInput()
        {
            var runner = new ToolProcessRunner();
            string sort = Path.Combine(Environment.SystemDirectory, "sort.exe");

            ToolProcessResult result = runner.RunExecutableSync(
                sort, new string[0], Path.GetTempPath(), TimeSpan.FromSeconds(20), "b\r\na\r\n");

            Assert.Multiple(() =>
            {
                Assert.That(result.ExitCode, Is.EqualTo(0));
                Assert.That(result.StdOut.IndexOf("a", StringComparison.Ordinal), Is.GreaterThanOrEqualTo(0));
                Assert.That(result.StdOut.IndexOf("a", StringComparison.Ordinal), Is.LessThan(result.StdOut.IndexOf("b", StringComparison.Ordinal)));
            });
        }

        [Test]
        public void RunExecutableSync_RemovedVariable_DoesNotReachTheChildProcess()
        {
            const string variable = "LMLOCAL_RUN_EXECUTABLE_TEST";
            string previous = Environment.GetEnvironmentVariable(variable);
            var runner = new ToolProcessRunner();
            try
            {
                Environment.SetEnvironmentVariable(variable, "leaked");

                ToolProcessResult kept = runner.RunExecutableSync(
                    ComSpec(), new[] { "/d", "/c", "set" }, Path.GetTempPath(), TimeSpan.FromSeconds(20));
                ToolProcessResult removed = runner.RunExecutableSync(
                    ComSpec(), new[] { "/d", "/c", "set" }, Path.GetTempPath(), TimeSpan.FromSeconds(20), null, new[] { variable });

                Assert.That(kept.StdOut, Does.Contain(variable), "the variable is inherited by default");
                Assert.That(removed.StdOut, Does.Not.Contain(variable));
            }
            finally
            {
                Environment.SetEnvironmentVariable(variable, previous);
            }
        }

        [Test]
        public void RunExecutableSync_MissingExecutable_IsAStartFailure()
        {
            var runner = new ToolProcessRunner();

            ToolProcessResult result = runner.RunExecutableSync(
                Path.Combine(Path.GetTempPath(), "lmlocal_missing_" + Guid.NewGuid().ToString("N") + ".exe"),
                new[] { "-v" }, Path.GetTempPath(), TimeSpan.FromSeconds(5));

            Assert.That(result.ExitCode, Is.EqualTo(-1));
            Assert.That(result.StdErr, Does.Contain("Failed to start"));
        }

        [Test]
        public void RunExecutableSync_EmptyPath_Throws()
        {
            var runner = new ToolProcessRunner();

            Assert.Throws<ArgumentException>(() =>
                runner.RunExecutableSync(string.Empty, new string[0], Path.GetTempPath(), TimeSpan.FromSeconds(5)));
        }

        private static string ComSpec()
        {
            string value = Environment.GetEnvironmentVariable("ComSpec");
            return string.IsNullOrEmpty(value) ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : value;
        }

        private static string PowerShell()
        {
            return Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        }
    }
}
