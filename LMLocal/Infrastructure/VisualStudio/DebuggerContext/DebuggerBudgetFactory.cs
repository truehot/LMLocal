using System.Diagnostics;

namespace LMLocal.Infrastructure.VisualStudio.DebuggerContext
{
    /// <summary>Creates the budget of one collection; the elapsed time source is replaceable, so tests need no real seconds.</summary>
    internal class DebuggerBudgetFactory
    {
        /// <summary>Total time a single full collection may spend on the UI thread.</summary>
        public const int CollectBudgetMs = 3000;

        public virtual DebuggerCollectBudget Create()
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            return new DebuggerCollectBudget(CollectBudgetMs, () => stopwatch.ElapsedMilliseconds);
        }
    }
}
