using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.ChatSession.Messages;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot
{
    /// <summary>Narrows the snapshot manager to the batch and the changed files of one tool round.</summary>
    internal sealed class ToolRoundSnapshots : IToolRoundSnapshots
    {
        private readonly ISnapshotManager _snapshotManager;

        public ToolRoundSnapshots(ISnapshotManager snapshotManager)
        {
            _snapshotManager = snapshotManager ?? throw new ArgumentNullException(nameof(snapshotManager));
        }

        public Task BeginBatchAsync(CancellationToken cancellationToken)
        {
            return _snapshotManager.BeginBatchAsync(cancellationToken);
        }

        public Task EndBatchAsync(CancellationToken cancellationToken)
        {
            return _snapshotManager.EndBatchAsync(cancellationToken);
        }

        public async Task<IReadOnlyList<SessionFileChange>> GetChangedFilesAsync()
        {
            var changed = await _snapshotManager.GetChangedFilesWithStatusAsync().ConfigureAwait(false);
            if (changed == null)
                return Array.Empty<SessionFileChange>();

            var result = new List<SessionFileChange>(changed.Count);
            foreach (var change in changed)
            {
                if (change != null)
                    result.Add(new SessionFileChange { RelativePath = change.RelativePath, Status = change.Status });
            }

            return result;
        }
    }
}
