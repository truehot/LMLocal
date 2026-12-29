using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.ChatSession.Messages;
using LMLocal.Core.Models;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot
{
    /// <summary>Narrows the snapshot manager to the batch and the changed files of one tool round.</summary>
    internal sealed class ToolRoundSnapshots : IToolRoundSnapshots
    {
        private readonly ISnapshotManager _snapshotManager;
        private readonly ISettingsManager _settingsManager;

        public ToolRoundSnapshots(ISnapshotManager snapshotManager, ISettingsManager settingsManager)
        {
            _snapshotManager = snapshotManager ?? throw new ArgumentNullException(nameof(snapshotManager));
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
        }

        /// <summary>Opens the batch; the keep-changes setting is read on every call, so a changed setting applies to the next round.</summary>
        public Task BeginBatchAsync(string requestId, CancellationToken cancellationToken)
        {
            bool keepLastRequestOnly = string.Equals(KeepChangesMode(), KeepChangesModes.LastRequest, StringComparison.Ordinal);
            return _snapshotManager.BeginBatchAsync(requestId, keepLastRequestOnly, cancellationToken);
        }

        public Task EndBatchAsync(CancellationToken cancellationToken)
        {
            return _snapshotManager.EndBatchAsync(cancellationToken);
        }

        /// <summary>Discards the files of the replaced answer unless the setting keeps them; read on every call.</summary>
        public Task DiscardReplacedRequestAsync(string requestId, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(requestId))
                return Task.CompletedTask;

            if (!string.Equals(ReplacedAnswerMode(), ReplacedAnswerModes.Discard, StringComparison.Ordinal))
                return Task.CompletedTask;

            return _snapshotManager.RollbackRequestAsync(requestId, cancellationToken);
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

        private string KeepChangesMode()
        {
            return KeepChangesModes.Normalize(_settingsManager.Current?.KeepChangesMode);
        }

        private string ReplacedAnswerMode()
        {
            return ReplacedAnswerModes.Normalize(_settingsManager.Current?.ReplacedAnswerMode);
        }
    }
}
