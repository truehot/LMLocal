using LMLocal.Core.Models;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Tooling.Abstractions;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Abstractions
{
    internal interface IBuiltInTool : ITool
    {
        /// <summary>
        /// Access level for this tool. ReadOnly tools can only read solution files;
        /// Execution tools can run external processes without modifying files;
        /// FullAccess tools can add, change, delete files.
        /// </summary>
        ToolAccessLevel AccessLevel { get; }

        /// <summary>Workspace kinds this tool works in; the tool is offered to the model only while the current workspace kind is one of them.</summary>
        WorkspaceSupport SupportedWorkspaces { get; }

        string GetProcessingMessage(Dictionary<string, object> parameters);
        string GetCompletionMessage(object result);
        Task<object> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken cancellationToken = default);
    }
}
