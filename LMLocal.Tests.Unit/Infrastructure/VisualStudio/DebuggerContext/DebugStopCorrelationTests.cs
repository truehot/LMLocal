using LMLocal.Core.Models;
using LMLocal.Infrastructure.VisualStudio.DebuggerContext;
using NUnit.Framework;

namespace LMLocal.Tests.Unit
{
    [TestFixture]
    public class DebugStopCorrelationTests
    {
        private static DebugExceptionEventSnapshot Event(string name, int threadId = 0, uint? code = null)
        {
            return new DebugExceptionEventSnapshot { Name = name, ThreadId = threadId, Code = code };
        }

        // ────────────────────────────── events after the break ──────────────────────────────

        [Test]
        public void ExceptionAfterBreak_IsAttachedToTheSameStop()
        {
            var correlation = new DebugStopCorrelation();
            long generation = correlation.BeginStop(DebugStopReason.ExceptionThrown, 0);

            correlation.OnExceptionEvent(Event("std::runtime_error", code: 0xE06D7363));

            Assert.That(correlation.GetSnapshot(generation).Name, Is.EqualTo("std::runtime_error"));
            Assert.That(correlation.GetSnapshot(generation).Code, Is.EqualTo(0xE06D7363));
        }

        [Test]
        public void SecondEventDuringTheStop_DoesNotReplaceTheFirstOne()
        {
            var correlation = new DebugStopCorrelation();
            long generation = correlation.BeginStop(DebugStopReason.ExceptionThrown, 0);

            correlation.OnExceptionEvent(Event("First"));
            correlation.OnExceptionEvent(Event("Second"));

            Assert.That(correlation.GetSnapshot(generation).Name, Is.EqualTo("First"));
        }

        [Test]
        public void ExceptionOfAnotherThread_IsNotAttached()
        {
            var correlation = new DebugStopCorrelation();
            long generation = correlation.BeginStop(DebugStopReason.ExceptionThrown, 9);

            correlation.OnExceptionEvent(Event("InvalidOperationException", threadId: 7));

            Assert.That(correlation.GetSnapshot(generation), Is.Null);
        }

        [Test]
        public void EventOfAnotherThread_DoesNotBlockTheEventOfTheStoppedThread()
        {
            var correlation = new DebugStopCorrelation();
            long generation = correlation.BeginStop(DebugStopReason.ExceptionThrown, 9);

            correlation.OnExceptionEvent(Event("OtherThread", threadId: 7));
            correlation.OnExceptionEvent(Event("Real", threadId: 9));

            Assert.That(correlation.GetSnapshot(generation).Name, Is.EqualTo("Real"));
        }

        [Test]
        public void UnknownThreadId_DoesNotBlockTheMatch()
        {
            var correlation = new DebugStopCorrelation();
            long generation = correlation.BeginStop(DebugStopReason.ExceptionThrown, 9);

            correlation.OnExceptionEvent(Event("InvalidOperationException"));

            Assert.That(correlation.GetSnapshot(generation), Is.Not.Null);
        }

        [Test]
        public void EventDuringABreakpointStop_IsNotAttached()
        {
            var correlation = new DebugStopCorrelation();
            long generation = correlation.BeginStop(DebugStopReason.Breakpoint, 0);

            correlation.OnExceptionEvent(Event("E"));

            Assert.That(correlation.GetSnapshot(generation), Is.Null);
        }

        // ────────────────────────────── events before the break ──────────────────────────────

        [Test]
        public void ExceptionBeforeBreak_IsNotUsedEvenWhenRecent()
        {
            long now = 0;
            var correlation = new DebugStopCorrelation(() => now);
            correlation.OnExceptionEvent(Event("MaybeCaughtWithoutStop"));

            now = 1;
            long generation = correlation.BeginStop(DebugStopReason.ExceptionThrown, 0);

            Assert.That(correlation.GetSnapshot(generation), Is.Null,
                "an event before the break cannot be told apart from a caught exception that did not stop");
        }

