using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.ChatSession.Messages;

namespace LMLocal.Application.Abstractions.Ports
{
    /// <summary>Snapshot work one round of tool calls needs: the batch around it and the files it changed.</summary>
    internal interface IToolRoundSnapshots
    {
        /// <summary>Opens the snapshot batch the writes of the round go into; <paramref name="requestId"/> tells which request changed the files, null for an edit that belongs to no chat request.</summary>
        Task BeginBatchAsync(string requestId, CancellationToken cancellationToken);

        /// <summary>Closes the batch opened by <see cref="BeginBatchAsync"/>, keeping what the round wrote.</summary>
        Task EndBatchAsync(CancellationToken cancellationToken);

        /// <summary>Returns the files a replaced answer changed to their state before it; nothing is done when the setting says to keep them. A file that fails is reported by an exception and the call can be repeated.</summary>
        Task DiscardReplacedRequestAsync(string requestId, CancellationToken cancellationToken);

        /// <summary>Changed files of the current snapshot, in snapshot order, without null entries.</summary>
        Task<IReadOnlyList<SessionFileChange>> GetChangedFilesAsync();
    }
}
