using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Cpp
{
    /// <summary>Result of one C++ tool run.</summary>
    internal sealed class CppProcessResult
    {
        public int ExitCode { get; set; }

        public string StdOut { get; set; }

        public string StdErr { get; set; }

        /// <summary>True when the run was stopped by its timeout and the process tree was killed.</summary>
        public bool TimedOut { get; set; }

        /// <summary>True when stdout or stderr exceeded the capture limit and its middle was dropped, or a pipe stayed open.</summary>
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

    /// <summary>Runs C++ tools and test binaries with a closed stdin, a timeout and bounded output.</summary>
    internal interface ICppProcessRunner
    {
        /// <summary>Runs the tool; cancellation throws, a timeout sets <see cref="CppProcessResult.TimedOut"/>.</summary>
        Task<CppProcessResult> RunAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken,
            IDictionary<string, string> environmentOverrides = null,
            int maxOutputChars = CppProcessRunner.DefaultMaxOutputChars);
    }

    internal sealed class CppProcessRunner : ICppProcessRunner
    {
        /// <summary>Default cap (chars) for each of stdout/stderr.</summary>
        public const int DefaultMaxOutputChars = 1 * 1024 * 1024;

        /// <summary>How long to keep reading the pipes after the process exited or was killed.</summary>
        private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(2);

        private static readonly Encoding Utf8 = new UTF8Encoding(false);

        public async Task<CppProcessResult> RunAsync(
            string executablePath,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken,
            IDictionary<string, string> environmentOverrides = null,
            int maxOutputChars = DefaultMaxOutputChars)
        {
            if (string.IsNullOrEmpty(executablePath))
                throw new ArgumentException("The executable path is empty.", nameof(executablePath));
            if (timeout <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(timeout), "Timeout must be greater than zero.");
            if (maxOutputChars <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxOutputChars), "maxOutputChars must be greater than zero.");

            cancellationToken.ThrowIfCancellationRequested();

            ProcessStartInfo startInfo = CreateStartInfo(executablePath, arguments, workingDirectory, environmentOverrides);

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

                CloseStandardInput(process);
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
                    catch (Exception ex) { InternalLogger.Debug($"CppProcessRunner: WaitForExit flush failed: {ex.Message}"); }
                }

                bool drained = await WaitBoundedAsync(reads).ConfigureAwait(false);

                if (cancelled)
                    throw new OperationCanceledException("The process run was cancelled before it completed.", cancellationToken);

                int exitCode = process.HasExited ? process.ExitCode : -1;

                return new CppProcessResult
                {
                    ExitCode = timedOut ? -1 : exitCode,
                    StdOut = stdout.ToString(),
                    StdErr = stderr.ToString(),
                    TimedOut = timedOut,
                    OutputTruncated = stdout.Truncated || stderr.Truncated || !drained
                };
            }
        }

        /// <summary>Start information with UTF-8 streams and English diagnostics on any locale.</summary>
        internal static ProcessStartInfo CreateStartInfo(
            string executablePath,
            IReadOnlyList<string> arguments,
            string workingDirectory,
            IDictionary<string, string> environmentOverrides)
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

            startInfo.EnvironmentVariables["VSLANG"] = "1033";
            startInfo.EnvironmentVariables["DOTNET_CLI_UI_LANGUAGE"] = "en";
            startInfo.EnvironmentVariables["LC_ALL"] = "C";

            if (environmentOverrides != null)
            {
                foreach (KeyValuePair<string, string> pair in environmentOverrides)
                {
                    if (string.IsNullOrEmpty(pair.Key))
                        continue;

                    startInfo.EnvironmentVariables[pair.Key] = pair.Value ?? string.Empty;
                }
            }

            return startInfo;
        }

        private static string ResolveWorkingDirectory(string workingDirectory)
        {
            if (!string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory))
                return workingDirectory;

            return Path.GetTempPath();
        }

        private static CppProcessResult StartFailure(string executablePath, string reason)
        {
            return new CppProcessResult
            {
                ExitCode = -1,
                StdOut = string.Empty,
                StdErr = $"Failed to start '{executablePath}': {reason}"
            };
        }

        /// <summary>Closes stdin so a test waiting for input fails instead of hanging.</summary>
        private static void CloseStandardInput(Process process)
        {
            try
            {
                process.StandardInput.Close();
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException)
            {
                InternalLogger.Debug($"CppProcessRunner: closing stdin did not complete: {ex.Message}");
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
                InternalLogger.Debug($"CppProcessRunner: reading the process output stopped: {ex.Message}");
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
    }
}
