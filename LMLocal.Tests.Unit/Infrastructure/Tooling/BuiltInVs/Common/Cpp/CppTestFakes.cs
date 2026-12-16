using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Cpp;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Cpp
{
    /// <summary>One recorded call of <see cref="FakeCppProcessRunner"/>.</summary>
    internal sealed class FakeCppRun
    {
        public FakeCppRun(
            string executablePath,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan timeout,
            IDictionary<string, string> environmentOverrides)
        {
            ExecutablePath = executablePath;
            Arguments = arguments;
            WorkingDirectory = workingDirectory;
            Timeout = timeout;
            EnvironmentOverrides = environmentOverrides;
        }

        public string ExecutablePath { get; }

        public IReadOnlyList<string> Arguments { get; }

        public string WorkingDirectory { get; }

        public TimeSpan Timeout { get; }

        public IDictionary<string, string> EnvironmentOverrides { get; }
    }

    /// <summary>Records every run and answers with a configured result; no process is started.</summary>
    internal sealed class FakeCppProcessRunner : ICppProcessRunner
    {
        private readonly object _gate = new object();
        private readonly List<FakeCppRun> _runs = new List<FakeCppRun>();

        /// <summary>Result of a run when <see cref="Responder"/> is not set.</summary>
        public CppProcessResult Result { get; set; } = new CppProcessResult { ExitCode = 0, StdOut = string.Empty, StdErr = string.Empty };

        /// <summary>Optional per-call answer, for a search that has to try several sources.</summary>
        public Func<FakeCppRun, CppProcessResult> Responder { get; set; }

        public IReadOnlyList<FakeCppRun> Runs
        {
            get
            {
                lock (_gate)
                    return _runs.ToArray();
            }
        }

        public CppProcessResult LastResult { get; private set; }

        public Task<CppProcessResult> RunAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken,
            IDictionary<string, string> environmentOverrides = null,
            int maxOutputChars = CppProcessRunner.DefaultMaxOutputChars)
        {
            var run = new FakeCppRun(executablePath, arguments, workingDirectory, timeout, environmentOverrides);
            lock (_gate)
                _runs.Add(run);

            cancellationToken.ThrowIfCancellationRequested();

            CppProcessResult result = Responder != null ? Responder(run) : Result;
            LastResult = result;
            return Task.FromResult(result);
        }
    }

    /// <summary>Answers the <c>vstest.console.exe</c> search with a configured path or error.</summary>
    internal sealed class FakeCppToolchainLocator : ICppToolchainLocator
    {
        public FakeCppToolchainLocator(string path = null, string error = null)
        {
            Path = path;
            Error = error;
        }

        public string Path { get; set; }

        public string Error { get; set; }

        public int Calls { get; private set; }

        public TimeSpan LastTimeout { get; private set; }

        /// <summary>Time the search takes before it answers.</summary>
        public TimeSpan Delay { get; set; }

        public async Task<CppToolchainLocateResult> TryLocateVsTestAsync(TimeSpan timeout, CancellationToken cancellationToken)
        {
            Calls++;
            LastTimeout = timeout;
            cancellationToken.ThrowIfCancellationRequested();
            if (Delay > TimeSpan.Zero)
                await Task.Delay(Delay, cancellationToken).ConfigureAwait(false);

            return new CppToolchainLocateResult(Path, Error);
        }
    }

    /// <summary>Answers the framework detection with a configured kind or error and records the calls.</summary>
    internal sealed class FakeCppTestFrameworkDetector : ICppTestFrameworkDetector
    {
        public FakeCppTestFrameworkDetector(CppTestFrameworkKind kind = CppTestFrameworkKind.GoogleTest, string error = null)
        {
            Kind = kind;
            Error = error;
        }

        public CppTestFrameworkKind Kind { get; set; }

        public string Error { get; set; }

        public int Calls { get; private set; }

        public TimeSpan LastTimeout { get; private set; }

        /// <summary>Time the detection takes before it answers, as a --help probe would.</summary>
        public TimeSpan Delay { get; set; }

        /// <summary>Called after <see cref="Delay"/>, before the answer, to change the world while the detection ran.</summary>
        public Action AfterDelay { get; set; }

        public async Task<CppTestFrameworkDetection> DetectAsync(CppTestTarget target, TimeSpan probeTimeout, CancellationToken cancellationToken)
        {
            Calls++;
            LastTimeout = probeTimeout;
            cancellationToken.ThrowIfCancellationRequested();
            if (Delay > TimeSpan.Zero)
                await Task.Delay(Delay, cancellationToken).ConfigureAwait(false);

            AfterDelay?.Invoke();
            return Error != null
                ? CppTestFrameworkDetection.Rejected(Error)
                : CppTestFrameworkDetection.Detected(Kind);
        }
    }
}
