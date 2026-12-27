using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting
{
    internal enum ScriptSandboxState
    {
        /// <summary>No check in this Visual Studio session yet.</summary>
        NotChecked,
        Ready,
        Failed
    }

    /// <summary>Result of the sandbox check, kept until Visual Studio restarts or the sandbox is reset.</summary>
    internal sealed class ScriptSandboxStatus
    {
        public ScriptSandboxStatus(ScriptSandboxState state, string message, int? hresult = null)
        {
            State = state;
            Message = message;
            HResult = hresult;
        }

        public ScriptSandboxState State { get; }

        public string Message { get; }

        public int? HResult { get; }

        /// <summary>Text of the Scripts dialog: "AppContainer ✓" or the failure with its code.</summary>
        public string Describe()
        {
            switch (State)
            {
                case ScriptSandboxState.Ready:
                    return "AppContainer ready";
                case ScriptSandboxState.Failed:
                    return HResult.HasValue
                        ? $"Sandbox unavailable: 0x{HResult.Value:X8} ({Message})"
                        : "Sandbox unavailable: " + Message;
                default:
                    return "Not checked yet";
            }
        }

        internal static readonly ScriptSandboxStatus NotChecked = new ScriptSandboxStatus(ScriptSandboxState.NotChecked, "Not checked yet");
    }

    /// <summary>Answers the script API calls of one run (see <see cref="ScriptBroker"/>).</summary>
    internal interface IScriptCallHandler
    {
        Task<ScriptReplyMessage> HandleAsync(ScriptCallMessage call, CancellationToken stop);
    }

    /// <summary>How one script run ended.</summary>
    internal sealed class ScriptHostRunResult
    {
        /// <summary>The host's last message; null when the process ended without one (killed, crashed, timed out).</summary>
        public ScriptCompletionMessage Completion { get; set; }

        public bool TimedOut { get; set; }

        /// <summary>False when the run ended before a process started, such as the time limit expiring while waiting for a free slot.</summary>
        public bool ProcessStarted { get; set; }

        public uint? ExitCode { get; set; }

        /// <summary>What the host wrote to stderr, such as the runtime's message about a stack overflow.</summary>
        public string StandardError { get; set; }

        public long DurationMs { get; set; }

        /// <summary>Why the host stopped the run itself, such as a message too large to read; null otherwise.</summary>
        public string HostError { get; set; }

        /// <summary>A problem while stopping the run and releasing its resources; null when the cleanup finished as expected.</summary>
        public string CleanupError { get; set; }
    }

    internal interface IScriptSandbox
    {
        ScriptSandboxStatus Status { get; }

        /// <summary>True while at least one script host runs; the reset button waits for that.</summary>
        bool IsRunning { get; }

        /// <summary>
        /// Prepares the sandbox once per Visual Studio session: profile, ACE on the host folder, cleanup, a probe start.
        /// <paramref name="force"/> repeats it (the scripts were just switched on).
        /// </summary>
        Task<ScriptSandboxStatus> CheckAsync(bool force, CancellationToken cancellationToken);

        /// <summary>Deletes the profile and every scratch folder, then checks again.</summary>
        Task<ScriptSandboxStatus> ResetAsync(CancellationToken cancellationToken);

        Task<ScriptHostRunResult> RunAsync(byte[] assembly, byte[] pdb, IReadOnlyList<string> args, long memoryLimitBytes,
            IScriptCallHandler handler, TimeSpan timeout, CancellationToken cancellationToken);
    }

    /// <summary>
    /// Runs <c>LMLocal.ScriptHost.exe</c> in the AppContainer and relays its API calls; at most two hosts at a time.
    /// </summary>
    internal sealed class ScriptSandbox : IScriptSandbox
    {
        internal const string ProfileName = "LMLocal.ScriptSandbox";

        private const int MaxParallelRuns = 2;
        private const int MaxStandardErrorChars = 16 * 1024;

        /// <summary>The 10 MB output the host keeps, JSON-escaped, plus the largest scratch write.</summary>
        private const int MaxMessageChars = 64 * 1024 * 1024;

        /// <summary>Time the host gets to exit after the exchange ended before it is killed.</summary>
        private const int ProcessExitWaitMs = 3000;

        /// <summary>Time a killed host gets to be gone before the cleanup reports an error.</summary>
        private const int KillWaitMs = 3000;

        /// <summary>Window to read the last completion message after the process exited before stdout is closed.</summary>
        private const int LastMessageGraceMs = 1000;

        /// <summary>Time the cleanup gives the watcher on top of its own exit and kill waits.</summary>
        private const int WatcherSlackMs = 1000;

        /// <summary>Buffer of the host's stdin writer and stdout reader, the size of the pipe buffer, so a large message takes few pipe operations.</summary>
        private const int PipeBufferSize = 64 * 1024;

        private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(20);
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        private readonly ISandboxHost _host;
        private readonly Func<string> _chatFolder;
        private readonly Func<string> _scriptHostPath;
        private readonly string _profileName;
        private readonly SemaphoreSlim _runSlots = new SemaphoreSlim(MaxParallelRuns, MaxParallelRuns);
        private readonly SemaphoreSlim _checkLock = new SemaphoreSlim(1, 1);

        private volatile ScriptSandboxStatus _status = ScriptSandboxStatus.NotChecked;
        private string _sid;
        private int _running;

        public ScriptSandbox(ISandboxHost host, Func<string> chatFolder, Func<string> scriptHostPath = null, string profileName = ProfileName)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _chatFolder = chatFolder ?? throw new ArgumentNullException(nameof(chatFolder));
            _scriptHostPath = scriptHostPath ?? ScriptHostLocator.Find;
            _profileName = profileName;
        }

        public ScriptSandboxStatus Status => _status;

        public bool IsRunning => Volatile.Read(ref _running) > 0;

        public async Task<ScriptSandboxStatus> CheckAsync(bool force, CancellationToken cancellationToken)
        {
            if (!force && _status.State != ScriptSandboxState.NotChecked)
                return _status;

            await _checkLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!force && _status.State != ScriptSandboxState.NotChecked)
                    return _status;

                _status = await Task.Run(() => CheckCoreAsync(cancellationToken), cancellationToken).ConfigureAwait(false);
                InternalLogger.Info("Script sandbox check: " + _status.Describe());
                return _status;
            }
            finally
            {
                _checkLock.Release();
            }
        }

        public async Task<ScriptSandboxStatus> ResetAsync(CancellationToken cancellationToken)
        {
            int taken = 0;
            while (taken < MaxParallelRuns && await _runSlots.WaitAsync(0).ConfigureAwait(false))
                taken++;

            if (taken < MaxParallelRuns)
            {
                if (taken > 0)
                    _runSlots.Release(taken);
                throw new InvalidOperationException("A script is running; reset the sandbox after it ends.");
            }

            try
            {
                await _checkLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                _runSlots.Release(MaxParallelRuns);
                throw;
            }

            try
            {
                await Task.Run(() =>
                {
                    _host.DeleteProfile(_profileName);
                    _sid = null;
                    ScriptScratch.DeleteAll(_chatFolder());
                }, cancellationToken).ConfigureAwait(false);

                _status = ScriptSandboxStatus.NotChecked;
            }
            catch (SandboxException ex)
            {
                _status = new ScriptSandboxStatus(ScriptSandboxState.Failed, ex.Message, ex.HResult);
                return _status;
            }
            finally
            {
                _checkLock.Release();
                _runSlots.Release(MaxParallelRuns);
            }

            return await CheckAsync(true, cancellationToken).ConfigureAwait(false);
        }

        private async Task<ScriptSandboxStatus> CheckCoreAsync(CancellationToken cancellationToken)
        {
            try
            {
                string hostPath = _scriptHostPath();
                if (hostPath == null)
                    return new ScriptSandboxStatus(ScriptSandboxState.Failed, "LMLocal.ScriptHost.exe is not installed with the extension.");

                string sid = _host.EnsureProfile(_profileName);
                _host.EnsureReadAndExecute(Path.GetDirectoryName(hostPath), sid);

                CleanContainerTemp(sid);
                ScriptScratch.DeleteExpired(_chatFolder(), DateTime.UtcNow);

                cancellationToken.ThrowIfCancellationRequested();

                string failure = await ProbeAsync(hostPath, sid, cancellationToken).ConfigureAwait(false);
                if (failure != null)
                    return new ScriptSandboxStatus(ScriptSandboxState.Failed, failure);

                _sid = sid;
                return new ScriptSandboxStatus(ScriptSandboxState.Ready, "AppContainer ready");
            }
            catch (SandboxException ex)
            {
                return new ScriptSandboxStatus(ScriptSandboxState.Failed, ex.Message, ex.HResult);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException)
            {
                return new ScriptSandboxStatus(ScriptSandboxState.Failed, ex.Message, ex.HResult);
            }
        }

        /// <summary>Starts the host with <c>--probe</c>; null when it answered and exited cleanly.</summary>
        private async Task<string> ProbeAsync(string hostPath, string sid, CancellationToken cancellationToken)
        {
            using (ISandboxProcess process = _host.Start(hostPath, "--probe", sid, 0, cancellationToken))
            {
                Task<string> stderr = ReadBoundedAsync(process.StandardError);
                Task<string> stdout = ReadBoundedAsync(process.StandardOutput);

                SandboxWaitResult exit = process.WaitForExit((int)ProbeTimeout.TotalMilliseconds, cancellationToken.CanBeCanceled ? cancellationToken.WaitHandle : null);
                if (exit != SandboxWaitResult.Exited)
                {
                    process.Kill();
                    process.WaitForExit(KillWaitMs);
                    cancellationToken.ThrowIfCancellationRequested();
                    return exit == SandboxWaitResult.TimedOut
                        ? "The script host did not answer the probe within " + ProbeTimeout.TotalSeconds + " s."
                        : "The script host process could not be waited for during the probe.";
                }

                string text = await AwaitWithinAsync(stdout, TimeSpan.FromSeconds(2)).ConfigureAwait(false) ?? string.Empty;

                if (process.ExitCode == 0 && text.IndexOf("\"done\":true", StringComparison.Ordinal) >= 0)
                    return null;

                string error = await AwaitWithinAsync(stderr, TimeSpan.FromSeconds(1)).ConfigureAwait(false) ?? string.Empty;

                return "The script host failed the probe (exit code 0x" + (process.ExitCode ?? 0).ToString("X8", CultureInfo.InvariantCulture) + ")" +
                       (string.IsNullOrWhiteSpace(error) ? "." : ": " + Shorten(error.Trim(), 300));
            }
        }

        private void CleanContainerTemp(string sid)
        {
            try
            {
                string temp = Path.Combine(_host.GetContainerFolder(sid), "Temp");
                if (!Directory.Exists(temp))
                    return;

                foreach (string file in Directory.GetFiles(temp))
                    TryDelete(() => File.Delete(file));

                foreach (string folder in Directory.GetDirectories(temp))
                    TryDelete(() => Directory.Delete(folder, true));
            }
            catch (SandboxException ex)
            {
                InternalLogger.Warn("The container temp folder is unknown: " + ex.Message);
            }
        }

        private static void TryDelete(Action delete)
        {
            try
            {
                delete();
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                InternalLogger.Debug("Container temp entry kept: " + ex.Message);
            }
        }

        public async Task<ScriptHostRunResult> RunAsync(byte[] assembly, byte[] pdb, IReadOnlyList<string> args, long memoryLimitBytes,
            IScriptCallHandler handler, TimeSpan timeout, CancellationToken cancellationToken)
        {
            if (assembly == null) throw new ArgumentNullException(nameof(assembly));
            if (handler == null) throw new ArgumentNullException(nameof(handler));

            var watch = Stopwatch.StartNew();

            using (var timeoutSource = new CancellationTokenSource(timeout))
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutSource.Token))
            {
                try
                {
                    await _runSlots.WaitAsync(linked.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    return new ScriptHostRunResult
                    {
                        TimedOut = true,
                        HostError = $"The script did not start: {MaxParallelRuns} other scripts ran for the whole time limit. Run it again when they end.",
                        DurationMs = watch.ElapsedMilliseconds
                    };
                }

                long waitedMs = watch.ElapsedMilliseconds;
                Interlocked.Increment(ref _running);
                try
                {
                    string sid = _sid;
                    string hostPath = _scriptHostPath();
                    if (sid == null || hostPath == null)
                        throw new InvalidOperationException("The sandbox is not ready; check it first.");

                    ScriptHostRunResult result;
                    try
                    {
                        result = await RunHostAsync(hostPath, sid, assembly, pdb, args, memoryLimitBytes, handler, linked.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        return new ScriptHostRunResult
                        {
                            TimedOut = true,
                            HostError = $"The script did not start within the time limit of {(int)Math.Round(timeout.TotalSeconds)} s.",
                            DurationMs = watch.ElapsedMilliseconds
                        };
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    result.TimedOut = result.Completion == null && result.HostError == null && timeoutSource.IsCancellationRequested;
                    if (result.TimedOut && waitedMs >= 1000)
                        result.HostError = $"The script was stopped at the time limit of {(int)Math.Round(timeout.TotalSeconds)} s, {waitedMs / 1000} s of which went to waiting for other scripts to end.";
                    result.DurationMs = watch.ElapsedMilliseconds;
                    return result;
                }
                finally
                {
                    Interlocked.Decrement(ref _running);
                    _runSlots.Release();
                }
            }
        }

        private async Task<ScriptHostRunResult> RunHostAsync(string hostPath, string sid, byte[] assembly, byte[] pdb, IReadOnlyList<string> args,
            long memoryLimitBytes, IScriptCallHandler handler, CancellationToken stop)
        {
            var result = new ScriptHostRunResult();
            ISandboxProcess process = _host.Start(hostPath, null, sid, memoryLimitBytes, stop);
            result.ProcessStarted = true;

            var finished = new ManualResetEvent(false);
            CancellationTokenRegistration registration = default;
            Task<string> stderr = null;
            Task<SandboxWaitResult> watcher = null;
            StreamWriter writer = null;
            BoundedLineReader reader = null;

            try
            {
                stderr = ReadBoundedAsync(process.StandardError);
                writer = new StreamWriter(process.StandardInput, Utf8, PipeBufferSize) { NewLine = "\n" };
                reader = new BoundedLineReader(new StreamReader(process.StandardOutput, Utf8, false, PipeBufferSize), MaxMessageChars, stop);

                registration = stop.Register(state =>
                {
                    var sandboxProcess = (ISandboxProcess)state;
                    sandboxProcess.Kill();
                    sandboxProcess.StopIo();
                }, process, useSynchronizationContext: false);

                watcher = Task.Factory.StartNew(() => WatchForExit(process, finished), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

                try
                {
                    if (!stop.IsCancellationRequested)
                    {
                        var start = new ScriptStartMessage
                        {
                            Assembly = Convert.ToBase64String(assembly),
                            Pdb = pdb == null ? null : Convert.ToBase64String(pdb),
                            Args = args == null ? new List<string>() : new List<string>(args)
                        };

                        await writer.WriteLineAsync(JsonConvert.SerializeObject(start, Formatting.None)).ConfigureAwait(false);
                        await writer.FlushAsync().ConfigureAwait(false);

                        while (!stop.IsCancellationRequested)
                        {
                            BoundedLine line = await reader.ReadLineAsync().ConfigureAwait(false);
                            if (line == null)
                                break;

                            if (line.IsCut)
                            {
                                result.HostError = $"The script sent a message of {line.Length} characters, over the limit of {MaxMessageChars}; write large text to Scratch in parts.";
                                process.Kill();
                                break;
                            }

                            JObject message = TryParse(line.Text);
                            if (message == null)
                                continue;

                            if (message["done"] != null)
                            {
                                result.Completion = message.ToObject<ScriptCompletionMessage>();
                                break;
                            }

                            if (message["call"] == null)
                                continue;

                            ScriptCallMessage call = message.ToObject<ScriptCallMessage>();
                            ScriptReplyMessage reply = await HandleSafelyAsync(handler, call, stop).ConfigureAwait(false);
                            if (reply == null || stop.IsCancellationRequested)
                                break;

                            await writer.WriteLineAsync(JsonConvert.SerializeObject(reply, Formatting.None)).ConfigureAwait(false);
                            await writer.FlushAsync().ConfigureAwait(false);
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    InternalLogger.Debug("The script host exchange was cancelled.");
                }
                catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
                {
                    InternalLogger.Debug("Script host pipe closed: " + ex.Message);
                }
                catch (JsonException ex)
                {
                    InternalLogger.Warn("A script host message could not be read or written: " + ex.Message);
                }
            }
            finally
            {
                finished.Set();

                try
                {
                    SandboxWaitResult exit;
                    if (watcher == null)
                    {
                        process.Kill();
                        exit = process.WaitForExit(KillWaitMs);
                    }
                    else if (await WaitWithinAsync(watcher, TimeSpan.FromMilliseconds(ProcessExitWaitMs + KillWaitMs + WatcherSlackMs)).ConfigureAwait(false))
                    {
                        exit = await watcher.ConfigureAwait(false);
                    }
                    else
                    {
                        process.Kill();
                        exit = SandboxWaitResult.TimedOut;
                        result.CleanupError = "The script host output watcher did not stop in time.";
                    }

                    if (exit != SandboxWaitResult.Exited && result.CleanupError == null)
                        result.CleanupError = "The script host process did not confirm its exit after it was stopped.";

                    process.StopIo();
                    DisposeQuietly(reader);
                    DisposeQuietly(writer);
                    result.ExitCode = process.ExitCode;
                    if (stderr != null)
                        result.StandardError = await AwaitWithinAsync(stderr, TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                }
                finally
                {
                    registration.Dispose();
                    process.Dispose();
                    if (watcher == null)
                        finished.Dispose();
                    else
                        _ = watcher.ContinueWith((_, state) => ((ManualResetEvent)state).Dispose(), finished, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                }
            }

            return result;
        }

        /// <summary>Runs on its own thread: stops the pipes of a host that exited without a completion message, then gives the host time to exit and kills it.</summary>
        private static SandboxWaitResult WatchForExit(ISandboxProcess process, ManualResetEvent finished)
        {
            SandboxWaitResult wait = process.WaitForExit(Timeout.Infinite, finished);
            if (wait == SandboxWaitResult.Failed)
                return wait;

            if (wait == SandboxWaitResult.Exited && !finished.WaitOne(LastMessageGraceMs))
                process.StopIo();

            wait = process.WaitForExit(ProcessExitWaitMs);
            if (wait == SandboxWaitResult.TimedOut)
            {
                process.Kill();
                wait = process.WaitForExit(KillWaitMs);
            }

            return wait;
        }

        /// <summary>The text of a stream read, or null when it is not done within <paramref name="limit"/>; a failed read counts as empty.</summary>
        private static async Task<string> AwaitWithinAsync(Task<string> read, TimeSpan limit)
        {
            // read is a thread-pool pipe read that never needs the VS main thread, so it cannot deadlock.
#pragma warning disable VSTHRD003
            Task first = await Task.WhenAny(read, Task.Delay(limit)).ConfigureAwait(false);
            if (first != read)
                return null;

            try
            {
                return await read.ConfigureAwait(false);
            }
#pragma warning restore VSTHRD003
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is OperationCanceledException)
            {
                InternalLogger.Debug("Script host stream read failed: " + ex.Message);
                return string.Empty;
            }
        }

        /// <summary>Answers a call; null means the run was stopped and the exchange with the host must end without writing a reply.</summary>
        private static async Task<ScriptReplyMessage> HandleSafelyAsync(IScriptCallHandler handler, ScriptCallMessage call, CancellationToken stop)
        {
            try
            {
                ScriptReplyMessage reply = await handler.HandleAsync(call, stop).ConfigureAwait(false);
                return reply ?? ScriptReplyMessage.Failure(call.Id, "The host has no answer for '" + call.Call + "'.");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return null;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is InvalidOperationException || ex is NotSupportedException)
            {
                return ScriptReplyMessage.Failure(call.Id, ex.Message);
            }
            catch (OperationCanceledException)
            {
                return ScriptReplyMessage.Failure(call.Id, "The run was stopped.");
            }
        }

        /// <summary>True when the task ends within <paramref name="limit"/>.</summary>
        private static async Task<bool> WaitWithinAsync(Task task, TimeSpan limit)
        {
#pragma warning disable VSTHRD003
            Task first = await Task.WhenAny(task, Task.Delay(limit)).ConfigureAwait(false);
#pragma warning restore VSTHRD003
            return first == task;
        }

        private static void DisposeQuietly(IDisposable disposable)
        {
            if (disposable == null)
                return;

            try
            {
                disposable.Dispose();
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is OperationCanceledException)
            {
                InternalLogger.Debug("A script host stream was already closed: " + ex.Message);
            }
        }

        private static JObject TryParse(string line)
        {
            try
            {
                return JObject.Parse(line);
            }
            catch (JsonException)
            {
                InternalLogger.Debug("Script host wrote a line that is not a protocol message.");
                return null;
            }
        }

        private static async Task<string> ReadBoundedAsync(Stream stream)
        {
            var text = new StringBuilder();
            var buffer = new char[4096];

            try
            {
                using (var reader = new StreamReader(stream, Utf8))
                {
                    int read;
                    while ((read = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
                    {
                        if (text.Length < MaxStandardErrorChars)
                            text.Append(buffer, 0, Math.Min(read, MaxStandardErrorChars - text.Length));
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is OperationCanceledException)
            {
                // The process was killed; what arrived so far is enough.
            }

            return text.ToString();
        }

        private static string Shorten(string text, int max) => text.Length <= max ? text : text.Substring(0, max) + "...";
    }

    /// <summary>
    /// Where the extension keeps <c>LMLocal.ScriptHost.exe</c>: its own <c>ScriptHost</c> folder (the folder the container may read)
    /// or, in a development build, next to the extension assembly.
    /// </summary>
    internal static class ScriptHostLocator
    {
        internal const string FileName = "LMLocal.ScriptHost.exe";
        internal const string FolderName = "ScriptHost";

        internal static string Find()
        {
            string baseDirectory = Path.GetDirectoryName(typeof(ScriptHostLocator).Assembly.Location);
            if (string.IsNullOrEmpty(baseDirectory))
                return null;

            string inFolder = Path.Combine(baseDirectory, FolderName, FileName);
            if (File.Exists(inFolder))
                return inFolder;

            string nextToExtension = Path.Combine(baseDirectory, FileName);
            return File.Exists(nextToExtension) ? nextToExtension : null;
        }
    }
}
