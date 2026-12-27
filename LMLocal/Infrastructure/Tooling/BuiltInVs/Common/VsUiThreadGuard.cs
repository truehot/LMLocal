using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Shell;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common
{
    /// <summary>Runs the part of a call that needs the Visual Studio UI thread; tests replace it, because they have no such thread.</summary>
    internal interface IUiThreadGuard
    {
        /// <summary>Runs <paramref name="action"/> on the UI thread; a caller that awaits it from a background thread continues on a background thread.</summary>
        Task<T> RunOnUIThreadAsync<T>(Func<T> action, CancellationToken cancellationToken);
    }

    /// <summary>Production implementation over the Visual Studio JoinableTaskFactory.</summary>
    internal sealed class VsUiThreadGuard : IUiThreadGuard
    {
        public async Task<T> RunOnUIThreadAsync<T>(Func<T> action, CancellationToken cancellationToken)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            return action();
        }
    }
}
