using System;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Threading;

namespace LMLocal.Infrastructure.VisualStudio.DebuggerContext
{
    /// <summary>The UI-thread marshalling the coordinator needs; replaceable, so the coordinator is testable without Visual Studio.</summary>
    internal class DebuggerThreading
    {
        /// <summary>True when the caller already runs on the UI thread; an uninitialized Visual Studio counts as available.</summary>
        public virtual bool IsMainThread
        {
            get
            {
                try
                {
                    return ThreadHelper.CheckAccess();
                }
                catch (Exception)
                {
                    return true;
                }
            }
        }

        /// <summary>Runs <paramref name="read"/> on the UI thread; a wrapper that only switches would not move the caller's continuation.</summary>
        public virtual async Task<T> RunOnMainThreadAsync<T>(Func<T> read, CancellationToken cancellationToken)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            return read();
        }

        /// <summary>Runs an action on the UI thread through the package task factory, without awaiting it.</summary>
        public virtual void RunOnMainThread(Action action)
        {
            if (action == null)
                return;

            if (IsMainThread)
            {
                action();
                return;
            }

            JoinableTaskFactory joinableTaskFactory = ThreadHelper.JoinableTaskFactory;
            if (joinableTaskFactory == null)
            {
                action();
                return;
            }

            _ = joinableTaskFactory.RunAsync(async () =>
            {
                await joinableTaskFactory.SwitchToMainThreadAsync();
                action();
            });
        }
    }
}
