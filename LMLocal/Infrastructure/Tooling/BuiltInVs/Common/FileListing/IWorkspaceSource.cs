using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Models;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing
{
    /// <summary>Files of a workspace and whether the source stopped before the whole workspace was listed.</summary>
    internal sealed class WorkspaceFileListing
    {
        public static readonly WorkspaceFileListing Empty = new WorkspaceFileListing(new string[0], false);

        public WorkspaceFileListing(IReadOnlyList<string> files, bool isTruncated)
        {
            Files = files ?? new string[0];
            IsTruncated = isTruncated;
        }

        public IReadOnlyList<string> Files { get; }

        /// <summary>True when the source stopped at its own limit, so files of the workspace are missing.</summary>
        public bool IsTruncated { get; }
    }

    /// <summary>One project of a workspace overview.</summary>
    internal sealed class WorkspaceProject
    {
        public WorkspaceProject(string name, string language, string path, int fileCount, bool isTestProject)
        {
            Name = name;
            Language = language;
            Path = path;
            FileCount = fileCount;
            IsTestProject = isTestProject;
        }

        public string Name { get; }
        public string Language { get; }
        public string Path { get; }
        public int FileCount { get; }
        public bool IsTestProject { get; }
    }

    /// <summary>Structure of the open workspace: projects, folders and file counts of a solution or a folder.</summary>
    internal sealed class WorkspaceOverview
    {
        public static readonly WorkspaceOverview Empty = new WorkspaceOverview("solution", null, null, new WorkspaceProject[0], new string[0], 0, 0, false);

        public WorkspaceOverview(
            string kind,
            string name,
            string path,
            IReadOnlyList<WorkspaceProject> projects,
            IReadOnlyList<string> folders,
            int totalProjects,
            int totalFiles,
            bool hasMoreResults)
        {
            Kind = kind;
            Name = name;
            Path = path;
            Projects = projects ?? new WorkspaceProject[0];
            Folders = folders ?? new string[0];
            TotalProjects = totalProjects;
            TotalFiles = totalFiles;
            HasMoreResults = hasMoreResults;
        }

        /// <summary>"solution" or "folder".</summary>
        public string Kind { get; }
        public string Name { get; }
        public string Path { get; }
        public IReadOnlyList<WorkspaceProject> Projects { get; }
        public IReadOnlyList<string> Folders { get; }
        public int TotalProjects { get; }
        public int TotalFiles { get; }
        public bool HasMoreResults { get; }
    }

    /// <summary>Where the files, projects and overview of a workspace come from.</summary>
    internal interface IWorkspaceSource
    {
        Task<WorkspaceFileListing> GetFilesAsync(WorkspaceInfo workspace, bool includeProjects, CancellationToken cancellationToken);

        Task<WorkspaceOverview> GetOverviewAsync(WorkspaceInfo workspace, int maxProjects, CancellationToken cancellationToken);

        /// <summary>Folders of the projects whose name, project file name or unique name equals <paramref name="projectName"/>.</summary>
        Task<IReadOnlyList<string>> FindProjectDirectoriesAsync(WorkspaceInfo workspace, string projectName, CancellationToken cancellationToken);
    }

    /// <summary>Picks the source of the workspace at the moment of the request.</summary>
    internal interface IWorkspaceSourceFactory
    {
        IWorkspaceSource Get(WorkspaceInfo workspace);
    }
}
