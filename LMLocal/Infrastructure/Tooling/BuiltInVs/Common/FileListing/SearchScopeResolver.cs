using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Persistence;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing
{
    /// <summary>
    /// What a <c>path</c> value of a search tool resolved to.
    /// </summary>
    internal enum SearchScopeKind
    {
        /// <summary>Only files: each one is read directly, nothing is enumerated.</summary>
        File,

        /// <summary>At least one folder: the files under it are enumerated on disk.</summary>
        Folder
    }

    /// <summary>
    /// A resolved search scope: the files to read and the folders to enumerate, all inside the solution directory.
    /// </summary>
    internal sealed class SearchScope
    {
        /// <summary>Absolute paths of the files named in the scope.</summary>
        public IReadOnlyList<string> Files { get; private set; } = new string[0];

        /// <summary>Absolute folder paths without a trailing separator.</summary>
        public IReadOnlyList<string> Directories { get; private set; } = new string[0];

        /// <summary><see cref="SearchScopeKind.File"/> only when the scope holds files and no folder.</summary>
        public SearchScopeKind Kind => Directories.Count == 0 ? SearchScopeKind.File : SearchScopeKind.Folder;

        /// <summary>The single file of a file-only scope; null when there are none or several.</summary>
        public string FilePath => Files.Count == 1 ? Files[0] : null;

        /// <summary>Stable identity of the scope, for cache keys: both lists, sorted and case-insensitive.</summary>
        public string Key { get; private set; }

        /// <summary>Set when the scope is not what the caller wrote (a wrong path replaced by the only match); null otherwise.</summary>
        public string Note { get; set; }

        public static SearchScope ForFile(string absolutePath)
        {
            return Create(new[] { absolutePath }, new string[0]);
        }

        public static SearchScope ForFolders(IReadOnlyList<string> absoluteDirectories)
        {
            return Create(new string[0], absoluteDirectories);
        }

        public static SearchScope Create(IReadOnlyList<string> absoluteFiles, IReadOnlyList<string> absoluteDirectories)
        {
            var files = Distinct(absoluteFiles);
            var directories = Distinct(absoluteDirectories);
            return new SearchScope
            {
                Files = files,
                Directories = directories,
                Key = "files:" + string.Join("|", files.Select(f => f.ToLowerInvariant()))
                    + ";dirs:" + string.Join("|", directories.Select(d => d.ToLowerInvariant()))
            };
        }

        /// <summary>Distinct paths in one fixed order, so scopes with the same key scan the same files in the same order.</summary>
        private static IReadOnlyList<string> Distinct(IReadOnlyList<string> values)
        {
            if (values == null || values.Count == 0)
                return new string[0];

            return values
                .Where(v => !string.IsNullOrEmpty(v))
                .GroupBy(v => v, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderBy(v => v.ToLowerInvariant(), StringComparer.Ordinal)
                .ToList();
        }
    }

    /// <summary>
    /// Walks the solution for <see cref="ToolPathResolver"/>: lookups by file name and by folder tail, files of a folder scope, and the texts for a missing scope.
    /// </summary>
    internal sealed class SearchScopeResolver
    {
        /// <summary>Upper bound for the solution walk that looks up a missing file or folder by name.</summary>
        internal const int NameLookupTimeoutMs = 10000;

        /// <summary>Files or folders with the same name listed in the error when the path is wrong.</summary>
        internal const int MaxNameCandidates = 10;

        private readonly IPathResolver _pathResolver;
        private readonly IFileSystem _fileSystem;

        public SearchScopeResolver(IPathResolver pathResolver, IFileSystem fileSystem)
        {
            _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
            _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        }

        /// <summary>
        /// Tool-response text for a path replaced by the only file of that name in the solution: the model must cite the real path.
        /// </summary>
        internal static string BuildReplacedPathNote(string requestedPath, string relativePath)
        {
            return $"Path '{requestedPath}' does not exist; used '{relativePath}', the only file with that name in the workspace. Cite this path.";
        }

        /// <summary>
        /// Tool-response text for a path replaced by the only folder whose path ends with it: the model must cite the real path.
        /// </summary>
        internal static string BuildReplacedFolderNote(string requestedPath, string relativePath)
        {
            return $"Path '{requestedPath}' does not exist; used '{relativePath}', the only folder whose path ends with it in the workspace. Cite this path.";
        }

        /// <summary>
        /// Error for a scope path that resolved to nothing: names the files of that name, else the folders ending with it, else says what a path is.
        /// </summary>
        internal static string BuildNotFoundError(
            string parameterName, string path, string fileName, IReadOnlyList<string> fileCandidates, IReadOnlyList<string> folderCandidates)
        {
            string missing = $"Path not found: '{path}'.";

            if (fileName != null && fileCandidates.Count == 1)
                return $"{missing} The file '{fileName}' exists at '{fileCandidates[0]}': call again with that path.";

            if (fileName != null && fileCandidates.Count > 1)
                return $"{missing} Files named '{fileName}' exist at: {JoinCandidates(fileCandidates)}. Call again with the right one.";

            if (folderCandidates.Count == 1)
                return $"{missing} The folder exists at '{folderCandidates[0]}': call again with that path.";

            if (folderCandidates.Count > 1)
                return $"{missing} Folders whose path ends with it exist at: {JoinCandidates(folderCandidates)}. Call again with the right one.";

            if (fileName != null)
                return $"File not found: '{path}'. No file named '{fileName}' exists anywhere in the workspace.";

            return $"{missing} {parameterName} must be an existing file or folder inside the workspace root, or a project name. A bare file name is not a path: pass its path relative to the workspace root.";
        }

        /// <summary>Quoted candidates for an error text, at most <see cref="MaxNameCandidates"/>, then how many more there are.</summary>
        internal static string JoinCandidates(IReadOnlyList<string> candidates)
        {
            var shown = candidates.Take(MaxNameCandidates).Select(c => "'" + c + "'");
            string more = candidates.Count > MaxNameCandidates ? $" and {candidates.Count - MaxNameCandidates} more" : string.Empty;
            return string.Join(", ", shown) + more;
        }

        /// <summary>
        /// Looks a file up by its name anywhere in the solution: a wrong folder is the usual reason a path does not exist.
        /// </summary>
        public async Task<(string FileName, IReadOnlyList<string> Candidates)> FindFilesByNameAsync(
            string path, string solutionDir, CancellationToken cancellationToken = default)
        {
            var none = ((string)null, (IReadOnlyList<string>)new string[0]);
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrEmpty(solutionDir))
                return none;

            string trimmed = ToolPathResolver.Normalize(path);
            string link = FileLinkResolver.NormalizeLink(trimmed);
            string fileName = link == null ? null : Path.GetFileName(link);
            if (string.IsNullOrEmpty(fileName) || string.IsNullOrEmpty(Path.GetExtension(fileName)))
                return none;

            List<string> files;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeout.CancelAfter(NameLookupTimeoutMs);
                try
                {
                    files = await EnumerateFolderFilesAsync(new[] { solutionDir }, Path.GetExtension(fileName), 0, timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    return none;
                }
            }

            string baseDir = DirectoryPath.TrimTrailingSeparators(solutionDir);
            var candidates = files
                .Where(f => string.Equals(Path.GetFileName(f), fileName, StringComparison.OrdinalIgnoreCase))
                .Select(f => _pathResolver.TryGetRelativeNormalizedPath(f, baseDir, out string relative) ? relative : null)
                .Where(r => !string.IsNullOrEmpty(r))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(r => r.Length)
                .ThenBy(r => r, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return (fileName, candidates);
        }

        /// <summary>
        /// Looks a folder up by the tail of its solution-relative path: a folder without its first project folder is the usual reason a path does not exist.
        /// </summary>
        public async Task<(string Tail, IReadOnlyList<string> Candidates)> FindFoldersByTailAsync(
            string path, string solutionDir, CancellationToken cancellationToken = default)
        {
            IReadOnlyList<string> empty = new string[0];
            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrEmpty(solutionDir))
                return (null, empty);

            string tail = NormalizeTail(ToolPathResolver.Normalize(path));
            if (tail.Length == 0)
                return (null, empty);

            List<string> folders;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeout.CancelAfter(NameLookupTimeoutMs);
                try
                {
                    folders = await EnumerateSolutionFoldersAsync(solutionDir, timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    return (null, empty);
                }
            }

            string suffix = "/" + tail;
            var candidates = folders
                .Where(f =>
                {
                    string normalized = f.Replace('\\', '/');
                    return string.Equals(normalized, tail, StringComparison.OrdinalIgnoreCase)
                        || normalized.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
                })
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(f => f.Length)
                .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();

            return (tail, candidates);
        }

        /// <summary>
        /// Solution-relative paths of every folder under <paramref name="solutionDir"/>, with <c>/</c> separators, generated and dependency folders skipped.
        /// </summary>
        public async Task<List<string>> EnumerateSolutionFoldersAsync(string solutionDir, CancellationToken cancellationToken = default)
        {
            var result = new List<string>();
            if (string.IsNullOrEmpty(solutionDir) || !_fileSystem.DirectoryExists(solutionDir))
                return result;

            string baseDir = DirectoryPath.TrimTrailingSeparators(solutionDir);
            var pending = new Stack<string>();
            pending.Push(baseDir);

            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string current = pending.Pop();

                List<LMLocal.Infrastructure.Persistence.FileSystemEntry> entries;
                try
                {
                    entries = await _fileSystem.EnumerateDirectoryAsync(current, VsFileFilter.ExcludedDirectories, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    continue;
                }

                foreach (var entry in entries.Where(e => e.IsDirectory && !e.IsLink))
                {
                    if (_pathResolver.TryGetRelativeNormalizedPath(entry.FullPath, baseDir, out string relative) && !string.IsNullOrEmpty(relative))
                        result.Add(relative);
                    pending.Push(entry.FullPath);
                }
            }

            return result;
        }

        /// <summary>
        /// Enumerates the files under <paramref name="directories"/> recursively, skipping generated/dependency folders and binary/media files
        /// (<see cref="VsFileFilter"/>).
        /// </summary>
        public async Task<List<string>> EnumerateFolderFilesAsync(
            IEnumerable<string> directories, string extensionFilter, int limit, CancellationToken cancellationToken = default)
        {
            var (files, _) = await EnumerateFolderFilesLimitedAsync(directories, extensionFilter, limit, cancellationToken).ConfigureAwait(false);
            return files;
        }

        /// <summary>
        /// Enumerates the files under <paramref name="directories"/> recursively like <see cref="EnumerateFolderFilesAsync"/> and says whether the walk stopped at <paramref name="limit"/>.
        /// </summary>
        public async Task<(List<string> Files, bool IsTruncated)> EnumerateFolderFilesLimitedAsync(
            IEnumerable<string> directories, string extensionFilter, int limit, CancellationToken cancellationToken = default)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var extensions = VsSolutionFilesScanner.ParseExtensions(extensionFilter);
            bool isTruncated = false;

            foreach (var directory in directories ?? Enumerable.Empty<string>())
            {
                if (limit > 0 && result.Count >= limit)
                {
                    isTruncated = true;
                    break;
                }

                if (await WalkAsync(directory, extensions, limit, result, seen, cancellationToken).ConfigureAwait(false))
                {
                    isTruncated = true;
                    break;
                }
            }

            return (result, isTruncated);
        }

        /// <summary>Walks one folder; true when the file limit stopped the walk before the folder was exhausted. A folder that cannot be read is skipped, so one locked subfolder does not end the walk.</summary>
        private async Task<bool> WalkAsync(
            string directory, HashSet<string> extensions, int limit, List<string> result, HashSet<string> seen, CancellationToken cancellationToken)
        {
            var pending = new Stack<string>();
            pending.Push(directory);

            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string current = pending.Pop();

                List<LMLocal.Infrastructure.Persistence.FileSystemEntry> entries;
                try
                {
                    entries = await _fileSystem.EnumerateDirectoryAsync(current, VsFileFilter.ExcludedDirectories, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (UnauthorizedAccessException ex)
                {
                    InternalLogger.Debug($"SearchScopeResolver: skipping folder '{current}': {ex.Message}");
                    continue;
                }

                foreach (var entry in entries.Where(e => !e.IsDirectory))
                {
                    if (!IsIncluded(entry.FullPath, entry.Name, extensions))
                        continue;

                    if (seen.Add(entry.FullPath))
                    {
                        result.Add(entry.FullPath);
                        if (limit > 0 && result.Count >= limit)
                            return true;
                    }
                }

                var subdirectories = entries.Where(e => e.IsDirectory && !e.IsLink).ToList();
                for (int i = subdirectories.Count - 1; i >= 0; i--)
                    pending.Push(subdirectories[i].FullPath);
            }

            return false;
        }

        private static bool IsIncluded(string fullPath, string fileName, HashSet<string> extensions)
        {
            if (extensions != null)
                return extensions.Contains(Path.GetExtension(fullPath));

            return !VsFileFilter.IsExcludedFile(fileName);
        }

        private static string NormalizeTail(string value)
        {
            if (string.IsNullOrEmpty(value))
                return string.Empty;

            string tail = value.Replace('\\', '/').Trim().TrimStart('/');
            while (tail.StartsWith("./", StringComparison.Ordinal) || tail.StartsWith("../", StringComparison.Ordinal))
                tail = tail.Substring(tail.IndexOf('/') + 1).TrimStart('/');

            tail = tail.TrimEnd('/');
            return tail == "." || tail == ".." ? string.Empty : tail;
        }
    }
}
