using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.ChatSession;
using LMLocal.Application.ChatSession.Messages;
using LMLocal.Core.Models;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Internal
{
    [TestFixture]
    public class SessionManagerTests
    {
        [Test]
        public async Task TryStartSessionAsync_ConcurrentStart_ReturnsFalseForSecondCaller()
        {
            var orchestratorMock = new Mock<IChatSessionOrchestrator>();
            var resetterMock = new Mock<ISessionResetter>();

            var tcs = new TaskCompletionSource<object>();
            orchestratorMock.Setup(o => o.RunSessionAsync(It.IsAny<GenerateStreamContext>(), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()))
                .Returns(() => tcs.Task);

            var manager = new SessionManager(orchestratorMock.Object, resetterMock.Object, new Mock<IAttentionNotifier>().Object);

            var ctx = new GenerateStreamContext { Prompt = "p", ModelId = "m" };

            // Start first session (do not await)
            var first = manager.TryStartSessionAsync(ctx, async (m) => { await Task.CompletedTask; }, CancellationToken.None);

            // Give a tiny delay to ensure the first has started and acquired lock
            await Task.Delay(10).ConfigureAwait(false);

            // Second attempt should return false immediately
            var secondResult = await manager.TryStartSessionAsync(ctx, async (m) => { await Task.CompletedTask; }, CancellationToken.None).ConfigureAwait(false);

            Assert.That(secondResult, Is.False);

            // Complete the first orchestrator task so that it can finish
            tcs.SetResult(null);
            await first.ConfigureAwait(false);

            // The rejected caller must not reset the state of the session that is running.
            resetterMock.Verify(r => r.ResetForNewSessionAsync(It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public async Task SessionCompleted_RequestsAttentionOnce()
        {
            var orchestrator = new Mock<IChatSessionOrchestrator>();
            orchestrator
                .Setup(o => o.RunSessionAsync(It.IsAny<GenerateStreamContext>(), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            var attention = new Mock<IAttentionNotifier>();
            var manager = CreateManager(orchestrator, attention);

            Assert.That(await manager.TryStartSessionAsync(Context("hi"), _ => Task.CompletedTask, CancellationToken.None).ConfigureAwait(false), Is.True);

            attention.Verify(a => a.RequestAttention(), Times.Once);
        }

        [Test]
        public void SessionFailed_RequestsAttentionOnce()
        {
            var orchestrator = new Mock<IChatSessionOrchestrator>();
            orchestrator
                .Setup(o => o.RunSessionAsync(It.IsAny<GenerateStreamContext>(), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()))
                .Returns<GenerateStreamContext, Func<SessionMessage, Task>, CancellationToken>(
                    (ctx, onMessage, ct) => Task.FromException(new InvalidOperationException("boom")));

            var attention = new Mock<IAttentionNotifier>();
            var manager = CreateManager(orchestrator, attention);

            Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await manager.TryStartSessionAsync(Context("hi"), _ => Task.CompletedTask, CancellationToken.None).ConfigureAwait(false));

            attention.Verify(a => a.RequestAttention(), Times.Once);
        }

        [Test]
        public async Task SessionStoppedByUser_DoesNotRequestAttention()
        {
            var gate = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);

            var orchestrator = new Mock<IChatSessionOrchestrator>();
            orchestrator
                .Setup(o => o.RunSessionAsync(It.IsAny<GenerateStreamContext>(), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()))
                .Returns(() => gate.Task);

            var attention = new Mock<IAttentionNotifier>();
            var manager = CreateManager(orchestrator, attention);

            var session = manager.TryStartSessionAsync(Context("hi"), _ => Task.CompletedTask, CancellationToken.None);
            await Task.Delay(50).ConfigureAwait(false);

            Assert.That(manager.TryStopSession(), Is.True);

            gate.SetResult(null);
            Assert.That(await session.ConfigureAwait(false), Is.True);

            // The user is looking at the window and asked for the stop: nothing to draw attention to.
            attention.Verify(a => a.RequestAttention(), Times.Never);
        }

        [Test]
        public async Task SessionAfterStop_RequestsAttentionAgain()
        {
            var gate = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);

            var orchestrator = new Mock<IChatSessionOrchestrator>();
            orchestrator
                .Setup(o => o.RunSessionAsync(It.IsAny<GenerateStreamContext>(), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()))
                .Returns<GenerateStreamContext, Func<SessionMessage, Task>, CancellationToken>(
                    (ctx, onMessage, ct) => (string)ctx.Prompt == "first" ? gate.Task : Task.CompletedTask);

            var attention = new Mock<IAttentionNotifier>();
            var manager = CreateManager(orchestrator, attention);

            var first = manager.TryStartSessionAsync(Context("first"), _ => Task.CompletedTask, CancellationToken.None);
            await Task.Delay(50).ConfigureAwait(false);
            manager.TryStopSession();

            gate.SetResult(null);
            Assert.That(await first.ConfigureAwait(false), Is.True);

            // The suppression belongs to the stopped session only: the next one notifies as usual.
            Assert.That(
                await manager.TryStartSessionAsync(Context("second"), _ => Task.CompletedTask, CancellationToken.None).ConfigureAwait(false),
                Is.True);

            attention.Verify(a => a.RequestAttention(), Times.Once);
        }

        [Test]
        public async Task SessionResetFailed_SessionIsNotLeftRunning()
        {
            var orchestrator = new Mock<IChatSessionOrchestrator>();
            orchestrator
                .Setup(o => o.RunSessionAsync(It.IsAny<GenerateStreamContext>(), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            var resetter = new Mock<ISessionResetter>();
            resetter.SetupSequence(r => r.ResetForNewSessionAsync(It.IsAny<CancellationToken>()))
                .Returns(Task.FromException(new InvalidOperationException("reset failed")))
                .Returns(Task.CompletedTask);

            var attention = new Mock<IAttentionNotifier>();
            var manager = CreateManager(orchestrator, attention, resetter);

            Assert.ThrowsAsync<InvalidOperationException>(async () =>
                await manager.TryStartSessionAsync(Context("first"), _ => Task.CompletedTask, CancellationToken.None).ConfigureAwait(false));

            Assert.That(manager.IsSessionRunning, Is.False);

            Assert.That(
                await manager.TryStartSessionAsync(Context("second"), _ => Task.CompletedTask, CancellationToken.None).ConfigureAwait(false),
                Is.True);
            orchestrator.Verify(
                o => o.RunSessionAsync(It.IsAny<GenerateStreamContext>(), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Test]
        public async Task SessionStart_ResetsTheSessionState()
        {
            var orchestrator = new Mock<IChatSessionOrchestrator>();
            orchestrator
                .Setup(o => o.RunSessionAsync(It.IsAny<GenerateStreamContext>(), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            var resetter = new Mock<ISessionResetter>();
            var manager = CreateManager(orchestrator, new Mock<IAttentionNotifier>(), resetter);

            Assert.That(await manager.TryStartSessionAsync(Context("hi"), _ => Task.CompletedTask, CancellationToken.None).ConfigureAwait(false), Is.True);

            resetter.Verify(r => r.ResetForNewSessionAsync(It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public async Task SessionStart_ResetsTheStateBeforeTheOrchestratorRuns()
        {
            var calls = new List<string>();

            var orchestrator = new Mock<IChatSessionOrchestrator>();
            orchestrator
                .Setup(o => o.RunSessionAsync(It.IsAny<GenerateStreamContext>(), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()))
                .Callback(() => calls.Add("session"))
                .Returns(Task.CompletedTask);

            var resetter = new Mock<ISessionResetter>();
            resetter.Setup(r => r.ResetForNewSessionAsync(It.IsAny<CancellationToken>()))
                .Callback(() => calls.Add("reset"))
                .Returns(Task.CompletedTask);

            var manager = CreateManager(orchestrator, new Mock<IAttentionNotifier>(), resetter);

            Assert.That(await manager.TryStartSessionAsync(Context("hi"), _ => Task.CompletedTask, CancellationToken.None).ConfigureAwait(false), Is.True);

            Assert.That(calls, Is.EqualTo(new[] { "reset", "session" }));
        }

        private static SessionManager CreateManager(
            Mock<IChatSessionOrchestrator> orchestrator,
            Mock<IAttentionNotifier> attention,
            Mock<ISessionResetter> resetter = null)
        {
            return new SessionManager(orchestrator.Object, (resetter ?? new Mock<ISessionResetter>()).Object, attention.Object);
        }

        private static GenerateStreamContext Context(string prompt) => new GenerateStreamContext { Prompt = prompt, ModelId = "m" };
    }
}
