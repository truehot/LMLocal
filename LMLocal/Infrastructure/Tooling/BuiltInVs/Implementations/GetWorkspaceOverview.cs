using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Abstractions;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing;
using Newtonsoft.Json;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations
{
    internal interface IGetWorkspaceOverview : IBuiltInTool
    {
    }

    /// <summary>Summary of the open workspace: projects, folders and file counts of an open solution or an open folder.</summary>
    internal class GetWorkspaceOverview : IGetWorkspaceOverview
    {
        /// <summary>Projects named in the response; has_more_results is set when the workspace has more.</summary>
        internal const int MaxProjects = 200;

        private readonly IWorkspaceContext _workspace;
        private readonly IWorkspaceSourceFactory _workspaceSources;

        public string ToolName => "get_workspace_overview";
        public ToolAccessLevel AccessLevel => ToolAccessLevel.ReadOnly;
        public WorkspaceSupport SupportedWorkspaces => WorkspaceSupport.SolutionOrFolder;

        public GetWorkspaceOverview(IWorkspaceContext workspace, IWorkspaceSourceFactory workspaceSources)
        {
            _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
            _workspaceSources = workspaceSources ?? throw new ArgumentNullException(nameof(workspaceSources));
        }

        public ToolDefinition GetToolInfo()
        {
            return new ToolDefinition
            {
                Name = ToolName,
                Description = "Returns a high-level summary of the open workspace (solution): kind ('solution' or 'folder'), name, path, project list (with language, file count, test project flag), top-level folders and total file count. With an open solution the projects are the solution projects; with an open folder they are the folders that hold a project file (.csproj, .vbproj, .fsproj, .vcxproj, .jsproj, .pyproj), a package.json or a Python project marker, and the total file count covers all files of the folder. Use when you need to discover the workspace (solution) structure or choose a project. The projects array is limited to 200 entries; has_more_results=true means some projects or files were not included. Call once and refer to the result.",
                Parameters = new ToolParameters
                {
                    Type = "object",
                    Properties = new Dictionary<string, ToolDetails>(),
                    Required = new List<string>()
                }
            };
        }

        public async Task<object> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken cancellationToken = default)
        {
            try
            {
                var workspace = _workspace.Current;
                if (!workspace.IsOpen)
                    return Error(WorkspaceMessages.NothingOpen);

                WorkspaceOverview overview = await _workspaceSources
                    .Get(workspace)
                    .GetOverviewAsync(workspace, MaxProjects, cancellationToken)
                    .ConfigureAwait(false);

                var response = new WorkspaceOverviewResponse
                {
                    Kind = overview.Kind,
                    Name = overview.Name,
                    Path = overview.Path,
                    TotalProjects = overview.TotalProjects,
                    TotalFiles = overview.TotalFiles,
                    HasMoreResults = overview.HasMoreResults,
                    Folders = new List<string>(overview.Folders),
                    Projects = new List<ProjectOverviewItem>(),
                    Success = true,
                    ErrorMessage = null
                };

                foreach (WorkspaceProject project in overview.Projects)
                {
                    response.Projects.Add(new ProjectOverviewItem
                    {
                        Name = project.Name,
                        Language = project.Language,
                        Path = project.Path,
                        FileCount = project.FileCount,
                        IsTestProject = project.IsTestProject
                    });
                }

                return response;
            }
            catch (OperationCanceledException)
            {
                return Error("Operation was cancelled.");
            }
            catch (Exception ex)
            {
                InternalLogger.Error("Failed to generate workspace overview", ex);
                return Error(ex.Message);
            }
        }

        private WorkspaceOverviewResponse Error(string errorMessage)
        {
            return new WorkspaceOverviewResponse
            {
                Kind = null,
                Name = null,
                Path = null,
                TotalProjects = 0,
                TotalFiles = 0,
                HasMoreResults = false,
                Projects = new List<ProjectOverviewItem>(),
                Folders = new List<string>(),
                Success = false,
                ErrorMessage = errorMessage
            };
        }

        public string GetProcessingMessage(Dictionary<string, object> parameters)
        {
            return "Loading workspace structure... ";
        }

        public string GetCompletionMessage(object result)
        {
            if (result is WorkspaceOverviewResponse overview)
                return overview.Success
                    ? $"Loaded {overview.TotalProjects} {Pluralizer.Pluralize(overview.TotalProjects, "project", "projects")}, {overview.TotalFiles} {Pluralizer.Pluralize(overview.TotalFiles, "file", "files")}."
                    : $"Failed to load: {overview.ErrorMessage}";
            return "Workspace overview loaded.";
        }

        public class WorkspaceOverviewResponse
        {
            /// <summary>"solution" or "folder".</summary>
            [JsonProperty("kind")]
            public string Kind { get; set; }

            [JsonProperty("name")]
            public string Name { get; set; }

            [JsonProperty("path")]
            public string Path { get; set; }

            [JsonProperty("total_projects")]
            public int TotalProjects { get; set; }

            [JsonProperty("total_files")]
            public int TotalFiles { get; set; }

            [JsonProperty("has_more_results")]
            public bool HasMoreResults { get; set; }

            [JsonProperty("projects")]
            public List<ProjectOverviewItem> Projects { get; set; }

            [JsonProperty("folders")]
            public List<string> Folders { get; set; }

            [JsonProperty("success")]
            public bool Success { get; set; }

            [JsonProperty("error_message", NullValueHandling = NullValueHandling.Ignore)]
            public string ErrorMessage { get; set; }
        }

        public class ProjectOverviewItem
        {
            [JsonProperty("name")]
            public string Name { get; set; }

            [JsonProperty("language")]
            public string Language { get; set; }

            [JsonProperty("path")]
            public string Path { get; set; }

            [JsonProperty("file_count")]
            public int FileCount { get; set; }

            [JsonProperty("is_test_project")]
            public bool IsTestProject { get; set; }
        }
    }
}
