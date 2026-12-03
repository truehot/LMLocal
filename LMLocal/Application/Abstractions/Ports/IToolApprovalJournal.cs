using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Tool;

namespace LMLocal.Application.Abstractions.Ports
{
    /// <summary>
    /// Audit journal of the decisions taken for tool calls, one entry per call.
    /// </summary>
    internal interface IToolApprovalJournal
    {
        /// <summary>
        /// Appends one entry. Never throws: a lost line must not break the call it records.
        /// </summary>
        Task AppendAsync(ToolApprovalJournalEntry entry, CancellationToken cancellationToken = default);
    }
}
