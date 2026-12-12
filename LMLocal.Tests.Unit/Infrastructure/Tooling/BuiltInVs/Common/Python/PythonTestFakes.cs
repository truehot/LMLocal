using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Python;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Python
{
    /// <summary>One recorded call of the fake runner.</summary>
    internal sealed class PythonInvocation
    {
        public PythonInvocation(string executablePath, IReadOnlyList<string> arguments, string workingDirectory, string standardInput)
        {
            ExecutablePath = executablePath;
            Arguments = new List<string>(arguments);
            WorkingDirectory = workingDirectory;
            StandardInput = standardInput;
        }

        public string ExecutablePath { get; }

        public List<string> Arguments { get; }

        public string WorkingDirectory { get; }

        public string StandardInput { get; }

        public string ArgumentLine => string.Join(" ", Arguments);
    }

    /// <summary>Records the exact argv/stdin and returns a canned result; no real process in unit tests.</summary>
    internal sealed class FakePythonProcessRunner : IPythonProcessRunner
    {
        public readonly List<PythonInvocation> Invocations = new List<PythonInvocation>();

        public Func<PythonInvocation, PythonProcessResult> Handler;

        public PythonProcessResult DefaultResult = new PythonProcessResult { ExitCode = 0, StdOut = string.Empty, StdErr = string.Empty };

        public Task<PythonProcessResult> RunAsync(
            PythonExecutable python,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken,
            string standardInput = null,
            int maxOutputChars = PythonProcessRunner.DefaultMaxOutputChars)
        {
            return Task.FromResult(Record(python.ExecutablePath, arguments, workingDirectory, standardInput));
        }

        public Task<PythonProcessResult> RunExecutableAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken,
            int maxOutputChars = PythonProcessRunner.DefaultMaxOutputChars)
        {
            return Task.FromResult(Record(executablePath, arguments, workingDirectory, null));
        }

        public PythonProcessResult RunSync(
            PythonExecutable python,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan timeout,
            string standardInput = null,
            int maxOutputChars = PythonProcessRunner.DefaultMaxOutputChars)
        {
            return Record(python.ExecutablePath, arguments, workingDirectory, standardInput);
        }

        private PythonProcessResult Record(string executablePath, IReadOnlyList<string> arguments, string workingDirectory, string standardInput)
        {
            var invocation = new PythonInvocation(executablePath, arguments, workingDirectory, standardInput);
            Invocations.Add(invocation);

            if (Handler == null)
                return DefaultResult;

            return Handler(invocation) ?? DefaultResult;
        }
    }

    /// <summary>Locator that returns configured interpreters instead of searching the machine.</summary>
    internal sealed class FakePythonExecutableLocator : IPythonExecutableLocator
    {
        public PythonExecutable Executable;
        public string Error = PythonExecutableLocator.MissingPythonError;
        public string RuffPath;

        public bool TryLocate(string projectDir, string solutionDir, string pyprojPath, out PythonExecutable executable, out string error)
        {
            return Resolve(out executable, out error);
        }

        public bool TryLocateGlobal(out PythonExecutable executable, out string error)
        {
            return Resolve(out executable, out error);
        }

        public bool TryLocateRuff(PythonExecutable python, out string ruffPath)
        {
            ruffPath = RuffPath;
            return RuffPath != null;
        }

        private bool Resolve(out PythonExecutable executable, out string error)
        {
            executable = Executable;
            error = Executable == null ? Error : null;
            return Executable != null;
        }
    }

    /// <summary>Detector that answers with a fixed runner kind.</summary>
    internal sealed class FakePythonTestRunnerDetector : IPythonTestRunnerDetector
    {
        public PythonTestRunnerKind Kind = PythonTestRunnerKind.Unittest;

        public Task<PythonTestRunnerKind> DetectAsync(
            PythonExecutable python, string workingDirectory, string pyProjectPath, CancellationToken cancellationToken)
        {
            return Task.FromResult(Kind);
        }
    }

    /// <summary>Temporary folder with helpers for building a small project layout.</summary>
    internal sealed class TempFolder : IDisposable
    {
        public TempFolder()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lmlocal_python_tests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public string CreateFile(string relativePath, string content = "")
        {
            string path = System.IO.Path.Combine(Path, relativePath);
            string directory = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            File.WriteAllText(path, content);
            return path;
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path))
                    Directory.Delete(Path, true);
            }
            catch (Exception)
            {
                // A locked file of the test must not fail the suite.
            }
        }
    }
}
