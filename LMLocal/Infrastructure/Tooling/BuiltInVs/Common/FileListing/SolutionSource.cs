using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Projects;
using LMLocal.Infrastructure.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing
{
    /// <summary>Source of an open solution: files, projects and folders come from the IVsSolution hierarchy on the UI thread.</summary>
    internal sealed class SolutionSource : IWorkspaceSource
    {
        private readonly IVsDependencies _vsDependencies;
        private readonly IWorkspaceContext _workspace;
        private readonly IUiThreadGuard _uiThreadGuard;
        private readonly ISolutionFileProvider _solutionFileProvider;

        public SolutionSource(IVsDependencies vsDependencies, IWorkspaceContext workspace, IUiThreadGuard uiThreadGuard, ISolutionFileProvider solutionFileProvider)
        {
            _vsDependencies = vsDependencies ?? throw new ArgumentNullException(nameof(vsDependencies));
            _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
            _uiThreadGuard = uiThreadGuard ?? throw new ArgumentNullException(nameof(uiThreadGuard));
            _solutionFileProvider = solutionFileProvider ?? throw new ArgumentNullException(nameof(solutionFileProvider));
        }

        /// <summary>Only the hierarchy walk runs on the UI thread, so a caller stays on a background thread.</summary>
        public Task<WorkspaceFileListing> GetFilesAsync(WorkspaceInfo workspace, bool includeProjects, CancellationToken cancellationToken)
        {
            return _uiThreadGuard.RunOnUIThreadAsync(() =>
            {
                EnsureSameWorkspace(workspace);

                IVsSolution solution = _vsDependencies.GetSolution() ?? throw new InvalidOperationException("No solution is currently open.");
                List<string> files = _solutionFileProvider.GetFiles(solution, includeProjects).ToList();
                return new WorkspaceFileListing(files, false);
            }, cancellationToken);
        }

        public async Task<WorkspaceOverview> GetOverviewAsync(WorkspaceInfo workspace, int maxProjects, CancellationToken cancellationToken)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            EnsureSameWorkspace(workspace);

            IVsSolution solution = _vsDependencies.GetSolution() ?? throw new InvalidOperationException("No solution is currently open.");
            SolutionInspector.SolutionInfo info = SolutionInspector.GetSolutionOverview(solution, workspace.RootDirectory, maxProjects);

            var projects = new List<WorkspaceProject>(info.Projects.Count);
            foreach (SolutionInspector.ProjectInfo project in info.Projects)
                projects.Add(new WorkspaceProject(project.Name, project.Language, project.Path, project.FileCount, project.IsTestProject));

            var overview = new WorkspaceOverview(
                "solution",
                info.SolutionName,
                info.SolutionPath,
                projects,
                info.SolutionFolders,
                info.TotalProjects,
                info.TotalFiles,
                info.Truncated);

            return overview;
        }

        public async Task<IReadOnlyList<string>> FindProjectDirectoriesAsync(WorkspaceInfo workspace, string projectName, CancellationToken cancellationToken)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            EnsureSameWorkspace(workspace);

            var directories = new List<string>();
            var solution = _vsDependencies.GetDTE()?.Solution;
            if (solution == null)
                return directories;

            foreach (var project in ProjectFinder.FindByName(solution, projectName))
            {
                string fullName = ProjectFinder.SafeName(project, ProjectField.FullName);
                if (string.IsNullOrEmpty(fullName))
                    continue;

                string directory = Path.GetDirectoryName(fullName);
                if (!string.IsNullOrEmpty(directory))
                    directories.Add(directory);
            }

            return directories;
        }

        /// <summary>The solution of the call must still be the open one: the hierarchy, DTE and GetSolution() always describe the current workspace.</summary>
        private void EnsureSameWorkspace(WorkspaceInfo workspace)
        {
            if (!ReferenceEquals(workspace, _workspace.Current))
                throw new InvalidOperationException(WorkspaceMessages.ChangedDuringCall);
        }
    }
}
