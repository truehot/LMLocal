using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>Tests of <see cref="ScriptSandbox"/> with a fake host and process: slots, timeouts, cancellation, the exchange and the cleanup.</summary>
    [TestFixture]
    public class ScriptSandboxTests
    {
        private const int LimitMs = 4000;

        private string _root;
        private string _chatFolder;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "lmlocal-sandbox-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            _chatFolder = Path.Combine(_root, "chat");
            Directory.CreateDirectory(_chatFolder);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, true);
        }

        private async Task<(ScriptSandbox Sandbox, FakeSandboxHost Host)> CreateReadyAsync()
        {
            var host = new FakeSandboxHost(Path.Combine(_root, "container"));
            var sandbox = new ScriptSandbox(host, () => _chatFolder, () => "LMLocal.ScriptHost.exe", ScriptSandbox.ProfileName);
            ScriptSandboxStatus status = await sandbox.CheckAsync(true, CancellationToken.None);
            Assert.That(status.State, Is.EqualTo(ScriptSandboxState.Ready), status.Describe());
            return (sandbox, host);
        }

        [Test]
        public async Task Run_TokenCancelledBeforeStart_ThrowsWithTheTokenAndStartsNoProcess()
        {
            var (sandbox, host) = await CreateReadyAsync();
            host.OnStart = (arguments, memory, token) => CreateCompletingProcess("unused");

            using (var source = new CancellationTokenSource())
            {
                source.Cancel();

                Task<ScriptHostRunResult> run = sandbox.RunAsync(new byte[1], null, null, 0, new EchoHandler(), TimeSpan.FromSeconds(15), source.Token);
                OperationCanceledException error = await CancelledWithinAsync(run, LimitMs);

                Assert.That(error.CancellationToken, Is.EqualTo(source.Token));
                Assert.That(host.RunStarts, Is.EqualTo(0), "no process started for an already cancelled token");
                Assert.That(sandbox.IsRunning, Is.False);
            }
        }

        [Test]
        public async Task Run_WaitingForASlot_TimesOutWithoutStartingAProcess()
        {
            var (sandbox, host) = await CreateReadyAsync();
            host.OnStart = (arguments, memory, token) =>
            {
                var process = new FakeSandboxProcess();
                return process;
            };

            using (var first = new CancellationTokenSource())
            using (var second = new CancellationTokenSource())
            {
                Task<ScriptHostRunResult> run1 = sandbox.RunAsync(new byte[1], null, null, 0, new EchoHandler(), TimeSpan.FromSeconds(15), first.Token);
                Task<ScriptHostRunResult> run2 = sandbox.RunAsync(new byte[1], null, null, 0, new EchoHandler(), TimeSpan.FromSeconds(15), second.Token);

                Assert.That(WaitUntil(() => host.RunStarts == 2, LimitMs), Is.True, "both slots were taken");

                ScriptHostRunResult third = await Within(sandbox.RunAsync(new byte[1], null, null, 0, new EchoHandler(), TimeSpan.FromMilliseconds(250), CancellationToken.None), LimitMs, "the third run");

                Assert.That(third.TimedOut, Is.True, "the time limit while waiting for a slot is a timeout");
                Assert.That(third.ProcessStarted, Is.False);
                Assert.That(third.HostError, Does.Contain("did not start"));
                Assert.That(host.RunStarts, Is.EqualTo(2), "the third run started no process");
                Assert.That(run1.IsCompleted, Is.False, "the active runs keep working");
                Assert.That(run2.IsCompleted, Is.False);

                first.Cancel();
                second.Cancel();
                await CancelledWithinAsync(run1, LimitMs);
                await CancelledWithinAsync(run2, LimitMs);
            }

            Assert.That(sandbox.IsRunning, Is.False);
        }

        [Test]
        public async Task Run_CancelledWhileRunning_ThrowsWithTheIncomingTokenAndFreesTheSlot()
        {
            var (sandbox, host) = await CreateReadyAsync();
            FakeSandboxProcess process = null;
            host.OnStart = (arguments, memory, token) =>
            {
                process = new FakeSandboxProcess();
                return process;
            };

            using (var source = new CancellationTokenSource())
            {
                Task<ScriptHostRunResult> run = sandbox.RunAsync(new byte[1], null, null, 0, new EchoHandler(), TimeSpan.FromSeconds(15), source.Token);

                Assert.That(WaitUntil(() => process != null && process.Output.ReadPending.IsSet, LimitMs), Is.True, "the script exchange is waiting for output");
                Assert.That(sandbox.IsRunning, Is.True);

                source.Cancel();

                OperationCanceledException error = await CancelledWithinAsync(run, LimitMs);
                Assert.That(error.CancellationToken, Is.EqualTo(source.Token));
                Assert.That(process.Killed, Is.True);
                Assert.That(process.StopCalls, Is.GreaterThan(0), "the pipes are stopped on cancellation");
                Assert.That(process.Disposed, Is.True);
                Assert.That(sandbox.IsRunning, Is.False, "the slot is released");
            }

            host.OnStart = (arguments, memory, token) => CreateCompletingProcess("123");
            ScriptHostRunResult next = await Within(sandbox.RunAsync(new byte[1], null, null, 0, new EchoHandler(), TimeSpan.FromSeconds(15), CancellationToken.None), LimitMs, "the next run");
            Assert.That(next.Completion, Is.Not.Null);
            Assert.That(next.Completion.Output, Is.EqualTo("123"));
        }

        [Test]
        public async Task Run_Timeout_ReturnsTimedOutAndKillsTheProcess()
        {
            var (sandbox, host) = await CreateReadyAsync();
            FakeSandboxProcess process = null;
            host.OnStart = (arguments, memory, token) =>
            {
                process = new FakeSandboxProcess();
                return process;
            };

            ScriptHostRunResult result = await Within(sandbox.RunAsync(new byte[1], null, null, 0, new EchoHandler(), TimeSpan.FromMilliseconds(150), CancellationToken.None), LimitMs, "the timed out run");

            Assert.That(result.TimedOut, Is.True);
            Assert.That(result.ProcessStarted, Is.True);
            Assert.That(result.Completion, Is.Null);
            Assert.That(result.CleanupError, Is.Null);
            Assert.That(process.Killed, Is.True);
            Assert.That(process.Disposed, Is.True);
            Assert.That(sandbox.IsRunning, Is.False);
        }

        [Test]
        public async Task Run_StopWhileHandlerRuns_DoesNotWriteAReplyAndKeepsTheFileFree()
        {
            var (sandbox, host) = await CreateReadyAsync();
            string solution = Path.Combine(_root, "solution");
            Directory.CreateDirectory(solution);
            string file = Path.Combine(solution, "data.txt");
            File.WriteAllText(file, string.Join("\n", Enumerable.Range(1, 10).Select(i => "line " + i)));

            FakeSandboxProcess process = null;
            host.OnStart = (arguments, memory, token) =>
            {
                process = new FakeSandboxProcess();
                process.Output.Send("{\"call\":\"solution.read_lines\",\"id\":1,\"args\":[\"data.txt\",\"0\",\"10\"]}\n");
                return process;
            };

            var broker = new ScriptBroker(new ScriptBrokerOptions { SolutionDirectory = solution });
            var handler = new BlockingBrokerHandler(broker);
            try
            {
                using (var source = new CancellationTokenSource())
                {
                    Task<ScriptHostRunResult> run = Task.Run(() => sandbox.RunAsync(new byte[1], null, null, 0, handler, TimeSpan.FromSeconds(15), source.Token));

                    Assert.That(handler.Entered.Wait(LimitMs), Is.True, "the handler is running");
                    AssertFileFree(file);

                    source.Cancel();
                    Assert.That(WaitUntil(() => process.Killed, LimitMs), Is.True, "the process is stopped while the handler is still running");
                    Assert.That(run.IsCompleted, Is.False);

                    handler.Release.Set();
                    OperationCanceledException error = await CancelledWithinAsync(run, LimitMs);

                    Assert.That(error.CancellationToken, Is.EqualTo(source.Token));
                    Assert.That(handler.Calls, Is.EqualTo(1));
                    Assert.That(process.Input.Written, Does.Not.Contain("\"ok\":true"), "no reply is written to the stopped host");
                    Assert.That(sandbox.IsRunning, Is.False);
                    AssertFileFree(file);
                }
            }
            finally
            {
                broker.Dispose();
            }
        }

        [Test]
        public async Task Run_HostExitedWithAWriterLeftOpen_EndsWithinTheGraceWindow()
        {
            var (sandbox, host) = await CreateReadyAsync();
            FakeSandboxProcess process = null;
            host.OnStart = (arguments, memory, token) =>
            {
                process = new FakeSandboxProcess
                {
                    KeepOutputOpenOnExit = true,
                    ExitCodeValue = 1,
                    Exited = true
                };
                return process;
            };

            var watch = Stopwatch.StartNew();
            ScriptHostRunResult result = await Within(sandbox.RunAsync(new byte[1], null, null, 0, new EchoHandler(), TimeSpan.FromSeconds(15), CancellationToken.None), LimitMs, "the run with an open writer");
            watch.Stop();

            Assert.That(result.Completion, Is.Null);
            Assert.That(result.ExitCode, Is.EqualTo(1u));
            Assert.That(result.TimedOut, Is.False);
            Assert.That(result.HostError, Is.Null);
            Assert.That(result.CleanupError, Is.Null);
            Assert.That(process.Output.IsStopped, Is.True, "the watcher stopped stdout after the grace window");
            Assert.That(process.Input.IsStopped, Is.True, "a write to the exited host cannot start either");
            Assert.That(process.Disposed, Is.True);
            Assert.That(sandbox.IsRunning, Is.False);
        }

        [Test]
        public async Task Run_NormalExit_KeepsTheLastCompletionMessage()
        {
            var (sandbox, host) = await CreateReadyAsync();
            FakeSandboxProcess process = null;
            host.OnStart = (arguments, memory, token) =>
            {
                process = new FakeSandboxProcess { KeepOutputOpenOnExit = true, ExitCodeValue = 0 };
                process.Output.BeforeFirstRead = () =>
                {
                    Thread.Sleep(150);
                    process.Output.Send("{\"done\":true,\"output\":\"123\"}\n");
                    process.Output.EndData();
                };
                process.Exited = true;
                return process;
            };

            ScriptHostRunResult result = await Within(sandbox.RunAsync(new byte[1], null, null, 0, new EchoHandler(), TimeSpan.FromSeconds(15), CancellationToken.None), LimitMs, "the run that exits before the message arrives");

            Assert.That(result.Completion, Is.Not.Null, "the completion message written within the grace window is read");
            Assert.That(result.Completion.Output, Is.EqualTo("123"));
            Assert.That(result.ExitCode, Is.EqualTo(0u));
            Assert.That(result.TimedOut, Is.False);
            Assert.That(process.Disposed, Is.True);
        }

        [Test]
        public async Task Run_ProcessThatDoesNotConfirmExit_ReportsCleanupError()
        {
            var (sandbox, host) = await CreateReadyAsync();
            FakeSandboxProcess process = null;
            host.OnStart = (arguments, memory, token) =>
            {
                process = new FakeSandboxProcess { KillSetsExited = false, WaitResultWhenRunning = SandboxWaitResult.TimedOut };
                return process;
            };

            ScriptHostRunResult result = await Within(sandbox.RunAsync(new byte[1], null, null, 0, new EchoHandler(), TimeSpan.FromMilliseconds(100), CancellationToken.None), LimitMs, "the run whose process does not exit");

            Assert.That(result.TimedOut, Is.True);
            Assert.That(result.CleanupError, Does.Contain("did not confirm its exit"));
            Assert.That(process.Killed, Is.True);
            Assert.That(process.Disposed, Is.True);
            Assert.That(sandbox.IsRunning, Is.False, "the slot is released even when the cleanup reports a problem");
        }

        [Test]
        public async Task Run_TimeoutWhileTheProcessStarts_ReturnsTimedOutWithoutAProcess()
        {
            var (sandbox, host) = await CreateReadyAsync();
            var entered = new ManualResetEventSlim(false);
            host.OnStart = (arguments, memory, token) =>
            {
                entered.Set();
                token.WaitHandle.WaitOne(LimitMs);
                throw new OperationCanceledException(token);
            };

            Task<ScriptHostRunResult> start = Task.Run(() => sandbox.RunAsync(new byte[1], null, null, 0, new EchoHandler(), TimeSpan.FromMilliseconds(150), CancellationToken.None));
            ScriptHostRunResult result = await Within(start, LimitMs, "the run whose start times out");

            Assert.That(entered.IsSet, Is.True);
            Assert.That(result.TimedOut, Is.True);
            Assert.That(result.ProcessStarted, Is.False);
            Assert.That(result.HostError, Does.Contain("did not start within the time limit"));
            Assert.That(sandbox.IsRunning, Is.False);
        }

        [Test]
        public async Task Run_CancelledWhileTheProcessStarts_ThrowsWithTheIncomingToken()
        {
            var (sandbox, host) = await CreateReadyAsync();
            var entered = new ManualResetEventSlim(false);
            host.OnStart = (arguments, memory, token) =>
            {
                entered.Set();
                token.WaitHandle.WaitOne(LimitMs * 2);
                throw new OperationCanceledException(token);
            };

            using (var source = new CancellationTokenSource())
            {
                Task<ScriptHostRunResult> run = Task.Run(() => sandbox.RunAsync(new byte[1], null, null, 0, new EchoHandler(), TimeSpan.FromSeconds(15), source.Token));
                Assert.That(entered.Wait(LimitMs), Is.True);

                source.Cancel();

                OperationCanceledException error = await CancelledWithinAsync(run, LimitMs);
                Assert.That(error.CancellationToken, Is.EqualTo(source.Token), "the cancellation carries the incoming token, not the linked one");
                Assert.That(sandbox.IsRunning, Is.False);
            }
        }

        [Test]
        public async Task Run_CancelledWhileTheWatcherWaits_DisposesOnlyAfterTheWaitEnds()
        {
            var (sandbox, host) = await CreateReadyAsync();
            FakeSandboxProcess process = null;
            host.OnStart = (arguments, memory, token) =>
            {
                process = new FakeSandboxProcess { WaitGate = new ManualResetEventSlim(false) };
                return process;
            };

            using (var source = new CancellationTokenSource())
            {
                Task<ScriptHostRunResult> run = sandbox.RunAsync(new byte[1], null, null, 0, new EchoHandler(), TimeSpan.FromSeconds(15), source.Token);

                try
                {
                    Assert.That(process.WaitStarted.Wait(LimitMs), Is.True, "the watcher is waiting for the process");
                    Assert.That(WaitUntil(() => process.Output.ReadPending.IsSet, LimitMs), Is.True);

                    source.Cancel();
                    Assert.That(WaitUntil(() => process.Killed, LimitMs), Is.True);
                    Thread.Sleep(200);

                    Assert.That(process.Disposed, Is.False, "the process is not disposed while WaitForExit is still running");

                    process.WaitGate.Set();
                    OperationCanceledException error = await CancelledWithinAsync(run, LimitMs);
                    Assert.That(error.CancellationToken, Is.EqualTo(source.Token));
                    Assert.That(process.Disposed, Is.True);
                    Assert.That(process.DisposeDuringWait, Is.False, "dispose never starts while a wait is in flight");
                }
                finally
                {
                    if (process != null && process.WaitGate != null)
                        process.WaitGate.Set();
                }
            }

            Assert.That(sandbox.IsRunning, Is.False);
        }

        [Test]
        public async Task Run_CancelledRightBeforeAWriteToStdin_RefusesTheWriteAndFreesTheSlot()
        {
            var (sandbox, host) = await CreateReadyAsync();
            FakeSandboxProcess process = null;

            using (var source = new CancellationTokenSource())
            {
                host.OnStart = (arguments, memory, token) =>
                {
                    process = new FakeSandboxProcess();
                    process.Input.BlockWrites = true;
                    process.Input.BeforeWrite = () => source.Cancel();
                    return process;
                };

                Task<ScriptHostRunResult> run = sandbox.RunAsync(new byte[1], null, null, 0, new EchoHandler(), TimeSpan.FromSeconds(15), source.Token);
                OperationCanceledException error = await CancelledWithinAsync(run, LimitMs);

                Assert.That(error.CancellationToken, Is.EqualTo(source.Token));
                Assert.That(process.Input.WritePending.IsSet, Is.False, "the write that began after the stop was refused instead of waiting on a reader that never reads");
                Assert.That(process.Disposed, Is.True);
                Assert.That(sandbox.IsRunning, Is.False, "the slot is released");
            }
        }

        [Test]
        public async Task Run_WatcherThatOutlivesTheCleanup_ReleasesItsSignalWhenItEnds()
        {
            var (sandbox, host) = await CreateReadyAsync();
            FakeSandboxProcess process = null;
            host.OnStart = (arguments, memory, token) =>
            {
                process = new FakeSandboxProcess { WaitGate = new ManualResetEventSlim(false), ExitCodeValue = 0 };
                process.Output.Send("{\"done\":true,\"output\":\"1\"}\n");
                process.Exited = true;
                return process;
            };

            try
            {
                ScriptHostRunResult result = await Within(sandbox.RunAsync(new byte[1], null, null, 0, new EchoHandler(), TimeSpan.FromSeconds(15), CancellationToken.None), LimitMs * 3, "the run whose watcher is held");

                Assert.That(result.CleanupError, Does.Contain("watcher did not stop"));
                Assert.That(sandbox.IsRunning, Is.False);
                Assert.That(process.LastInterrupt, Is.Not.Null);
                Assert.That(process.LastInterrupt.SafeWaitHandle.IsClosed, Is.False, "the watcher still waits on the signal");

                process.WaitGate.Set();

                Assert.That(WaitUntil(() => process.LastInterrupt.SafeWaitHandle.IsClosed, LimitMs), Is.True, "the signal is released once the late watcher ends");
            }
            finally
            {
                process?.WaitGate.Set();
            }
        }

        [Test]
        public async Task Run_CompletionWithCaughtOutOfMemory_IsNotATimeout()
        {
            var (sandbox, host) = await CreateReadyAsync();
            host.OnStart = (arguments, memory, token) =>
            {
                var process = new FakeSandboxProcess { ExitCodeValue = 0 };
                process.Output.Send("{\"done\":true,\"output\":\"recovered\",\"error\":{\"type\":\"System.OutOfMemoryException\",\"message\":\"Insufficient memory\"}}\n");
                process.Exited = true;
                return process;
            };

            ScriptHostRunResult result = await Within(sandbox.RunAsync(new byte[1], null, null, 0, new EchoHandler(), TimeSpan.FromSeconds(15), CancellationToken.None), LimitMs, "the run that caught OutOfMemoryException");

            Assert.That(result.TimedOut, Is.False);
            Assert.That(result.HostError, Is.Null);
            Assert.That(result.Completion, Is.Not.Null);
            Assert.That(result.Completion.Error, Is.Not.Null);
            Assert.That(result.Completion.Error.Type, Is.EqualTo("System.OutOfMemoryException"));
            Assert.That(sandbox.IsRunning, Is.False);
        }

        [Test]
        public async Task Run_StopWhileTheModelAnswers_EndsTheRunWithoutAReply()
        {
            var (sandbox, host) = await CreateReadyAsync();
            FakeSandboxProcess process = null;
            host.OnStart = (arguments, memory, token) =>
            {
                process = new FakeSandboxProcess();
                process.Output.Send("{\"call\":\"llm.ask\",\"id\":1,\"args\":[\"sys\",\"text\",\"{}\"]}\n");
                return process;
            };

            var handler = new WaitingLlmHandler();
            using (var source = new CancellationTokenSource())
            {
                Task<ScriptHostRunResult> run = Task.Run(() => sandbox.RunAsync(new byte[1], null, null, 0, handler, TimeSpan.FromSeconds(15), source.Token));

                Assert.That(handler.Entered.Wait(LimitMs), Is.True, "the model call is running");

                source.Cancel();

                OperationCanceledException error = await CancelledWithinAsync(run, LimitMs);

                Assert.That(error.CancellationToken, Is.EqualTo(source.Token));
                Assert.That(process.Input.Written, Does.Not.Contain("\"ok\":true"), "no reply is written to the stopped host");
                Assert.That(sandbox.IsRunning, Is.False);
            }
        }

        private static async Task<T> Within<T>(Task<T> task, int milliseconds, string what)
        {
            Task first = await Task.WhenAny(task, Task.Delay(milliseconds)).ConfigureAwait(false);
            Assert.That(first, Is.SameAs(task), what + " did not finish within " + milliseconds + " ms");
            return await task;
        }

        private static async Task<OperationCanceledException> CancelledWithinAsync(Task task, int milliseconds)
        {
            Task first = await Task.WhenAny(task, Task.Delay(milliseconds)).ConfigureAwait(false);
            Assert.That(first, Is.SameAs(task), "the cancelled run did not finish within " + milliseconds + " ms");

            try
            {
                await task;
            }
            catch (OperationCanceledException ex)
            {
                return ex;
            }

            Assert.Fail("The run was not cancelled.");
            return null;
        }

        private static bool WaitUntil(Func<bool> condition, int milliseconds)
        {
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < milliseconds)
            {
                if (condition())
                    return true;
                Thread.Sleep(10);
            }

            return condition();
        }

        private static void AssertFileFree(string path)
        {
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
            }
        }

        private static FakeSandboxProcess CreateProbeProcess()
        {
            var process = new FakeSandboxProcess { ExitCodeValue = 0 };
            process.Output.Send("{\"done\":true,\"output\":\"probe\"}\n");
            process.Exited = true;
            return process;
        }

        private static FakeSandboxProcess CreateCompletingProcess(string output)
        {
            var process = new FakeSandboxProcess { ExitCodeValue = 0 };
            process.Output.Send("{\"done\":true,\"output\":\"" + output + "\"}\n");
            process.Exited = true;
            return process;
        }

        private sealed class EchoHandler : IScriptCallHandler
        {
            public Task<ScriptReplyMessage> HandleAsync(ScriptCallMessage call, CancellationToken stop)
            {
                return Task.FromResult(new ScriptReplyMessage { Id = call.Id, Ok = true, Value = "ok" });
            }
        }

        /// <summary>Waits for the stop, like a model request that is still streaming when the run is stopped.</summary>
        private sealed class WaitingLlmHandler : IScriptCallHandler
        {
            public ManualResetEventSlim Entered { get; } = new ManualResetEventSlim(false);

            public async Task<ScriptReplyMessage> HandleAsync(ScriptCallMessage call, CancellationToken stop)
            {
                Entered.Set();
                await Task.Delay(Timeout.Infinite, stop).ConfigureAwait(false);
                return new ScriptReplyMessage { Id = call.Id, Ok = true, Value = "late" };
            }
        }

        /// <summary>Waits before passing the call to the real broker, so a test can cancel the run in the middle of a call.</summary>
        private sealed class BlockingBrokerHandler : IScriptCallHandler
        {
            private readonly ScriptBroker _broker;
            private int _calls;

            public BlockingBrokerHandler(ScriptBroker broker)
            {
                _broker = broker;
            }

            public ManualResetEventSlim Entered { get; } = new ManualResetEventSlim(false);

            public ManualResetEventSlim Release { get; } = new ManualResetEventSlim(false);

            public int Calls => Volatile.Read(ref _calls);

            public async Task<ScriptReplyMessage> HandleAsync(ScriptCallMessage call, CancellationToken stop)
            {
                Interlocked.Increment(ref _calls);
                Entered.Set();
                await Task.Run(() => Release.Wait(LimitMs)).ConfigureAwait(false);
                return _broker.Handle(call, stop);
            }
        }

        private sealed class FakeSandboxHost : ISandboxHost
        {
            private readonly string _containerFolder;
            private int _probeStarts;
            private int _runStarts;

            public FakeSandboxHost(string containerFolder)
            {
                _containerFolder = containerFolder;
            }

            public Func<string, long, CancellationToken, ISandboxProcess> OnStart { get; set; }

            public int ProbeStarts => Volatile.Read(ref _probeStarts);

            public int RunStarts => Volatile.Read(ref _runStarts);

            public string EnsureProfile(string profileName) => "S-1-15-2-1";

            public void DeleteProfile(string profileName)
            {
            }

            public string GetContainerFolder(string sid) => _containerFolder;

            public void EnsureReadAndExecute(string folder, string sid)
            {
            }

            public ISandboxProcess Start(string executablePath, string arguments, string sid, long memoryLimitBytes, CancellationToken cancellationToken)
            {
                if (arguments == "--probe")
                {
                    Interlocked.Increment(ref _probeStarts);
                    return CreateProbeProcess();
                }

                Interlocked.Increment(ref _runStarts);
                return OnStart(arguments, memoryLimitBytes, cancellationToken);
            }
        }

        private sealed class FakeSandboxProcess : ISandboxProcess
        {
            private readonly object _sync = new object();
            private readonly ManualResetEvent _exitedSignal = new ManualResetEvent(false);
            private bool _exited;
            private int _killed;
            private int _disposed;
            private int _waiting;
            private int _stopCalls;

            public FakeStream Input { get; } = new FakeStream();

            public FakeStream Output { get; } = new FakeStream();

            public FakeStream Error { get; } = new FakeStream();

            public ManualResetEventSlim WaitStarted { get; } = new ManualResetEventSlim(false);

            public ManualResetEventSlim WaitGate { get; set; }

            public ManualResetEventSlim KilledEvent { get; } = new ManualResetEventSlim(false);

            public bool KeepOutputOpenOnExit { get; set; }

            public bool KillSetsExited { get; set; } = true;

            public uint? ExitCodeValue { get; set; }

            public SandboxWaitResult WaitResultWhenRunning { get; set; } = SandboxWaitResult.TimedOut;

            public bool Killed => Volatile.Read(ref _killed) > 0;

            public bool Disposed => Volatile.Read(ref _disposed) > 0;

            public bool DisposeDuringWait { get; private set; }

            public int StopCalls => Volatile.Read(ref _stopCalls);

            /// <summary>The last interrupt handle the sandbox passed to <see cref="WaitForExit"/>, so a test can see when it is released.</summary>
            public WaitHandle LastInterrupt { get; private set; }

            public bool Exited
            {
                get
                {
                    lock (_sync)
                        return _exited;
                }
                set
                {
                    SetExited(value);
                }
            }

            public Stream StandardInput => Input;

            public Stream StandardOutput => Output;

            public Stream StandardError => Error;

            public uint? ExitCode
            {
                get
                {
                    lock (_sync)
                        return _exited || _killed > 0 ? ExitCodeValue : null;
                }
            }

            public void Kill()
            {
                if (Interlocked.Increment(ref _killed) > 1)
                    return;

                KilledEvent.Set();
                if (KillSetsExited)
                    SetExited(true);
            }

            public void StopIo()
            {
                Interlocked.Increment(ref _stopCalls);
                Input.Stop();
                Output.Stop();
                Error.CancelPending();
            }

            public SandboxWaitResult WaitForExit(int milliseconds, WaitHandle interrupt = null)
            {
                Interlocked.Increment(ref _waiting);
                WaitStarted.Set();
                if (interrupt != null)
                    LastInterrupt = interrupt;
                try
                {
                    WaitGate?.Wait(LimitMs * 2);

                    if (interrupt != null)
                    {
                        int limit = milliseconds < 0 ? LimitMs * 2 : milliseconds;
                        if (WaitHandle.WaitAny(new[] { _exitedSignal, interrupt }, limit) == 1 && !Exited)
                            return SandboxWaitResult.Interrupted;
                    }

                    lock (_sync)
                        return _exited ? SandboxWaitResult.Exited : WaitResultWhenRunning;
                }
                finally
                {
                    Interlocked.Decrement(ref _waiting);
                }
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                    return;

                if (Volatile.Read(ref _waiting) > 0)
                    DisposeDuringWait = true;

                Input.EndData();
                Output.EndData();
                Error.EndData();
            }

            private void SetExited(bool exited)
            {
                bool first;
                lock (_sync)
                {
                    first = _exited != exited;
                    _exited = exited;
                }

                if (exited && first)
                {
                    if (!KeepOutputOpenOnExit)
                        Output.EndData();
                    Error.EndData();
                    _exitedSignal.Set();
                }
            }
        }

        /// <summary>In-memory stand-in for a pipe end: lines sent by a test arrive as read data and writes are captured.</summary>
        private sealed class FakeStream : Stream
        {
            private readonly object _sync = new object();
            private readonly Queue<byte[]> _chunks = new Queue<byte[]>();
            private readonly StringBuilder _written = new StringBuilder();
            private int _chunkOffset;
            private TaskCompletionSource<bool> _readWaiter;
            private TaskCompletionSource<bool> _writeWaiter;
            private bool _closed;
            private bool _stopped;
            private bool _beforeReadDone;
            private int _disposed;

            public Action BeforeFirstRead { get; set; }

            /// <summary>Runs at the start of every write, before the stream checks whether it was stopped.</summary>
            public Action BeforeWrite { get; set; }

            public bool IsStopped
            {
                get
                {
                    lock (_sync)
                        return _stopped;
                }
            }

            public bool BlockWrites { get; set; }

            public ManualResetEventSlim ReadPending { get; } = new ManualResetEventSlim(false);

            public ManualResetEventSlim WritePending { get; } = new ManualResetEventSlim(false);

            public bool IsDisposed => Volatile.Read(ref _disposed) > 0;

            public string Written
            {
                get
                {
                    lock (_sync)
                        return _written.ToString();
                }
            }

            public override bool CanRead => true;

            public override bool CanWrite => true;

            public override bool CanSeek => false;

            public override long Length => throw new NotSupportedException();

            public override long Position
            {
                get => throw new NotSupportedException();
                set => throw new NotSupportedException();
            }

            public void Send(string text)
            {
                lock (_sync)
                {
                    if (!string.IsNullOrEmpty(text))
                        _chunks.Enqueue(Encoding.UTF8.GetBytes(text));
                    SignalRead();
                }
            }

            /// <summary>Ends the data like a closed writer: pending and later reads return 0 and writes fail.</summary>
            public void EndData()
            {
                lock (_sync)
                {
                    _closed = true;
                    SignalRead();
                }
            }

            /// <summary>Like <see cref="OverlappedPipeStream.Stop"/>: later reads and writes are refused and pending ones are cancelled.</summary>
            public void Stop()
            {
                lock (_sync)
                    _stopped = true;

                CancelPending();
            }

            public void CancelPending()
            {
                TaskCompletionSource<bool> read;
                TaskCompletionSource<bool> write;
                lock (_sync)
                {
                    read = _readWaiter;
                    _readWaiter = null;
                    write = _writeWaiter;
                    _writeWaiter = null;
                }

                read?.TrySetCanceled();
                write?.TrySetCanceled();
            }

            public override void Flush()
            {
            }

            public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

            public override void SetLength(long value) => throw new NotSupportedException();

            public override int Read(byte[] buffer, int offset, int count)
            {
                return ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
            }

            public override void Write(byte[] buffer, int offset, int count)
            {
                WriteAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
            }

            public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                Action beforeRead = null;
                lock (_sync)
                {
                    if (!_beforeReadDone)
                    {
                        _beforeReadDone = true;
                        beforeRead = BeforeFirstRead;
                    }
                }

                beforeRead?.Invoke();

                while (true)
                {
                    Task wait;
                    lock (_sync)
                    {
                        if (_stopped)
                            throw new OperationCanceledException("The fake pipe was stopped.");

                        if (_chunks.Count > 0)
                        {
                            byte[] chunk = _chunks.Peek();
                            int take = Math.Min(chunk.Length - _chunkOffset, count);
                            Buffer.BlockCopy(chunk, _chunkOffset, buffer, offset, take);
                            _chunkOffset += take;
                            if (_chunkOffset >= chunk.Length)
                            {
                                _chunks.Dequeue();
                                _chunkOffset = 0;
                            }

                            return take;
                        }

                        if (_closed)
                            return 0;

                        if (_readWaiter == null)
                            _readWaiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        wait = _readWaiter.Task;
                    }

                    ReadPending.Set();
                    await wait.ConfigureAwait(false);
                }
            }

            public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                BeforeWrite?.Invoke();

                if (BlockWrites)
                {
                    Task wait;
                    lock (_sync)
                    {
                        if (_stopped)
                            throw new OperationCanceledException("The fake pipe was stopped.");
                        if (_closed)
                            throw new IOException("The pipe is closed.");
                        if (_writeWaiter == null)
                            _writeWaiter = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        wait = _writeWaiter.Task;
                    }

                    WritePending.Set();
                    await wait.ConfigureAwait(false);
                }

                lock (_sync)
                {
                    if (_stopped)
                        throw new OperationCanceledException("The fake pipe was stopped.");
                    if (_closed)
                        throw new IOException("The pipe is closed.");
                    _written.Append(Encoding.UTF8.GetString(buffer, offset, count));
                }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && Interlocked.Exchange(ref _disposed, 1) == 0)
                {
                    CancelPending();
                    EndData();
                }

                base.Dispose(disposing);
            }

            private void SignalRead()
            {
                TaskCompletionSource<bool> waiter = _readWaiter;
                _readWaiter = null;
                waiter?.TrySetResult(true);
            }
        }
    }
}
