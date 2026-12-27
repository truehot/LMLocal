using System;
using LMLocal.Core.Models;

namespace LMLocal.Application.Abstractions.Ports
{
    /// <summary>What is open in the IDE right now, as one immutable snapshot.</summary>
    internal interface IWorkspaceContext
    {
        /// <summary>Never null: <see cref="WorkspaceInfo.None"/> before initialization and after closing.</summary>
        WorkspaceInfo Current { get; }

        /// <summary>Raised after the workspace was opened and after it was closed.</summary>
        event Action<WorkspaceInfo> Changed;
    }
}
