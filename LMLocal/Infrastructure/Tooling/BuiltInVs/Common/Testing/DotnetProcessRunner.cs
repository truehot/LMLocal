using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing
{
    /// <summary>
    /// Result of a `dotnet` process run.
    /// </summary>
    internal sealed class DotnetProcessResult
    {
        public int ExitCode { get; set; }
        public string StdOut { get; set; }
        public string StdErr { get; set; }
        public bool Cancelled { get; set; }
        public bool TimedOut { get; set; }

        /// <summary>
        /// True when stdout or stderr exceeded the capture limit and its middle was dropped.
        /// </summary>
        public bool OutputTruncated { get; set; }
    }

    /// <summary>
    /// Runs `dotnet <arguments>` with a timeout, capturing stdout/stderr via async events with a bounded buffer so huge logs cannot exhaust memory.
    /// </summary>
    internal static class DotnetProcessRunner
    {
        /// <summary>
        /// Default cap (chars) for each of stdout/stderr. Beyond this the middle of the stream is dropped.
        /// </summary>
        public const int DefaultMaxOutputSize = 1 * 1024 * 1024;

        public static async Task<DotnetProcessResult> RunAsync(
            string arguments,
            string workingDirectory,
            TimeSpan timeout,
            CancellationToken cancellationToken,
            int maxOutputSize = DefaultMaxOutputSize)
        {
            if (string.IsNullOrWhiteSpace(arguments))
                throw new ArgumentException("Arguments must be a non-empty string.", nameof(arguments));
            if (string.IsNullOrWhiteSpace(workingDirectory) || !Directory.Exists(workingDirectory))
                throw new ArgumentException($"Working directory does not exist: {workingDirectory}", nameof(workingDirectory));
            if (timeout <= TimeSpan.Zero)
                throw new ArgumentOutOfRangeException(nameof(timeout), "Timeout must be greater than zero.");
            if (maxOutputSize <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxOutputSize), "maxOutputSize must be greater than zero.");

            string dotnetPath = ExecutablePath.FindInPath("dotnet.exe");
            if (dotnetPath == null)
            {
                return new DotnetProcessResult
                {
                    ExitCode = -1,
                    StdErr = "Failed to start 'dotnet': dotnet.exe was not found in PATH.",
                    StdOut = string.Empty
                };
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = dotnetPath,
                Arguments = arguments,
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            // TestOutputParser reads the English summary; without this dotnet follows the language of Visual Studio.
            startInfo.EnvironmentVariables["DOTNET_CLI_UI_LANGUAGE"] = "en";

            using (var process = new Process { StartInfo = startInfo })
            {
                var stdoutBuffer = new HeadTailBuffer(maxOutputSize);
                var stderrBuffer = new HeadTailBuffer(maxOutputSize);

                process.OutputDataReceived += (s, e) => stdoutBuffer.AppendLine(e.Data);
                process.ErrorDataReceived += (s, e) => stderrBuffer.AppendLine(e.Data);

                try
                {
                    process.Start();
                }
                catch (Exception ex)
                {
                    return new DotnetProcessResult
                    {
                        ExitCode = -1,
                        StdErr = $"Failed to start 'dotnet': {ex.Message}",
                        StdOut = string.Empty
                    };
                }

                process.BeginOutputReadLine();
                process.BeginErrorReadLine();

                bool cancelled = false;
                bool timedOut = false;

                using (var timeoutCts = new CancellationTokenSource(timeout))
                using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token))
                {
                    try
                    {
                        await Task.Run(
                            () =>
                            {
                                while (!process.WaitForExit(3000))
                                    linkedCts.Token.ThrowIfCancellationRequested();
                            },
                            linkedCts.Token).ConfigureAwait(false);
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
                    catch (Exception ex) { InternalLogger.Warn("DotnetProcessRunner: WaitForExit flush failed", ex); }
                }

                int exitCode = process.HasExited ? process.ExitCode : -1;

                return new DotnetProcessResult
                {
                    ExitCode = cancelled || timedOut ? -1 : exitCode,
                    StdOut = stdoutBuffer.ToString(),
                    StdErr = stderrBuffer.ToString(),
                    Cancelled = cancelled,
                    TimedOut = timedOut,
                    OutputTruncated = stdoutBuffer.Truncated || stderrBuffer.Truncated
                };
            }
        }
    }
}
