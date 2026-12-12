using System;
using System.Collections.Generic;
using LMLocal.Core.Common;

namespace LMLocal.Infrastructure.VisualStudio.DebuggerContext
{
    /// <summary>One shared budget of a single collection: every read blocks the UI thread, so slow evaluations must not add up.</summary>
    internal sealed class DebuggerCollectBudget
    {
        private readonly int _totalMilliseconds;
        private readonly Func<long> _elapsedMilliseconds;
        private readonly HashSet<string> _reportedExhaustion = new HashSet<string>(StringComparer.Ordinal);

        public DebuggerCollectBudget(int totalMilliseconds, Func<long> elapsedMilliseconds)
        {
            _totalMilliseconds = totalMilliseconds;
            _elapsedMilliseconds = elapsedMilliseconds ?? throw new ArgumentNullException(nameof(elapsedMilliseconds));
        }

        /// <summary>Time left for the next operation; never negative.</summary>
        public long RemainingMilliseconds
        {
            get
            {
                long remaining = _totalMilliseconds - _elapsedMilliseconds();
                return remaining > 0 ? remaining : 0;
            }
        }

        /// <summary>False once the budget is used up; the exhaustion is logged once per collected part, not per frame.</summary>
        public bool TryContinue(string what)
        {
            if (_elapsedMilliseconds() < _totalMilliseconds)
                return true;

            if (_reportedExhaustion.Add(what ?? string.Empty))
            {
                InternalLogger.Warn(
                    $"ExplainDebugStop: the {_totalMilliseconds} ms collection budget is exhausted; {what} is incomplete.");
            }

            return false;
        }
    }
}
