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
        public PythonInvocation(string executablePath, IReadOnlyList<string> arguments, string workingDirectory, string standardInput, IReadOnlyList<string> removedVariables = null, IReadOnlyDictionary<string, string> environmentVariables = null)
        {
            ExecutablePath = executablePath;
            Arguments = new List<string>(arguments);
            WorkingDirectory = workingDirectory;
            StandardInput = standardInput;
            RemovedVariables = removedVariables == null ? new List<string>() : new List<string>(removedVariables);
            EnvironmentVariables = new Dictionary<string, string>();
            if (environmentVariables != null)
            {
                foreach (var variable in environmentVariables)
                    EnvironmentVariables[variable.Key] = variable.Value;
            }
        }

        public string ExecutablePath { get; }

        public List<string> Arguments { get; }

        public string WorkingDirectory { get; }

        public string StandardInput { get; }

        /// <summary>Variables the run was asked to remove from its environment.</summary>
        public List<string> RemovedVariables { get; }

        /// <summary>Variables the run was asked to add or replace.</summary>
        public Dictionary<string, string> EnvironmentVariables { get; }

        public string ArgumentLine => string.Join(" ", Arguments);
    }

    /// <summary>Records the exact argv/stdin and returns a canned result; no real process in unit tests.</summary>
    internal sealed class FakeToolProcessRunner : IToolProcessRunner
    {
        public readonly List<PythonInvocation> Invocations = new List<PythonInvocation>();

        public Func<PythonInvocation, ToolProcessResult> Handler;

        public ToolProcessResult DefaultResult = new ToolProcessResult { ExitCode = 0, StdOut = string.Empty, StdErr = string.Empty };

        public Task<ToolProcessResult> RunAsync(
            PythonExecutable python,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken,
            string standardInput = null,
            int maxOutputChars = ToolProcessRunner.DefaultMaxOutputChars)
        {
            return Task.FromResult(Record(python.ExecutablePath, arguments, workingDirectory, standardInput));
        }

        public Task<ToolProcessResult> RunExecutableAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken,
            int maxOutputChars = ToolProcessRunner.DefaultMaxOutputChars,
            IReadOnlyDictionary<string, string> environmentVariables = null)
        {
            return Task.FromResult(Record(executablePath, arguments, workingDirectory, null, null, environmentVariables));
        }

        public ToolProcessResult RunSync(
            PythonExecutable python,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan timeout,
            string standardInput = null,
            int maxOutputChars = ToolProcessRunner.DefaultMaxOutputChars)
        {
            return Record(python.ExecutablePath, arguments, workingDirectory, standardInput);
        }

        public ToolProcessResult RunExecutableSync(
            string executablePath,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan timeout,
            string standardInput = null,
            IReadOnlyList<string> removedVariables = null,
            int maxOutputChars = ToolProcessRunner.DefaultMaxOutputChars)
        {
            return Record(executablePath, arguments, workingDirectory, standardInput, removedVariables);
        }

        private ToolProcessResult Record(string executablePath, IReadOnlyList<string> arguments, string workingDirectory, string standardInput, IReadOnlyList<string> removedVariables = null, IReadOnlyDictionary<string, string> environmentVariables = null)
        {
            var invocation = new PythonInvocation(executablePath, arguments, workingDirectory, standardInput, removedVariables, environmentVariables);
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
