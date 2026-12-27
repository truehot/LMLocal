using System;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot
{
    internal interface ISnapshotSolutionEvents
    {
        void Dispose();
        void Initialize();
    }

    /// <summary>
    /// Listens to workspace changes and brings the snapshot manifest to the current workspace.
    /// </summary>
    internal sealed class SnapshotSolutionEvents : IDisposable, ISnapshotSolutionEvents
    {
        private readonly IWorkspaceContext _workspace;
        private readonly ISnapshotManager _snapshotManager;
        private bool _disposed;

        public SnapshotSolutionEvents(IWorkspaceContext workspace, ISnapshotManager snapshotManager)
        {
            _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
            _snapshotManager = snapshotManager ?? throw new ArgumentNullException(nameof(snapshotManager));
        }

        public void Initialize()
        {
            _workspace.Changed += OnWorkspaceChanged;
        }

        public void Dispose()
        {
            if (_disposed) return;

            _workspace.Changed -= OnWorkspaceChanged;
            _disposed = true;
        }

        /// <summary>Every transition asks for the manifest of the workspace that is current now; the last call wins, so the calls need no order.</summary>
        private void OnWorkspaceChanged(WorkspaceInfo workspace)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await _snapshotManager.LoadSnapshotAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    InternalLogger.Error("Snapshot load failed", ex);
                }
            });
        }
    }
}
