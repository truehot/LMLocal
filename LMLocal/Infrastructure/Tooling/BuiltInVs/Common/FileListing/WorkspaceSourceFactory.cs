using System;
using LMLocal.Core.Models;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing
{
    /// <summary>Returns the source of the workspace kind that is open at the moment of the request.</summary>
    internal sealed class WorkspaceSourceFactory : IWorkspaceSourceFactory
    {
        private readonly IWorkspaceSource _solutionSource;
        private readonly IWorkspaceSource _folderSource;

        /// <summary>
        /// Both sources arrive as the interface the caller asked for, so the container has to name them itself.
        /// </summary>
        public WorkspaceSourceFactory(IWorkspaceSource solutionSource, IWorkspaceSource folderSource)
        {
            _solutionSource = solutionSource ?? throw new ArgumentNullException(nameof(solutionSource));
            _folderSource = folderSource ?? throw new ArgumentNullException(nameof(folderSource));
        }

        public IWorkspaceSource Get(WorkspaceInfo workspace)
        {
            return workspace != null && workspace.Kind == WorkspaceKind.Folder
                ? _folderSource
                : _solutionSource;
        }
    }
}
