using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Abstractions;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations
{
    internal interface IListDirectory : IBuiltInTool
    {
    }

    internal class ListDirectory : IListDirectory
    {
        private readonly IWorkspaceContext _workspace;
        private readonly IPathResolver _pathResolver;
        private readonly IToolPathResolver _toolPathResolver;
        private readonly IFileSystem _fileSystem;
        private const int MaxEntries = 200;


        public string ToolName => "list_directory";
        public ToolAccessLevel AccessLevel => ToolAccessLevel.ReadOnly;

        public WorkspaceSupport SupportedWorkspaces => WorkspaceSupport.SolutionOrFolder;

        public ListDirectory(IWorkspaceContext workspace, IPathResolver pathResolver, IFileSystem fileSystem, IToolPathResolver toolPathResolver = null)
        {
            _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
            _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
            _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
            _toolPathResolver = toolPathResolver ?? new ToolPathResolver(pathResolver, fileSystem);
        }

        public ToolDefinition GetToolInfo()
        {
            return new ToolDefinition
            {
                Name = ToolName,
                Description = "Lists files and subdirectories within a given path. Generated and dependency directories (bin, obj, node_modules, .git, etc.) are automatically excluded from results. Returns up to 200 entries; if has_more_results is true, the directory has more entries not shown. Only works inside the workspace (solution) root — paths outside the workspace (solution) are rejected. Use '.' for the workspace (solution) root. Independent: several calls can go in one response.",
                Parameters = new ToolParameters
                {
                    Type = "object",
                    Properties = new Dictionary<string, ToolDetails>
                    {
                        { "directory_path", new ToolDetails { Type = "string", Description = "Path to list (relative to the workspace (solution) root or absolute). Use '.' for the workspace (solution) root." } }
                    },
                    Required = new List<string> { "directory_path" }
                }
            };
        }

        public async Task<object> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken cancellationToken = default)
        {
            try
            {
                var (directoryPath, error) = ExtractAndValidateParameters(parameters);
                if (error != null)
                    return Error(error, directoryPath);

                var workspace = _workspace.Current;
                if (!workspace.IsOpen)
                    return Error(WorkspaceMessages.NothingOpen, directoryPath);

                string solutionDir = workspace.RootDirectory;

                ToolPathResult resolved = await _toolPathResolver.ResolveAsync(
                    directoryPath, "directory_path", ToolPathKind.Folder, true, solutionDir, cancellationToken).ConfigureAwait(false);
                if (!resolved.Success)
                    return Error(resolved.Error, directoryPath);

                var result = await EnumerateDirectoryContentsAsync(resolved.AbsolutePath, solutionDir, cancellationToken);

                result.DirectoryPath = string.IsNullOrEmpty(resolved.RelativePath) ? "." : resolved.RelativePath;
                result.Warning = resolved.Note;
                return result;
            }
            catch (Exception ex)
            {
                return new DirectoryContentsResponse
                {
                    Success = false,
                    ErrorMessage = ex.Message,
                    DirectoryPath = parameters?.TryGetValue("directory_path", out var dp) == true ? dp?.ToString() : "",
                    Entries = new List<DirectoryEntry>(),
                    HasMoreResults = false
                };
            }
        }

        private async Task<DirectoryContentsResponse> EnumerateDirectoryContentsAsync(string absolutePath, string solutionDir, CancellationToken cancellationToken)
        {
            var result = new DirectoryContentsResponse
            {
                DirectoryPath = "",
                Entries = new List<DirectoryEntry>(),
                Success = true,
                ErrorMessage = null
            };

            try
            {
                var entries = await _fileSystem.EnumerateDirectoryAsync(absolutePath, VsFileFilter.ExcludedDirectories, cancellationToken);

                int entryCount = 0;
                foreach (var entry in entries)
                {
                    if (entryCount >= MaxEntries)
                    {
                        result.HasMoreResults = true;
                        break;
                    }

                    cancellationToken.ThrowIfCancellationRequested();

                    if (!_pathResolver.TryGetRelativePath(entry.FullPath, solutionDir, out string entryRelativePath))
                        entryRelativePath = entry.FullPath;

                    result.Entries.Add(new DirectoryEntry
                    {
                        Name = entry.Name,
                        Path = entryRelativePath,
                        Type = entry.IsDirectory ? "directory" : "file"
                    });
                    entryCount++;
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                result.Success = false;
                result.ErrorMessage = $"Access denied to directory '{absolutePath}': {ex.Message}";
            }
            catch (IOException ex)
            {
                result.Success = false;
                result.ErrorMessage = $"Error reading directory '{absolutePath}': {ex.Message}";
            }

            return result;
        }

        public string GetProcessingMessage(Dictionary<string, object> parameters)
        {
            if (parameters == null) return "Listing directory... ";

            var path = parameters.TryGetValue("directory_path", out var p) ? p?.ToString() : "";
            return $"Listing directory '{path}'... ";
        }

        public string GetCompletionMessage(object result)
        {
            if (result is DirectoryContentsResponse dirResult)
                return dirResult.Success
                    ? $"Listed {dirResult.Entries.Count} {Pluralizer.Pluralize(dirResult.Entries.Count, "entry", "entries")}."
                    : $"Listing directory failed: {dirResult.ErrorMessage}";
            return "Directory listing finished.";
        }

        private (string directoryPath, string error) ExtractAndValidateParameters(Dictionary<string, object> parameters)
        {
            if (parameters == null)
                return (null, "Parameters are required.");

            if (!parameters.TryGetValue("directory_path", out object pathObj) || pathObj == null)
                return (null, "directory_path parameter is required and must be a string.");

            string typeError = ToolPathResolver.ValidateScalarValue(pathObj, "directory_path");
            if (typeError != null)
                return (null, typeError);

            if (pathObj is JValue scalar)
                pathObj = scalar.Value;

            var directoryPath = (string)pathObj;

            if (string.IsNullOrWhiteSpace(directoryPath))
                directoryPath = ".";

            return (directoryPath, null);
        }

        private static DirectoryContentsResponse Error(string message, string directoryPath = "")
        {
            return new DirectoryContentsResponse
            {
                Success = false,
                ErrorMessage = message,
                DirectoryPath = directoryPath,
                Entries = new List<DirectoryEntry>(),
                HasMoreResults = false
            };
        }

        public class DirectoryEntry
        {
            [JsonProperty("name")]
            public string Name { get; set; }

            [JsonProperty("path")]
            public string Path { get; set; }

            [JsonProperty("type")]
            public string Type { get; set; }
        }

        public class DirectoryContentsResponse
        {
            [JsonProperty("directory")]
            public string DirectoryPath { get; set; }

            [JsonProperty("entries")]
            public List<DirectoryEntry> Entries { get; set; }

            [JsonProperty("has_more_results")]
            public bool HasMoreResults { get; set; }

            [JsonProperty("success")]
            public bool Success { get; set; }

            /// <summary>Set when the path was replaced by the only matching folder of the solution.</summary>
            [JsonProperty("warning", NullValueHandling = NullValueHandling.Ignore)]
            public string Warning { get; set; }

            [JsonProperty("error_message", NullValueHandling = NullValueHandling.Ignore)]
            public string ErrorMessage { get; set; }
        }
    }
}
