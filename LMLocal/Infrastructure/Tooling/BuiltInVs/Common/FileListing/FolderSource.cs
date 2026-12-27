using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Persistence;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing
{
    /// <summary>Source of an opened folder: files, projects and folders come from the disk walk of the shared search scope resolver.</summary>
    internal sealed class FolderSource : IWorkspaceSource
    {
        /// <summary>Upper bound of the files one walk returns; beyond it the listing says it is truncated.</summary>
        internal const int MaxWalkedFiles = 20000;

        /// <summary>Upper bound of the top-level folders named in an overview.</summary>
        internal const int MaxListedFolders = 200;

        /// <summary>Project files whose folder counts as a project of the opened folder.</summary>
        private static readonly string[] ProjectFileExtensions = { ".csproj", ".vbproj", ".fsproj", ".vcxproj", ".jsproj", ".pyproj" };

        /// <summary>Python markers that make a folder a project, the same set build_solution accepts.</summary>
        private static readonly string[] PythonMarkerFiles = { "pyproject.toml", "setup.py", "setup.cfg", "requirements.txt", "pytest.ini", "tox.ini" };

        private const string PackageJsonFileName = "package.json";
        private const string JavaScriptLanguage = "JavaScript";
        private const string PythonLanguage = "Python";

        private readonly IFileSystem _fileSystem;
        private readonly IPathResolver _pathResolver;
        private readonly SearchScopeResolver _scopeResolver;

        public FolderSource(IFileSystem fileSystem, IPathResolver pathResolver)
        {
            _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
            _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
            _scopeResolver = new SearchScopeResolver(pathResolver, fileSystem);
        }

        public async Task<WorkspaceFileListing> GetFilesAsync(WorkspaceInfo workspace, bool includeProjects, CancellationToken cancellationToken)
        {
            string root = workspace?.RootDirectory;
            if (string.IsNullOrEmpty(root))
                return WorkspaceFileListing.Empty;

            var (files, isTruncated) = await LoadFilesAsync(root, cancellationToken).ConfigureAwait(false);
            return new WorkspaceFileListing(files, isTruncated);
        }

        public async Task<WorkspaceOverview> GetOverviewAsync(WorkspaceInfo workspace, int maxProjects, CancellationToken cancellationToken)
        {
            string root = workspace?.RootDirectory;
            if (string.IsNullOrEmpty(root))
                return WorkspaceOverview.Empty;

            var (files, filesTruncated) = await LoadFilesAsync(root, cancellationToken).ConfigureAwait(false);

            List<DetectedProject> detected = DetectProjects(root, files);
            var projectsByDirectory = new Dictionary<string, DetectedProject>(StringComparer.OrdinalIgnoreCase);
            foreach (DetectedProject project in detected)
            {
                if (!projectsByDirectory.ContainsKey(project.Directory))
                    projectsByDirectory[project.Directory] = project;
            }

            var fileCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (string file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();

                DetectedProject owner = FindOwnerProject(file, root, projectsByDirectory);
                if (owner == null)
                    continue;

                if (!SourceFileExtensions.IsSourceFile(Path.GetExtension(file), owner.Language))
                    continue;

                fileCounts.TryGetValue(owner.Directory, out int count);
                fileCounts[owner.Directory] = count + 1;
            }

            var projects = new List<WorkspaceProject>(detected.Count);
            foreach (DetectedProject project in detected.OrderBy(p => p.Directory, StringComparer.OrdinalIgnoreCase))
            {
                fileCounts.TryGetValue(project.Directory, out int fileCount);
                string projectPath = project.IsProjectFile
                    ? ToRelativePath(root, project.MarkerFile)
                    : ToRelativePath(root, project.Directory);
                projects.Add(new WorkspaceProject(
                    project.Name,
                    project.Language,
                    projectPath,
                    fileCount,
                    TestProjectDetector.IsTestProject(project.Name, false)));
            }

            bool hasMoreResults = filesTruncated;
            if (maxProjects > 0 && projects.Count > maxProjects)
            {
                projects.RemoveRange(maxProjects, projects.Count - maxProjects);
                hasMoreResults = true;
            }

            var (folders, foldersTruncated) = await ReadTopLevelFoldersAsync(root, cancellationToken).ConfigureAwait(false);
            hasMoreResults |= foldersTruncated;

            return new WorkspaceOverview(
                "folder",
                DirectoryPath.GetName(root),
                root,
                projects,
                folders,
                projects.Count,
                files.Count,
                hasMoreResults);
        }

        public async Task<IReadOnlyList<string>> FindProjectDirectoriesAsync(WorkspaceInfo workspace, string projectName, CancellationToken cancellationToken)
        {
            var directories = new List<string>();
            string root = workspace?.RootDirectory;
            string name = projectName?.Trim();
            if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(name))
                return directories;

            var (files, _) = await LoadFilesAsync(root, cancellationToken).ConfigureAwait(false);
            foreach (DetectedProject project in DetectProjects(root, files))
            {
                if (string.Equals(project.Name, name, StringComparison.OrdinalIgnoreCase)
                    || (project.IsProjectFile && string.Equals(Path.GetFileName(project.MarkerFile), name, StringComparison.OrdinalIgnoreCase)))
                {
                    directories.Add(project.Directory);
                }
            }

            return directories;
        }

        /// <summary>Walk of the whole folder; the walk itself skips generated folders, directory links and inaccessible subfolders.</summary>
        private async Task<(List<string> Files, bool IsTruncated)> LoadFilesAsync(string root, CancellationToken cancellationToken)
        {
            var (files, stopped) = await _scopeResolver
                .EnumerateFolderFilesLimitedAsync(new[] { root }, null, MaxWalkedFiles + 1, cancellationToken)
                .ConfigureAwait(false);

            bool isTruncated = stopped || files.Count > MaxWalkedFiles;
            if (files.Count > MaxWalkedFiles)
                files.RemoveRange(MaxWalkedFiles, files.Count - MaxWalkedFiles);

            return (files, isTruncated);
        }

        /// <summary>Top-level folders of the root; empty when the root cannot be listed.</summary>
        private async Task<(List<string> Folders, bool IsTruncated)> ReadTopLevelFoldersAsync(string root, CancellationToken cancellationToken)
        {
            var folders = new List<string>();
            bool isTruncated = false;

            try
            {
                List<FileSystemEntry> entries = await _fileSystem
                    .EnumerateDirectoryAsync(root, VsFileFilter.ExcludedDirectories, cancellationToken)
                    .ConfigureAwait(false);

                foreach (FileSystemEntry entry in entries
                    .Where(e => e.IsDirectory && !e.IsLink)
                    .OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
                {
                    if (folders.Count >= MaxListedFolders)
                    {
                        isTruncated = true;
                        break;
                    }

                    folders.Add(entry.Name);
                }
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                InternalLogger.Debug($"FolderSource: cannot list the folders of '{root}': {ex.Message}");
            }

            return (folders, isTruncated);
        }

        /// <summary>Project candidate of every directory that holds a project file, package.json or a Python marker; one project per directory.</summary>
        private static List<DetectedProject> DetectProjects(string root, IReadOnlyList<string> files)
        {
            var byDirectory = new Dictionary<string, DetectedProject>(StringComparer.OrdinalIgnoreCase);

            foreach (string file in files)
            {
                string fileName = Path.GetFileName(file);
                string directory = Path.GetDirectoryName(file);
                if (string.IsNullOrEmpty(directory))
                    continue;

                DetectedProject candidate = DetectProject(root, directory, fileName, file);
                if (candidate == null)
                    continue;

                if (!byDirectory.TryGetValue(directory, out DetectedProject existing)
                    || candidate.Precedence < existing.Precedence)
                {
                    byDirectory[directory] = candidate;
                }
            }

            return byDirectory.Values.ToList();
        }

        private static DetectedProject DetectProject(string root, string directory, string fileName, string markerFile)
        {
            string extension = Path.GetExtension(fileName);
            if (IsProjectFile(extension))
            {
                return new DetectedProject(
                    directory,
                    Path.GetFileNameWithoutExtension(fileName),
                    LanguageForProjectFile(extension),
                    markerFile,
                    isProjectFile: true,
                    precedence: 0);
            }

            if (string.Equals(fileName, PackageJsonFileName, StringComparison.OrdinalIgnoreCase))
            {
                return new DetectedProject(directory, DirectoryPath.GetName(directory), JavaScriptLanguage, markerFile, isProjectFile: false, precedence: 1);
            }

            if (IsPythonMarkerFile(fileName))
            {
                return new DetectedProject(directory, DirectoryPath.GetName(directory), PythonLanguage, markerFile, isProjectFile: false, precedence: 2);
            }

            return null;
        }

        private static bool IsProjectFile(string extension)
        {
            if (string.IsNullOrEmpty(extension))
                return false;

            foreach (string projectExtension in ProjectFileExtensions)
            {
                if (string.Equals(extension, projectExtension, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static string LanguageForProjectFile(string extension)
        {
            switch (extension.ToLowerInvariant())
            {
                case ".csproj": return "C#";
                case ".vbproj": return "VB.NET";
                case ".fsproj": return "F#";
                case ".vcxproj": return "C++";
                case ".jsproj": return JavaScriptLanguage;
                case ".pyproj": return PythonLanguage;
                default: return "Unknown";
            }
        }

        private static bool IsPythonMarkerFile(string fileName)
        {
            foreach (string marker in PythonMarkerFiles)
            {
                if (string.Equals(fileName, marker, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        /// <summary>The innermost project directory that contains the file, or null when the file belongs to no project.</summary>
        private static DetectedProject FindOwnerProject(string file, string root, Dictionary<string, DetectedProject> projectsByDirectory)
        {
            string rootNormalized = DirectoryPath.TrimTrailingSeparators(root);
            string directory = Path.GetDirectoryName(file);

            while (!string.IsNullOrEmpty(directory))
            {
                string normalized = DirectoryPath.TrimTrailingSeparators(directory);
                if (projectsByDirectory.TryGetValue(normalized, out DetectedProject project))
                    return project;

                if (string.Equals(normalized, rootNormalized, StringComparison.OrdinalIgnoreCase))
                    break;

                directory = Path.GetDirectoryName(normalized);
            }

            return null;
        }

        private string ToRelativePath(string root, string path)
        {
            return _pathResolver.TryGetRelativePath(path, root, out string relative) && !string.IsNullOrEmpty(relative)
                ? relative
                : path;
        }

        /// <summary>Project candidate found in a directory of the opened folder.</summary>
        private sealed class DetectedProject
        {
            public DetectedProject(string directory, string name, string language, string markerFile, bool isProjectFile, int precedence)
            {
                Directory = directory;
                Name = name;
                Language = language;
                MarkerFile = markerFile;
                IsProjectFile = isProjectFile;
                Precedence = precedence;
            }

            public string Directory { get; }
            public string Name { get; }
            public string Language { get; }
            public string MarkerFile { get; }
            public bool IsProjectFile { get; }

            /// <summary>Project file wins over package.json, which wins over a Python marker.</summary>
            public int Precedence { get; }
        }
    }
}
