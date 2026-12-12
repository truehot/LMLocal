using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Python
{
    /// <summary>
    /// Result of one Python (or ruff) process run.
    /// </summary>
    internal sealed class PythonProcessResult
    {
        public int ExitCode { get; set; }
        public string StdOut { get; set; }
        public string StdErr { get; set; }
        public bool Cancelled { get; set; }
        public bool TimedOut { get; set; }

        /// <summary>
        /// True when stdout or stderr exceeded the capture limit and its middle was dropped, or a pipe stayed open.
        /// </summary>
        public bool OutputTruncated { get; set; }

        /// <summary>stdout followed by stderr, the text a diagnostic parser reads.</summary>
        public string Combined
        {
            get
            {
                string output = StdOut ?? string.Empty;
                if (string.IsNullOrEmpty(StdErr))
                    return output;

                return output.Length == 0 ? StdErr : output + Environment.NewLine + StdErr;
            }
        }
    }

    /// <summary>
    /// Runs python.exe and standalone tools next to it (ruff) with UTF-8 output, a closed stdin, a timeout, bounded
    /// output and process-tree termination on cancellation.
    /// </summary>
    internal interface IPythonProcessRunner
    {
        /// <summary>Runs <paramref name="arguments"/> with the interpreter; cancellation is reported via <see cref="PythonProcessResult.Cancelled"/> (throws if already cancelled) and timeout via <see cref="PythonProcessResult.TimedOut"/>.</summary>
        Task<PythonProcessResult> RunAsync(
            PythonExecutable python,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken,
            string standardInput = null,
            int maxOutputChars = PythonProcessRunner.DefaultMaxOutputChars);

        /// <summary>
        /// Runs an executable that is not the interpreter itself (ruff.exe) in the same environment.
        /// </summary>
        Task<PythonProcessResult> RunExecutableAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken,
            int maxOutputChars = PythonProcessRunner.DefaultMaxOutputChars);

        /// <summary>
        /// Blocking run for the syntax check, which the file tools call synchronously.
        /// </summary>
        PythonProcessResult RunSync(
            PythonExecutable python,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan timeout,
            string standardInput = null,
            int maxOutputChars = PythonProcessRunner.DefaultMaxOutputChars);
    }

    internal sealed class PythonProcessRunner : IPythonProcessRunner
    {
        /// <summary>
        /// Default cap (chars) for each of stdout/stderr. Beyond this the middle of the stream is dropped.
        /// </summary>
        public const int DefaultMaxOutputChars = 1 * 1024 * 1024;

        /// <summary>
        /// How long to keep reading after the process exited or was killed; an orphaned child can hold the pipes much longer.
        /// </summary>
        private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(2);

        private static readonly Encoding Utf8 = new UTF8Encoding(false);

        public Task<PythonProcessResult> RunAsync(
            PythonExecutable python,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken,
            string standardInput = null,
            int maxOutputChars = DefaultMaxOutputChars)
        {
            if (python == null)
                throw new ArgumentNullException(nameof(python));

            return RunProcessAsync(python.ExecutablePath, MergeArguments(python.PrefixArgs, arguments), workingDirectory, timeout, cancellationToken, standardInput, maxOutputChars);
        }

        public Task<PythonProcessResult> RunExecutableAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken,
            int maxOutputChars = DefaultMaxOutputChars)
        {
            return RunProcessAsync(executablePath, arguments, workingDirectory, timeout, cancellationToken, null, maxOutputChars);
        }

        public PythonProcessResult RunSync(
            PythonExecutable python,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan timeout,
            string standardInput = null,
            int maxOutputChars = DefaultMaxOutputChars)
        {
            if (python == null)
                throw new ArgumentNullException(nameof(python));
            if (string.IsNullOrEmpty(python.ExecutablePath))
                throw new ArgumentException("The interpreter path is empty.", nameof(python));
            if (timeout <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(timeout), "Timeout must be greater than zero.");
            if (maxOutputChars <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxOutputChars), "maxOutputChars must be greater than zero.");

            ProcessStartInfo startInfo = CreateStartInfo(python.ExecutablePath, MergeArguments(python.PrefixArgs, arguments), workingDirectory);

            using (var process = new Process { StartInfo = startInfo })
            {
                try
                {
                    if (!process.Start())
                        return StartFailure(python.ExecutablePath, "Process.Start returned false.");
                }
                catch (Exception ex)
                {
                    return StartFailure(python.ExecutablePath, ex.Message);
                }

                var stdout = new HeadTailBuffer(maxOutputChars);
                var stderr = new HeadTailBuffer(maxOutputChars);

                // Pump stdin and both output pipes concurrently so a large stdin cannot block before WaitForExit(timeoutMs).
                Task input = WriteStandardInputAsync(process, standardInput);
                Task reads = Task.WhenAll(ReadToEndAsync(process.StandardOutput, stdout), ReadToEndAsync(process.StandardError, stderr));

                bool timedOut = false;
                bool exited;
                int timeoutMs = (int)Math.Min(int.MaxValue, Math.Max(1, timeout.TotalMilliseconds));
                try
                {
                    exited = process.WaitForExit(timeoutMs);
                }
                catch (Exception ex)
                {
                    InternalLogger.Warn("PythonProcessRunner: waiting for the process failed", ex);
                    exited = false;
                }

                if (!exited)
                {
                    timedOut = true;
                    ProcessTreeKiller.TryKill(process);
                }
                else
                {
                    try { process.WaitForExit(); }
                    catch (Exception ex) { InternalLogger.Debug($"PythonProcessRunner: WaitForExit flush failed: {ex.Message}"); }
                }

                bool drained = WaitBoundedSync(reads);
                WaitBoundedSync(input);

                return new PythonProcessResult
                {
                    ExitCode = timedOut || !process.HasExited ? -1 : process.ExitCode,
                    StdOut = stdout.ToString(),
                    StdErr = stderr.ToString(),
                    TimedOut = timedOut,
                    OutputTruncated = stdout.Truncated || stderr.Truncated || !drained
                };
            }
        }

        private static async Task<PythonProcessResult> RunProcessAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken,
            string standardInput,
            int maxOutputChars)
        {
            if (string.IsNullOrEmpty(executablePath))
                throw new ArgumentException("The executable path is empty.", nameof(executablePath));
            if (timeout <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(timeout), "Timeout must be greater than zero.");
            if (maxOutputChars <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxOutputChars), "maxOutputChars must be greater than zero.");

            cancellationToken.ThrowIfCancellationRequested();

            ProcessStartInfo startInfo = CreateStartInfo(executablePath, arguments, workingDirectory);

            using (var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true })
            {
                var exited = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                process.Exited += (sender, e) => exited.TrySetResult(true);

                try
                {
                    if (!process.Start())
                        return StartFailure(executablePath, "Process.Start returned false.");
                }
                catch (Exception ex)
                {
                    return StartFailure(executablePath, ex.Message);
                }

                var stdout = new HeadTailBuffer(maxOutputChars);
                var stderr = new HeadTailBuffer(maxOutputChars);

                Task input = WriteStandardInputAsync(process, standardInput);
                Task reads = Task.WhenAll(ReadToEndAsync(process.StandardOutput, stdout), ReadToEndAsync(process.StandardError, stderr));

                bool cancelled = false;
                bool timedOut = false;

                using (var timeoutCts = new CancellationTokenSource(timeout))
                using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token))
                using (linkedCts.Token.Register(() => exited.TrySetCanceled()))
                {
                    try
                    {
                        await exited.Task.ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        cancelled = cancellationToken.IsCancellationRequested;
                        timedOut = !cancelled;
                        ProcessTreeKiller.TryKill(process);
                    }
                }

                if (process.HasExited)
                {
                    try { process.WaitForExit(); }
                    catch (Exception ex) { InternalLogger.Debug($"PythonProcessRunner: WaitForExit flush failed: {ex.Message}"); }
                }

                bool drained = await WaitBoundedAsync(reads).ConfigureAwait(false);
                await WaitBoundedAsync(input).ConfigureAwait(false);

                int exitCode = process.HasExited ? process.ExitCode : -1;

                return new PythonProcessResult
                {
                    ExitCode = cancelled || timedOut ? -1 : exitCode,
                    StdOut = stdout.ToString(),
                    StdErr = stderr.ToString(),
                    Cancelled = cancelled,
                    TimedOut = timedOut,
                    OutputTruncated = stdout.Truncated || stderr.Truncated || !drained
                };
            }
        }

        /// <summary>
        /// Start information shared by every run: UTF-8 streams, the working directory of the check, and variables that
        /// keep Python from writing .pyc files or localize its diagnostics.
        /// </summary>
        internal static ProcessStartInfo CreateStartInfo(string executablePath, IReadOnlyList<string> arguments, string workingDirectory)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = executablePath,
                Arguments = CommandLineEscaper.JoinAll(arguments),
                WorkingDirectory = ResolveWorkingDirectory(workingDirectory),
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Utf8,
                StandardErrorEncoding = Utf8
            };

            // Warnings and errors stay English; a cyrillic Windows code page must not break the captured text.
            startInfo.EnvironmentVariables["PYTHONUTF8"] = "1";
            startInfo.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
            startInfo.EnvironmentVariables["PYTHONDONTWRITEBYTECODE"] = "1";
            startInfo.EnvironmentVariables["LANG"] = "C.UTF-8";
            return startInfo;
        }

        private static string ResolveWorkingDirectory(string workingDirectory)
        {
            if (!string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory))
                return workingDirectory;

            return Path.GetTempPath();
        }

        /// <summary>Merges launcher prefix args with script args, adding <c>-B -X utf8</c> under <c>-I</c> because isolated mode ignores PYTHON* env vars.</summary>
        internal static List<string> MergeArguments(IReadOnlyList<string> prefixArgs, IReadOnlyList<string> arguments)
        {
            var merged = new List<string>();
            if (prefixArgs != null)
                merged.AddRange(prefixArgs);
            if (arguments == null)
                return merged;

            bool hasIsolated = false;
            bool hasNoBytecode = false;
            bool hasUtf8Option = false;
            for (int i = 0; i < arguments.Count; i++)
            {
                string arg = arguments[i];
                if (arg == "-I")
                    hasIsolated = true;
                else if (arg == "-B")
                    hasNoBytecode = true;
                else if (arg == "-X" && i + 1 < arguments.Count && string.Equals(arguments[i + 1], "utf8", StringComparison.OrdinalIgnoreCase))
                    hasUtf8Option = true;
                else if (string.Equals(arg, "-Xutf8", StringComparison.OrdinalIgnoreCase))
                    hasUtf8Option = true;
            }

            bool injected = false;
            foreach (string arg in arguments)
            {
                merged.Add(arg);
                if (hasIsolated && !injected && arg == "-I")
                {
                    if (!hasNoBytecode)
                        merged.Add("-B");
                    if (!hasUtf8Option)
                    {
                        merged.Add("-X");
                        merged.Add("utf8");
                    }
                    injected = true;
                }
            }

            return merged;
        }

        private static PythonProcessResult StartFailure(string executablePath, string reason)
        {
            return new PythonProcessResult
            {
                ExitCode = -1,
                StdOut = string.Empty,
                StdErr = $"Failed to start '{executablePath}': {reason}"
            };
        }

        /// <summary>
        /// Writes the payload as UTF-8 without a BOM and closes stdin, so a script that asks for input fails instead of hanging.
        /// </summary>
        private static async Task WriteStandardInputAsync(Process process, string standardInput)
        {
            try
            {
                if (!string.IsNullOrEmpty(standardInput))
                {
                    byte[] bytes = Utf8.GetBytes(standardInput);
                    await process.StandardInput.BaseStream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
                    await process.StandardInput.BaseStream.FlushAsync().ConfigureAwait(false);
                }

                process.StandardInput.Close();
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException)
            {
                InternalLogger.Debug($"PythonProcessRunner: writing stdin did not complete: {ex.Message}");
            }
        }

        private static async Task ReadToEndAsync(StreamReader reader, HeadTailBuffer buffer)
        {
            var chunk = new char[8192];
            try
            {
                int read;
                while ((read = await reader.ReadAsync(chunk, 0, chunk.Length).ConfigureAwait(false)) > 0)
                    buffer.Append(new string(chunk, 0, read));
            }
            catch (Exception ex)
            {
                InternalLogger.Debug($"PythonProcessRunner: reading the process output stopped: {ex.Message}");
            }
        }

        /// <summary>True when the read finished within <see cref="DrainTimeout"/>.</summary>
        private static async Task<bool> WaitBoundedAsync(Task task)
        {
            if (task == null)
                return true;

#pragma warning disable VSTHRD003
            return await Task.WhenAny(task, Task.Delay(DrainTimeout)).ConfigureAwait(false) == task;
#pragma warning restore VSTHRD003
        }

        private static bool WaitBoundedSync(Task task)
        {
            if (task == null)
                return true;

            try
            {
                // Thread-pool pipe I/O with ConfigureAwait(false) never needs the VS main thread, so the bounded wait cannot deadlock.
#pragma warning disable VSTHRD002
                return task.Wait(DrainTimeout);
#pragma warning restore VSTHRD002
            }
            catch (AggregateException)
            {
                return true;
            }
        }
    }
}
