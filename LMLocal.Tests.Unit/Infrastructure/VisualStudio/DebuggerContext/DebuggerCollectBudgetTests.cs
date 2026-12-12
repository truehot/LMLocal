using System.Collections.Generic;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.VisualStudio.DebuggerContext;
using NUnit.Framework;

namespace LMLocal.Tests.Unit
{
    [TestFixture]
    public class DebuggerCollectBudgetTests
    {
        [Test]
        public void TryContinue_IsTrueWhileTimeIsLeft()
        {
            var budget = new DebuggerCollectBudget(3000, () => 2999);

            Assert.That(budget.TryContinue("the stack"), Is.True);
            Assert.That(budget.RemainingMilliseconds, Is.EqualTo(1));
        }

        [Test]
        public void TryContinue_IsFalseOnceTheBudgetIsUsedUp()
        {
            long elapsed = 0;
            var budget = new DebuggerCollectBudget(3000, () => elapsed);

            Assert.That(budget.TryContinue("the stack"), Is.True);

            elapsed = 3000;

            Assert.That(budget.TryContinue("the stack"), Is.False);
            Assert.That(budget.RemainingMilliseconds, Is.EqualTo(0));
        }

        [Test]
        public void RemainingMilliseconds_NeverGoesBelowZero()
        {
            var budget = new DebuggerCollectBudget(3000, () => 9000);

            Assert.That(budget.RemainingMilliseconds, Is.EqualTo(0));
            Assert.That(budget.TryContinue("the stack"), Is.False);
        }

        [Test]
        public void RemainingMilliseconds_StartsFromTheWholeBudget()
        {
            var budget = new DebuggerCollectBudget(DebuggerBudgetFactory.CollectBudgetMs, () => 0);

            Assert.That(budget.RemainingMilliseconds, Is.EqualTo(DebuggerBudgetFactory.CollectBudgetMs));
        }

        // ────────────────────────────── stack read cut by the budget ──────────────────────────────

        [Test]
        public void StackRead_BudgetExhaustedBeforeTheFirstFrame_IsUnavailableNotEmpty()
        {
            var result = DebugStackReadResult.FromEnumeration(
                new List<DebugStackFrameInfo>(), "the collection budget is exhausted");

            Assert.Multiple(() =>
            {
                Assert.That(result.Availability, Is.EqualTo(DebugStackAvailability.Unavailable));
                Assert.That(result.Note, Is.EqualTo("the collection budget is exhausted"));
            });
        }

        [Test]
        public void StackRead_EnumerationWithoutFramesAndWithoutStop_IsEmpty()
        {
            var result = DebugStackReadResult.FromEnumeration(new List<DebugStackFrameInfo>(), null);

            Assert.That(result.Availability, Is.EqualTo(DebugStackAvailability.Empty));
        }

        [Test]
        public void StackRead_BudgetExhaustedAfterSomeFrames_IsPartial()
        {
            var result = DebugStackReadResult.FromEnumeration(
                new List<DebugStackFrameInfo> { new DebugStackFrameInfo { FunctionName = "main" } },
                "the collection budget is exhausted");

            Assert.That(result.Availability, Is.EqualTo(DebugStackAvailability.Partial));
        }

        // ────────────────────────────── evaluator timeout of the managed chain ──────────────────────────────

        [Test]
        public void ExpressionTimeout_ExhaustedBudget_StartsNoEvaluation()
        {
            var budget = new DebuggerCollectBudget(3000, () => 3000);

            bool allowed = ManagedDebugExceptionReader.TryGetExpressionTimeout(budget, out int timeout);

            Assert.Multiple(() =>
            {
                Assert.That(allowed, Is.False, "no evaluator call may start once the budget is used up");
                Assert.That(timeout, Is.EqualTo(0));
            });
        }

        [Test]
        public void ExpressionTimeout_IsLimitedByTheRestOfTheBudget()
        {
            var budget = new DebuggerCollectBudget(3000, () => 2700);

            bool allowed = ManagedDebugExceptionReader.TryGetExpressionTimeout(budget, out int timeout);

            Assert.Multiple(() =>
            {
                Assert.That(allowed, Is.True);
                Assert.That(timeout, Is.EqualTo(300));
            });
        }

        [Test]
        public void ExpressionTimeout_IsTheEvaluatorLimitWhenTheBudgetIsLarge()
        {
            var budget = new DebuggerCollectBudget(3000, () => 0);

            ManagedDebugExceptionReader.TryGetExpressionTimeout(budget, out int timeout);

            Assert.That(timeout, Is.EqualTo(1000));
        }
    }
}
