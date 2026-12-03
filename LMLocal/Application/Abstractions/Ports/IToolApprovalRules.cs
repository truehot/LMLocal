using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Tool;

namespace LMLocal.Application.Abstractions.Ports
{
    /// <summary>
    /// Source of the tool approval rules: whether a call has to be confirmed, and the permanent permission a confirmation
    /// can write.
    /// </summary>
    internal interface IToolApprovalRules
    {
        /// <summary>
        /// What the rules say about <paramref name="toolName"/>. A tool that needs no confirmation at all answers with
        /// <see cref="ToolApprovalRequirement.Required"/> false, without reading any configuration.
        /// </summary>
        Task<ToolApprovalRequirement> GetRequirementAsync(string toolName, CancellationToken cancellationToken = default);

        /// <summary>
        /// Stores the permanent permission of one tool, so its future calls run without a card.
        /// </summary>
        Task SetAlwaysAllowAsync(string serverName, string toolName, CancellationToken cancellationToken = default);
    }
}
