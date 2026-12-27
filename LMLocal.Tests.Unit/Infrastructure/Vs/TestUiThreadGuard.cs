using System;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;

namespace LMLocal.Tests.Unit.Infrastructure.Vs
{
    /// <summary>Runs the action on the calling thread, because a test has no Visual Studio UI thread, and counts the requests for it.</summary>
    internal sealed class TestUiThreadGuard : IUiThreadGuard
    {
        /// <summary>How many times the UI thread was requested.</summary>
        public int Requests { get; private set; }

        /// <summary>True while an action runs on the "UI thread".</summary>
        public bool IsInside { get; private set; }

        public async Task<T> RunOnUIThreadAsync<T>(Func<T> action, CancellationToken cancellationToken)
        {
            await Task.Yield();
            Requests++;
            IsInside = true;
            try
            {
                return action();
            }
            finally
            {
                IsInside = false;
            }
        }
    }
}
