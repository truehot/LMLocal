using LMLocal.Application.Usage;
using LMLocal.Application.Tool;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace LMLocal.Application.Abstractions.Ports
{
    /// <summary>
    /// Execution router over the tool sources (built-in VS tools, MCP, SubAgents).
    /// </summary>
    public interface IToolRouter
    {
        /// <summary>
        /// Checks whether a tool with the specified name is registered.
        /// </summary>
        bool ToolExists(string toolName);

        /// <summary>
        /// Why a registered tool does not work with what is open now, or null when the workspace is not the reason.
        /// </summary>
        string GetUnavailableReason(string toolName);

        /// <summary>
        /// Executes a tool with the given parameters from LLM response, streaming progress steps when a reporter is supplied.
        /// </summary>
        Task<object> ExecuteAsync(
            string toolName,
            Dictionary<string, object> parameters,
            CancellationToken cancellationToken,
            IProgress<ToolActivityEvent> progress = null,
            ToolExecutionBudget budget = null,
            UsageCallContext context = null);

        /// <summary>
        /// The tool in a message for the user: its quoted name; an MCP tool goes by the name its server gives it, with the server.
        /// </summary>
        string GetToolLabel(string toolName);

        /// <summary>
        /// Gets processing message for a tool based on its parameters.
        /// </summary>
        string GetProcessingMessage(string toolName, Dictionary<string, object> parameters);

        /// <summary>
        /// Gets completion message for a tool based on its execution result.
        /// </summary>
        string GetCompletionMessage(string toolName, object result);

        /// <summary>
        /// Returns the maximum execution time for a tool, or null when the caller should use the default timeout.
        /// </summary>
        TimeSpan? GetToolTimeout(string toolName);
    }
}
