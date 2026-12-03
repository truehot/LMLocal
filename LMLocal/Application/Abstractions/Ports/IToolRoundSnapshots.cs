using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.ChatSession.Messages;

namespace LMLocal.Application.Abstractions.Ports
{
    /// <summary>Snapshot work one round of tool calls needs: the batch around it and the files it changed.</summary>
    internal interface IToolRoundSnapshots
    {
        /// <summary>Opens the snapshot batch the writes of the round go into.</summary>
        Task BeginBatchAsync(CancellationToken cancellationToken);

        /// <summary>Closes the batch opened by <see cref="BeginBatchAsync"/>, keeping what the round wrote.</summary>
        Task EndBatchAsync(CancellationToken cancellationToken);

        /// <summary>Changed files of the current snapshot, in snapshot order, without null entries.</summary>
        Task<IReadOnlyList<SessionFileChange>> GetChangedFilesAsync();
    }
}
