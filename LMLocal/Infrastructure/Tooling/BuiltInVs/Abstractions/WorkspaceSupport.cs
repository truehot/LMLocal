using System;
using LMLocal.Core.Models;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Abstractions
{
    /// <summary>Workspace kinds a built-in tool can work in.</summary>
    [Flags]
    internal enum WorkspaceSupport
    {
        /// <summary>Nothing is open.</summary>
        NothingOpen = 1,

        /// <summary>A solution is open.</summary>
        Solution = 2,

        /// <summary>A folder is open.</summary>
        Folder = 4,

        /// <summary>Something is open: a solution or a folder.</summary>
        SolutionOrFolder = Solution | Folder,

        /// <summary>Every workspace kind.</summary>
        All = NothingOpen | Solution | Folder
    }

    internal static class WorkspaceSupportExtensions
    {
        /// <summary>True when a tool declaring <paramref name="support"/> works in a workspace of the given kind.</summary>
        public static bool Supports(this WorkspaceSupport support, WorkspaceKind kind)
        {
            switch (kind)
            {
                case WorkspaceKind.Solution:
                    return (support & WorkspaceSupport.Solution) != 0;
                case WorkspaceKind.Folder:
                    return (support & WorkspaceSupport.Folder) != 0;
                default:
                    return (support & WorkspaceSupport.NothingOpen) != 0;
            }
        }
    }
}
