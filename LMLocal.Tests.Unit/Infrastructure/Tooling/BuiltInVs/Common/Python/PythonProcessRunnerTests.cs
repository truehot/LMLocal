using System;
using System.Diagnostics;
using System.IO;
using System.Text;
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
    public class PythonProcessRunnerTests
    {
        [Test]
        public void CreateStartInfo_UsesUtf8StreamsWithoutAShell()
        {
            using (var folder = new TempFolder())
            {
                ProcessStartInfo startInfo = PythonProcessRunner.CreateStartInfo(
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
                ProcessStartInfo startInfo = PythonProcessRunner.CreateStartInfo(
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
                ProcessStartInfo startInfo = PythonProcessRunner.CreateStartInfo(
                    @"C:\Python313\python.exe", new[] { "-I", "-c", "import sys\nprint(1)" }, folder.Path);

                Assert.That(startInfo.Arguments, Does.StartWith("-I "));
                Assert.That(startInfo.Arguments, Does.Contain("\"import sys"));
                Assert.That(startInfo.Arguments, Does.EndWith("print(1)\""));
            }
        }

        [Test]
        public void CreateStartInfo_MissingWorkingDirectory_FallsBackToTheTempFolder()
        {
            using (var folder = new TempFolder())
            {
                ProcessStartInfo startInfo = PythonProcessRunner.CreateStartInfo(
                    @"C:\Python313\python.exe", new[] { "-c", "print(1)" }, Path.Combine(folder.Path, "missing"));

                Assert.That(startInfo.WorkingDirectory, Is.EqualTo(Path.GetTempPath()));
            }
        }

        [Test]
        public void Combined_JoinsStdoutAndStderr()
        {
            var result = new PythonProcessResult { StdOut = "out", StdErr = "err" };

            Assert.That(result.Combined, Is.EqualTo("out" + Environment.NewLine + "err"));
        }

        [Test]
        public void Combined_WithoutStderr_IsStdout()
        {
            Assert.That(new PythonProcessResult { StdOut = "out", StdErr = string.Empty }.Combined, Is.EqualTo("out"));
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
            var runner = new PythonProcessRunner();
            var shell = new PythonExecutable(ComSpec(), null, "test");

            PythonProcessResult result = runner.RunSync(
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
            var runner = new PythonProcessRunner();
            var powershell = new PythonExecutable(PowerShell(), null, "test");

            PythonProcessResult result = runner.RunSync(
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
            var runner = new PythonProcessRunner();
            var powershell = new PythonExecutable(PowerShell(), null, "test");
            string largeInput = new string('x', 32 * 1024);

            PythonProcessResult result = runner.RunSync(
                powershell, new[] { "-NoProfile", "-NonInteractive", "-Command", "Start-Sleep -Seconds 30" }, Path.GetTempPath(), TimeSpan.FromMilliseconds(700), largeInput);

            Assert.That(result.TimedOut, Is.True);
            Assert.That(result.ExitCode, Is.EqualTo(-1));
        }

        [Test]
        public void RunSync_MissingExecutable_IsAStartFailure()
        {
            var runner = new PythonProcessRunner();
            var missing = new PythonExecutable(
                Path.Combine(Path.GetTempPath(), "lmlocal_missing_" + Guid.NewGuid().ToString("N") + ".exe"),
                null,
                "test");

            PythonProcessResult result = runner.RunSync(missing, new[] { "--version" }, Path.GetTempPath(), TimeSpan.FromSeconds(5));

            Assert.That(result.ExitCode, Is.EqualTo(-1));
            Assert.That(result.StdErr, Does.Contain("Failed to start"));
        }

        [Test]
        public void MergeArguments_IsolatedMode_InjectsBytecodeAndUtf8OptionsWithoutDuplication()
        {
            var injected = PythonProcessRunner.MergeArguments(new[] { "-3" }, new[] { "-I", "-c", "pass" });
            Assert.That(injected, Is.EqualTo(new[] { "-3", "-I", "-B", "-X", "utf8", "-c", "pass" }));

            var alreadyPresent = PythonProcessRunner.MergeArguments(null, new[] { "-I", "-B", "-X", "utf8", "-c", "pass" });
            Assert.That(alreadyPresent, Is.EqualTo(new[] { "-I", "-B", "-X", "utf8", "-c", "pass" }));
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