        [Test]
        public void ExceptionWithoutStop_IsNotCarriedToABreakpoint()
        {
            var correlation = new DebugStopCorrelation();
            correlation.OnExceptionEvent(Event("InvalidOperationException"));

            long generation = correlation.BeginStop(DebugStopReason.Breakpoint, 0);

            Assert.That(correlation.GetSnapshot(generation), Is.Null);
        }

        [Test]
        public void ExceptionWithoutStop_DoesNotBlockTheEventAfterTheBreak()
        {
            var correlation = new DebugStopCorrelation();
            correlation.OnExceptionEvent(Event("CaughtFirstChance"));

            long generation = correlation.BeginStop(DebugStopReason.ExceptionThrown, 0);
            correlation.OnExceptionEvent(Event("Real"));

            Assert.That(correlation.GetSnapshot(generation).Name, Is.EqualTo("Real"));
        }

        // ────────────────────────────── stop lifecycle ──────────────────────────────

        [Test]
        public void TwoExceptionsOnTheSameLine_DoNotLeakIntoTheNextStop()
        {
            var correlation = new DebugStopCorrelation();

            long first = correlation.BeginStop(DebugStopReason.ExceptionThrown, 0);
            correlation.OnExceptionEvent(Event("First"));

            correlation.Invalidate();

            long second = correlation.BeginStop(DebugStopReason.ExceptionThrown, 0);
            correlation.OnExceptionEvent(Event("Second"));

            Assert.Multiple(() =>
            {
                Assert.That(correlation.GetSnapshot(first), Is.Null, "an old generation is never returned");
                Assert.That(correlation.GetSnapshot(second).Name, Is.EqualTo("Second"));
            });
        }

        [Test]
        public void LateCallbackOfThePreviousStop_IsNotUsedByTheNextExceptionStop()
        {
            var correlation = new DebugStopCorrelation();

            long first = correlation.BeginStop(DebugStopReason.ExceptionThrown, 0);
            correlation.OnExceptionEvent(Event("First"));

            correlation.Invalidate();
            correlation.OnExceptionEvent(Event("Late"));

            long second = correlation.BeginStop(DebugStopReason.ExceptionThrown, 0);

            Assert.Multiple(() =>
            {
                Assert.That(correlation.GetSnapshot(first), Is.Null);
                Assert.That(correlation.GetSnapshot(second), Is.Null);
            });
        }

        [Test]
        public void Invalidate_ClearsAnAttachedEvent()
        {
            var correlation = new DebugStopCorrelation();
            long generation = correlation.BeginStop(DebugStopReason.ExceptionThrown, 0);
            correlation.OnExceptionEvent(Event("E"));

            correlation.Invalidate();

            Assert.That(correlation.GetSnapshot(generation), Is.Null);
        }

        [Test]
        public void EventAfterInvalidate_IsNotAttachedToTheEndedStop()
        {
            var correlation = new DebugStopCorrelation();
            long generation = correlation.BeginStop(DebugStopReason.ExceptionThrown, 0);

            correlation.Invalidate();
            correlation.OnExceptionEvent(Event("Late"));

            Assert.That(correlation.GetSnapshot(generation), Is.Null);
        }

        [Test]
        public void Snapshot_IsNotReturnedForAnUnknownGeneration()
        {
            var correlation = new DebugStopCorrelation();
            long generation = correlation.BeginStop(DebugStopReason.ExceptionThrown, 0);
            correlation.OnExceptionEvent(Event("E"));

            Assert.Multiple(() =>
            {
                Assert.That(correlation.GetSnapshot(generation + 100), Is.Null);
                Assert.That(correlation.GetSnapshot(0), Is.Null);
            });
        }

        [Test]
        public void NullEvent_IsIgnored()
        {
            var correlation = new DebugStopCorrelation();
            long generation = correlation.BeginStop(DebugStopReason.ExceptionThrown, 0);

            correlation.OnExceptionEvent(null);

            Assert.That(correlation.GetSnapshot(generation), Is.Null);
        }
    }
}
