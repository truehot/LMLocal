using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Python;
using LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Python;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Python
{
    /// <summary>
    /// The Python build check compiles in memory (no .pyc written), prunes virtual environments, and only runs ruff when
    /// that linter belongs to the chosen interpreter.
    /// </summary>
    [TestFixture]
    public class PythonBuildCheckerTests
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

        private TempFolder _folder;
        private FakeToolProcessRunner _runner;
        private FakePythonExecutableLocator _locator;

        [SetUp]
        public void SetUp()
        {
            _folder = new TempFolder();
            _runner = new FakeToolProcessRunner();
            _locator = new FakePythonExecutableLocator
            {
                Executable = new PythonExecutable(@"C:\Python313\python.exe", new Version(3, 13, 0), PythonExecutable.PathSource)
            };
        }

        [TearDown]
        public void TearDown()
        {
            _folder.Dispose();
        }

        [Test]
        public void CheckAsync_CompileError_IsReportedWithARelativePath()
        {
            string broken = _folder.CreateFile("broken.py", "def f(:\n");
            _folder.CreateFile("app.py", "print('ok')\n");

            string compileInput = null;
            _runner.Handler = invocation =>
            {
                compileInput = invocation.StandardInput;
                return new ToolProcessResult { ExitCode = 0, StdOut = new JArray(Message(broken, 1, 6, "PY-SYNTAX", "invalid syntax")).ToString() };
            };

            PythonCheckResult result = Check();

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.TotalMessages, Is.EqualTo(1));
                Assert.That(result.Messages.Count, Is.EqualTo(1));
                Assert.That(result.Messages[0].File, Is.EqualTo("broken.py"));
                Assert.That(result.Messages[0].Code, Is.EqualTo("PY-SYNTAX"));
                Assert.That(result.Messages[0].Line, Is.EqualTo(1));
                Assert.That(result.Messages[0].Column, Is.EqualTo(6));
                Assert.That(result.Messages[0].Message, Is.EqualTo("invalid syntax"));
                Assert.That(result.Configuration, Is.EqualTo("Python 3.13.0 (compile)"));
            });

            Assert.That(compileInput, Does.Contain("app.py"));
            Assert.That(compileInput, Does.Contain("broken.py"));
            Assert.That(_runner.Invocations[0].Arguments[0], Is.EqualTo("-I"));
        }

        [Test]
        public void CheckAsync_VirtualEnvironmentAndCaches_AreNotCompiled()
        {
            _folder.CreateFile("app.py", "print('ok')\n");
            _folder.CreateFile(Path.Combine(".venv", "Lib", "vendored.py"), "def broken(:\n");
            _folder.CreateFile(Path.Combine("__pycache__", "cached.py"), "def broken(:\n");
            _folder.CreateFile(Path.Combine(".mypy_cache", "data.py"), "def broken(:\n");

            string compileInput = null;
            _runner.Handler = invocation =>
            {
                compileInput = invocation.StandardInput;
                return new ToolProcessResult { ExitCode = 0, StdOut = "[]" };
            };

            Check();

            Assert.That(compileInput, Does.Contain("app.py"));
            Assert.That(compileInput, Does.Not.Contain(".venv"));
            Assert.That(compileInput, Does.Not.Contain("__pycache__"));
            Assert.That(compileInput, Does.Not.Contain(".mypy_cache"));
        }

        [Test]
        public void CheckAsync_CleanProject_SucceedsWithoutRuff()
        {
            _folder.CreateFile("app.py", "print('ok')\n");
            _runner.Handler = invocation => new ToolProcessResult { ExitCode = 0, StdOut = "[]" };

            PythonCheckResult result = Check();

            Assert.That(result.Success, Is.True);
            Assert.That(result.Messages, Is.Empty);
            Assert.That(result.Configuration, Is.EqualTo("Python 3.13.0 (compile)"));
            Assert.That(_runner.Invocations.Count, Is.EqualTo(1), "ruff is not installed, so only the compile step runs");
        }

        [Test]
        public void CheckAsync_RuffIssues_AreMergedIntoTheSameResponse()
        {
            _folder.CreateFile("app.py", "print(foo)\n");
            _locator.RuffPath = Path.Combine(_folder.Path, "Scripts", "ruff.exe");

            string absolute = Path.Combine(_folder.Path, "app.py");
            _runner.Handler = invocation =>
            {
                if (invocation.ExecutablePath.EndsWith("ruff.exe", StringComparison.OrdinalIgnoreCase))
                {
                    var issue = new JObject
                    {
                        ["code"] = "F821",
                        ["message"] = "Undefined name `foo`",
                        ["filename"] = absolute,
                        ["location"] = new JObject { ["row"] = 1, ["column"] = 7 }
                    };
                    return new ToolProcessResult { ExitCode = 1, StdOut = new JArray(issue).ToString() };
                }

                return new ToolProcessResult { ExitCode = 0, StdOut = "[]" };
            };

            PythonCheckResult result = Check();

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.TotalMessages, Is.EqualTo(1));
                Assert.That(result.Messages[0].Code, Is.EqualTo("F821"));
                Assert.That(result.Messages[0].File, Is.EqualTo("app.py"));
                Assert.That(result.Messages[0].Line, Is.EqualTo(1));
                Assert.That(result.Messages[0].Column, Is.EqualTo(7));
                Assert.That(result.Configuration, Is.EqualTo("Python 3.13.0 (compile + ruff)"));
            });
        }

        [Test]
        public void CheckAsync_RuffReportOfACompileError_IsNotCountedTwice()
        {
            string broken = _folder.CreateFile("broken.py", "def f(:\n");
            _locator.RuffPath = Path.Combine(_folder.Path, "Scripts", "ruff.exe");

            _runner.Handler = invocation =>
            {
                if (invocation.ExecutablePath.EndsWith("ruff.exe", StringComparison.OrdinalIgnoreCase))
                {
                    var issue = new JObject
                    {
                        ["code"] = "E999",
                        ["message"] = "SyntaxError",
                        ["filename"] = broken,
                        ["location"] = new JObject { ["row"] = 1, ["column"] = 6 }
                    };
                    return new ToolProcessResult { ExitCode = 1, StdOut = new JArray(issue).ToString() };
                }

                return new ToolProcessResult { ExitCode = 0, StdOut = new JArray(Message(broken, 1, 6, "PY-SYNTAX", "invalid syntax")).ToString() };
            };

            PythonCheckResult result = Check();

            Assert.That(result.TotalMessages, Is.EqualTo(1), "a duplicate report of the same issue is counted once");
            Assert.That(result.Messages.Count, Is.EqualTo(1), "the same file, line and column is shown once");
            Assert.That(result.Messages[0].Code, Is.EqualTo("PY-SYNTAX"));
        }

        [Test]
        public void CheckAsync_RuffConfigurationError_IsAToolError()
        {
            _folder.CreateFile("app.py", "print('ok')\n");
            _locator.RuffPath = Path.Combine(_folder.Path, "Scripts", "ruff.exe");

            _runner.Handler = invocation =>
                invocation.ExecutablePath.EndsWith("ruff.exe", StringComparison.OrdinalIgnoreCase)
                    ? new ToolProcessResult { ExitCode = 2, StdOut = string.Empty, StdErr = "error: Failed to parse pyproject.toml" }
                    : new ToolProcessResult { ExitCode = 0, StdOut = "[]" };

            PythonCheckResult result = Check();

            Assert.That(result.Success, Is.False);
            Assert.That(result.TotalMessages, Is.Zero);
            Assert.That(result.ErrorMessage, Does.StartWith("ruff check failed"));
            Assert.That(result.ErrorMessage, Does.Contain("Failed to parse pyproject.toml"));
        }

        [Test]
        public void CheckAsync_NoInterpreter_IsAnExplicitFailure()
        {
            _folder.CreateFile("app.py", "print('ok')\n");
            _locator.Executable = null;

            PythonCheckResult result = Check();

            Assert.That(result.Success, Is.False);
            Assert.That(result.ErrorMessage, Is.EqualTo(PythonExecutableLocator.MissingPythonError));
            Assert.That(_runner.Invocations, Is.Empty);
        }

        [Test]
        public void CheckAsync_FolderWithoutPythonFiles_SucceedsWithoutRunningPython()
        {
            _folder.CreateFile("readme.txt", "nothing to check");

            PythonCheckResult result = Check();

            Assert.That(result.Success, Is.True);
            Assert.That(_runner.Invocations, Is.Empty);
            Assert.That(result.Configuration, Is.EqualTo("Python 3.13.0 (compile)"));
        }

        [Test]
        public void CheckAsync_MissingFolder_IsAnExplicitFailure()
        {
            PythonCheckResult result = Check(Path.Combine(_folder.Path, "missing"));

            Assert.That(result.Success, Is.False);
            Assert.That(result.ErrorMessage, Does.Contain("was not found"));
        }

        [Test]
        public void CollectSourceFiles_ReturnsPythonFilesOnly()
        {
            _folder.CreateFile("a.py");
            _folder.CreateFile("b.pyw");
            _folder.CreateFile("c.pyi");
            _folder.CreateFile("d.txt");
            _folder.CreateFile(Path.Combine("pkg", "e.py"));
            _folder.CreateFile(Path.Combine(".venv", "f.py"));

            IReadOnlyList<string> files = PythonBuildChecker.CollectSourceFiles(_folder.Path);

            Assert.That(files.Count, Is.EqualTo(4));
            Assert.That(Path.GetFileName(files[0]), Is.EqualTo("a.py"));
        }

        [Test]
        public void ToRelativePath_InsideTheSolution_IsShortened()
        {
            Assert.That(PythonBuildChecker.ToRelativePath(@"C:\src\App\app.py", @"C:\src\App"), Is.EqualTo("app.py"));
            Assert.That(PythonBuildChecker.ToRelativePath(@"C:\other\app.py", @"C:\src\App"), Is.EqualTo(@"C:\other\app.py"));
            Assert.That(PythonBuildChecker.ToRelativePath(@"C:\src\App2\app.py", @"C:\src\App"), Is.EqualTo(@"C:\src\App2\app.py"));
        }

        [Test]
        public void CheckAsync_DuplicateCompileAndRuffError_IsCountedOnceAndCapped()
        {
            string broken = _folder.CreateFile("broken.py", "def f(:\n");
            _locator.RuffPath = Path.Combine(_folder.Path, "Scripts", "ruff.exe");

            _runner.Handler = invocation =>
            {
                if (invocation.ExecutablePath.EndsWith("ruff.exe", StringComparison.OrdinalIgnoreCase))
                {
                    var ruffErrors = new JArray
                    {
                        new JObject
                        {
                            ["code"] = "E999",
                            ["filename"] = broken,
                            ["message"] = "SyntaxError",
                            ["location"] = new JObject { ["row"] = 1, ["column"] = 6 }
                        }
                    };
                    for (int i = 2; i <= 30; i++)
                    {
                        ruffErrors.Add(new JObject
                        {
                            ["code"] = "F821",
                            ["filename"] = broken,
                            ["message"] = "Undefined name",
                            ["location"] = new JObject { ["row"] = i, ["column"] = 1 }
                        });
                    }
                    return new ToolProcessResult { ExitCode = 1, StdOut = ruffErrors.ToString() };
                }

                return new ToolProcessResult
                {
                    ExitCode = 0,
                    StdOut = new JArray(Message(broken, 1, 6, "PY-SYNTAX", "invalid syntax")).ToString()
                };
            };

            PythonCheckResult result = Check();

            Assert.That(result.Messages.Count, Is.EqualTo(PythonBuildChecker.MaxReportedErrors));
            Assert.That(result.TotalMessages, Is.EqualTo(30));
        }

        [Test]
        public void CollectSourceFiles_SkipsEnvVenvButKeepsNormalEnvPackage()
        {
            _folder.CreateFile("app.py", "print('ok')\n");
            _folder.CreateFile(Path.Combine("env", "pyvenv.cfg"), "home = C:\\Python313\n");
            _folder.CreateFile(Path.Combine("env", "Lib", "site-packages", "broken.py"), "def broken(:\n");
            _folder.CreateFile(Path.Combine("src", "env", "config.py"), "X = 1\n");

            IReadOnlyList<string> files = PythonBuildChecker.CollectSourceFiles(_folder.Path);

            Assert.That(files.Count, Is.EqualTo(2));
            Assert.That(string.Join("\n", files), Does.Contain("config.py"));
            Assert.That(string.Join("\n", files), Does.Not.Contain("site-packages"));
        }

        [Test]
        public void CheckAsync_ExceedingMaxCheckedFiles_SucceedsWithLimitNote()
        {
            _folder.CreateFile("a.py", "x = 1\n");
            _folder.CreateFile("b.py", "x = 2\n");
            _folder.CreateFile("c.py", "x = 3\n");
            _runner.Handler = invocation => new ToolProcessResult { ExitCode = 0, StdOut = "[]" };

            var checker = new PythonBuildChecker(_locator, _runner, maxCheckedFiles: 2);
            var target = new PythonBuildTarget(_folder.Path, null, "App");

            PythonCheckResult result = checker.CheckAsync(target, _folder.Path, Timeout, CancellationToken.None).GetAwaiter().GetResult();

            Assert.That(result.Success, Is.True, "a reached file limit is a note, not a failure");
            Assert.That(result.ErrorMessage, Is.Null);
            Assert.That(result.Note, Does.Contain("limit of 2 source files"));
        }

        [Test]
        public void CheckAsync_RuffTruncatedJsonLines_ParsesIntactLinesAndReportsIncomplete()
        {
            string app = _folder.CreateFile("app.py", "print(foo)\n");
            _locator.RuffPath = Path.Combine(_folder.Path, "Scripts", "ruff.exe");

            string line1 = new JObject
            {
                ["code"] = "F821",
                ["message"] = "Undefined name `foo`",
                ["filename"] = app,
                ["location"] = new JObject { ["row"] = 1, ["column"] = 7 }
            }.ToString(Newtonsoft.Json.Formatting.None);

            _runner.Handler = invocation =>
            {
                if (invocation.ExecutablePath.EndsWith("ruff.exe", StringComparison.OrdinalIgnoreCase))
                {
                    return new ToolProcessResult
                    {
                        ExitCode = 1,
                        OutputTruncated = true,
                        StdOut = line1 + "\n{\"code\":\"F821\",\"broken\n[output truncated: 5000 chars skipped]\n" + line1 + "\n"
                    };
                }

                return new ToolProcessResult { ExitCode = 0, StdOut = "[]" };
            };

            PythonCheckResult result = Check();

            Assert.Multiple(() =>
            {
                Assert.That(result.Success, Is.False);
                Assert.That(result.Messages.Count, Is.EqualTo(1));
                Assert.That(result.Messages[0].Code, Is.EqualTo("F821"));
                Assert.That(result.ErrorMessage, Does.Contain("truncated"));
            });
        }

        private PythonCheckResult Check(string directory = null)
        {
            var checker = new PythonBuildChecker(_locator, _runner);
            var target = new PythonBuildTarget(directory ?? _folder.Path, null, "App");

            return checker.CheckAsync(target, _folder.Path, Timeout, CancellationToken.None).GetAwaiter().GetResult();
        }

        private static JObject Message(string file, int line, int column, string code, string message)
        {
            return new JObject
            {
                ["file"] = file,
                ["line"] = line,
                ["column"] = column,
                ["code"] = code,
                ["message"] = message
            };
        }
    }
}
