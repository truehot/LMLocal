using System;
using System.Threading;
using System.Threading.Tasks;
using EnvDTE;
using LMLocal.Core.Common;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Projects
{
    /// <summary>What Visual Studio holds for a file written on disk by a tool.</summary>
    internal enum ProjectReloadCheck
    {
        NotAProject,
        Solution,
        NotLoaded,
        HasUnsavedChanges,
        Loaded
    }

    /// <summary>Keeps the project Visual Studio keeps in memory in step with a write to its file on disk.</summary>
    internal interface IProjectReloader
    {
        /// <summary>What Visual Studio holds for the file: a loaded project, with or without unsaved changes, the solution, or nothing.</summary>
        Task<ProjectReloadCheck> CheckAsync(string absolutePath, CancellationToken cancellationToken);

        /// <summary>Unsaved changes of the loaded project whatever its file extension; false when it is not loaded.</summary>
        Task<bool> HasUnsavedChangesAsync(string absolutePath, CancellationToken cancellationToken);

        /// <summary>Reloads the project from disk; false when it is not loaded or the reload failed.</summary>
        Task<bool> ReloadAsync(string absolutePath, CancellationToken cancellationToken);
    }

    internal sealed class ProjectReloader : IProjectReloader
    {
        private readonly IVsDependencies _vsDependencies;

        public ProjectReloader(IVsDependencies vsDependencies)
        {
            _vsDependencies = vsDependencies ?? throw new ArgumentNullException(nameof(vsDependencies));
        }

        public async Task<ProjectReloadCheck> CheckAsync(string absolutePath, CancellationToken cancellationToken)
        {
            ProjectFileKind kind = ProjectFileKinds.Resolve(absolutePath);
            if (kind == ProjectFileKind.None)
                return ProjectReloadCheck.NotAProject;
            if (kind == ProjectFileKind.Solution)
                return ProjectReloadCheck.Solution;

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            Project project = FindProject(absolutePath);
            if (project == null)
                return ProjectReloadCheck.NotLoaded;

            return IsProjectDirty(project) ? ProjectReloadCheck.HasUnsavedChanges : ProjectReloadCheck.Loaded;
        }

        public async Task<bool> HasUnsavedChangesAsync(string absolutePath, CancellationToken cancellationToken)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            Project project = FindProject(absolutePath);
            return project != null && IsProjectDirty(project);
        }

        public async Task<bool> ReloadAsync(string absolutePath, CancellationToken cancellationToken)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            Project project = FindProject(absolutePath);
            return project != null && TryReloadProject(project);
        }

        /// <summary>The project Visual Studio loaded from this file, or null when it is not part of the open solution.</summary>
        private Project FindProject(string absolutePath)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            EnvDTE80.DTE2 dte = _vsDependencies.GetDTE();
            return ProjectFinder.FindByPathSafe(dte?.Solution, absolutePath);
        }

        /// <summary>
        /// Reloads the project from disk, so that a later <see cref="Project.Save"/> writes the disk version plus the change
        /// instead of a stale in-memory copy that would revert edits made outside Visual Studio.
        /// </summary>
        private bool TryReloadProject(Project project)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (project == null)
                return false;

            string projectPath = ProjectFinder.SafeName(project, ProjectField.FullName) ?? "?";
            try
            {
                var solution = _vsDependencies.GetSolution();
                if (!(solution is IVsSolution4 solution4))
                {
                    InternalLogger.Warn("ProjectReloader: IVsSolution4 is not available, the project was not reloaded from disk.");
                    return false;
                }

                if (solution.GetProjectOfUniqueName(project.UniqueName, out IVsHierarchy hierarchy) != VSConstants.S_OK || hierarchy == null)
                {
                    InternalLogger.Warn($"ProjectReloader: project '{projectPath}' is not part of the open solution, it was not reloaded from disk.");
                    return false;
                }

                if (solution.GetGuidOfProject(hierarchy, out Guid projectGuid) != VSConstants.S_OK)
                {
                    InternalLogger.Warn($"ProjectReloader: the project GUID of '{projectPath}' is not available, the project was not reloaded from disk.");
                    return false;
                }

                int hr = solution4.ReloadProject(projectGuid);
                if (ErrorHandler.Failed(hr))
                {
                    InternalLogger.Warn($"ProjectReloader: reloading '{projectPath}' from disk failed with HRESULT 0x{hr:X8}.");
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"ProjectReloader: failed to reload project '{projectPath}' from disk", ex);
                return false;
            }
        }

        /// <summary>Unsaved project changes in Visual Studio; a project system that does not report it counts as saved.</summary>
        private static bool IsProjectDirty(Project project)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                return project.IsDirty;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"ProjectReloader: IsDirty is not available for '{ProjectFinder.SafeName(project, ProjectField.FullName)}'", ex);
                return false;
            }
        }
    }
}
