using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Tool;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Abstractions
{
    /// <summary>A built-in tool that reports progress steps while it runs, such as <c>csharp_script</c> reporting the model calls of a script.</summary>
    internal interface IBuiltInToolProgress
    {
        /// <summary>Runs the tool with the applied timeout and a sink for its progress events.</summary>
        Task<object> ExecuteAsync(Dictionary<string, object> parameters, TimeSpan appliedTimeout, CancellationToken cancellationToken, IProgress<ToolActivityEvent> progress);
    }
}
