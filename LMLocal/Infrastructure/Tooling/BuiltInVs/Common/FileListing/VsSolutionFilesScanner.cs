using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Persistence;
using static LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing.VsSolutionFilesScanner;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing
{
    internal interface IVsSolutionFilesScanner
    {
        Task<IList<string>> EnumerateSolutionFilesAsync(EnumerateSolutionFilesFilter filter, CancellationToken cancellationToken = default);

        /// <summary>Enumerates the solution files once for several filters and returns the list of each filter, in the order of <paramref name="filters"/>.</summary>
        Task<IList<IList<string>>> EnumerateSolutionFilesAsync(IReadOnlyList<EnumerateSolutionFilesFilter> filters, CancellationToken cancellationToken = default);
    }

    internal class VsSolutionFilesScanner : IVsSolutionFilesScanner
    {
        private readonly IVsDependencies _vsDependencies;
        private readonly IUiThreadGuard _uiThreadGuard;
        private readonly IPathResolver _pathResolver;
        private readonly ISolutionFileProvider _solutionFileProvider;
        private readonly IFileSystem _fileSystem;


        public VsSolutionFilesScanner(IVsDependencies vsDependencies, IUiThreadGuard uiThreadGuard, IPathResolver pathResolver, ISolutionFileProvider solutionFileProvider, IFileSystem fileSystem)
        {
            _vsDependencies = vsDependencies ?? throw new ArgumentNullException(nameof(vsDependencies));
            _uiThreadGuard = uiThreadGuard ?? throw new ArgumentNullException(nameof(uiThreadGuard));
            _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
            _solutionFileProvider = solutionFileProvider ?? throw new ArgumentNullException(nameof(solutionFileProvider));
            _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        }

        public async Task<IList<string>> EnumerateSolutionFilesAsync(EnumerateSolutionFilesFilter filter, CancellationToken cancellationToken = default)
        {
            if (filter == null)
                throw new ArgumentNullException(nameof(filter));

            var lists = await EnumerateSolutionFilesAsync(new[] { filter }, cancellationToken).ConfigureAwait(false);
            return lists[0];
        }

        public async Task<IList<IList<string>>> EnumerateSolutionFilesAsync(IReadOnlyList<EnumerateSolutionFilesFilter> filters, CancellationToken cancellationToken = default)
        {
            if (filters == null)
                throw new ArgumentNullException(nameof(filters));

            var lists = new List<IList<string>>(filters.Count);
            for (int i = 0; i < filters.Count; i++)
            {
                if (filters[i] == null)
                    throw new ArgumentNullException(nameof(filters));

                lists.Add(null);
            }

            if (filters.Count == 0)
                return lists;

            _uiThreadGuard.EnsureOnUIThread();

            var ivSolution = _vsDependencies.GetSolution() ?? throw new InvalidOperationException("No solution is currently open.");
            var normalizedSolutionDir = NormalizeDir(_vsDependencies.GetSolutionDirectory());

            // The hierarchy walk is the expensive part: it runs once per distinct IncludeProjects value, and one pass over that listing feeds every filter.
            var groups = new List<(bool IncludeProjects, List<(EnumerateSolutionFilesFilter Filter, int Index)> Items)>();
            for (int i = 0; i < filters.Count; i++)
            {
                int groupIndex = groups.FindIndex(group => group.IncludeProjects == filters[i].IncludeProjects);
                if (groupIndex < 0)
                {
                    groups.Add((filters[i].IncludeProjects, new List<(EnumerateSolutionFilesFilter, int)>()));
                    groupIndex = groups.Count - 1;
                }

                groups[groupIndex].Items.Add((filters[i], i));
            }

            // Every hierarchy walk happens here, before the first await moves the work off the UI thread.
            var listings = groups.Select(group => _solutionFileProvider.GetFiles(ivSolution, group.IncludeProjects).ToList()).ToList();

            var fileExists = new Dictionary<string, bool>(StringComparer.Ordinal);
            for (int g = 0; g < groups.Count; g++)
            {
                var filesList = listings[g];
                var prepared = groups[g].Items.Select(item => (Filter: Prepare(item.Filter, normalizedSolutionDir), item.Index)).ToList();

                await Task.Run(() =>
                {
                    int active = prepared.Count;

                    foreach (var file in filesList)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        string normalizedFilePath = NormalizeFilePath(file);
                        if (normalizedFilePath == null)
                            continue;

                        foreach (var item in prepared)
                        {
                            var state = item.Filter;
                            if (state.Limit > 0 && state.Yielded >= state.Limit)
                                continue;

                            if (!TryMatch(file, normalizedFilePath, state, normalizedSolutionDir))
                                continue;

                            // Only paths a tool can return reach the disk, and a path that several filters keep is checked once.
                            if (!fileExists.TryGetValue(normalizedFilePath, out bool exists))
                            {
                                exists = _fileSystem.FileExists(normalizedFilePath);
                                fileExists[normalizedFilePath] = exists;
                            }
                            if (!exists)
                                continue;

                            if (!state.Seen.Add(normalizedFilePath))
                                continue;

                            state.Result.Add(state.ReturnRelative ? ToOutputPath(normalizedFilePath, normalizedSolutionDir) : normalizedFilePath);
                            state.Yielded++;

                            if (state.Limit > 0 && state.Yielded >= state.Limit && --active == 0)
                                return;
                        }
                    }
                }, cancellationToken).ConfigureAwait(false);

                foreach (var item in prepared)
                    lists[item.Index] = item.Filter.Result;
            }

            return lists;
        }

        /// <summary>Prepares a filter once per listing instead of once per file.</summary>
        private static PreparedFilter Prepare(EnumerateSolutionFilesFilter filter, string normalizedSolutionDir)
        {
            return new PreparedFilter
            {
                Extensions = ParseExtensions(filter.ExtensionFilter),
                FileNamePattern = FileNamePattern.Create(filter.FileName),
                ProjectFilter = ProjectFilter.Create(filter.ProjectFilter, normalizedSolutionDir),
                Limit = filter.Limit,
                ReturnRelative = filter.ReturnRelative
            };
        }

        /// <summary>The path to report: solution-relative when the resolver can make one, the normalized path otherwise.</summary>
        private string ToOutputPath(string normalizedFilePath, string normalizedSolutionDir)
        {
            if (string.IsNullOrEmpty(normalizedSolutionDir))
                return normalizedFilePath;

            return _pathResolver.TryGetRelativeNormalizedPath(normalizedFilePath, normalizedSolutionDir.TrimEnd(Path.DirectorySeparatorChar), out var relative)
                ? relative
                : normalizedFilePath;
        }

        /// <summary>Normalizes a reported path for matching; null when the value is not a file path.</summary>
        private static string NormalizeFilePath(string file)
        {
            try
            {
                return Path.IsPathRooted(file)
                    ? file.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar)
                    : Path.GetFullPath(file).Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
            }
            // Project systems may report a URL or a moniker instead of a file path; skip it rather than fail the whole listing.
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                InternalLogger.Debug($"EnumerateSolutionFiles: skipping '{file}', not a file path ({ex.GetType().Name}).");
                return null;
            }
        }

        /// <summary>Matches a normalized path against one filter; a path the filter cannot handle is skipped for that filter, as before the listing was shared.</summary>
        private static bool TryMatch(string file, string normalizedFilePath, PreparedFilter filter, string normalizedSolutionDir)
        {
            try
            {
                return IsMatch(normalizedFilePath, filter.Extensions, filter.FileNamePattern, filter.ProjectFilter, normalizedSolutionDir);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                InternalLogger.Debug($"EnumerateSolutionFiles: skipping '{file}', not a file path ({ex.GetType().Name}).");
                return false;
            }
        }

        /// <summary>One filter of a listing with everything that is prepared once for it and its accumulated result.</summary>
        private sealed class PreparedFilter
        {
            public HashSet<string> Extensions { get; set; }
            public FileNamePattern FileNamePattern { get; set; }
            public ProjectFilter ProjectFilter { get; set; }
            public HashSet<string> Seen { get; } = new HashSet<string>(StringComparer.Ordinal);
            public List<string> Result { get; } = new List<string>();
            public int Limit { get; set; }
            public bool ReturnRelative { get; set; }
            public int Yielded { get; set; }
        }

        private static string NormalizeDir(string path)
        {
            string normalizedSolutionDir = null;
            if (!string.IsNullOrEmpty(path))
            {
                normalizedSolutionDir = Path.GetFullPath(path);
                normalizedSolutionDir = normalizedSolutionDir.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
                if (!normalizedSolutionDir.EndsWith(Path.DirectorySeparatorChar.ToString()))
                    normalizedSolutionDir += Path.DirectorySeparatorChar;
            }
            return normalizedSolutionDir;
        }

        private static bool IsMatch(string normalizedFilePath, HashSet<string> extensions, FileNamePattern fileNamePattern, ProjectFilter projectFilter, string normalizedSolutionDir)
        {
            if (string.IsNullOrEmpty(normalizedFilePath))
                return false;

            if (VsFileFilter.ShouldExcludePath(normalizedFilePath))
                return false;

            string fname = Path.GetFileName(normalizedFilePath);

            if (extensions != null && extensions.Count > 0)
            {
                var ext = Path.GetExtension(normalizedFilePath);
                if (!extensions.Contains(ext))
                    return false;
            }
            else
            {
                if (VsFileFilter.IsExcludedFile(fname))
                    return false;
            }

            if (fileNamePattern != null && !fileNamePattern.Matches(normalizedFilePath, fname))
                return false;

            if (projectFilter != null && !string.IsNullOrEmpty(normalizedSolutionDir))
            {
                if (!normalizedFilePath.StartsWith(normalizedSolutionDir, StringComparison.OrdinalIgnoreCase))
                    return false;

                if (!projectFilter.Matches(normalizedFilePath, normalizedSolutionDir.Length))
                    return false;
            }

            return true;
        }

        /// <summary>
        /// Applies a tool's cap to a list enumerated with <c>Limit = limit + 1</c> or to an already ordered result list, keeping the first <paramref name="limit"/> items.
        /// </summary>
        internal static bool TrimToLimit<T>(List<T> items, int limit)
        {
            if (items == null || limit <= 0 || items.Count <= limit)
                return false;

            items.RemoveRange(limit, items.Count - limit);
            return true;
        }

        /// <summary>
        /// Matches a solution-relative path against a project_filter value.
        /// </summary>
        internal static bool MatchesProjectFilter(string relativePath, string projectFilter, string normalizedSolutionDir = null)
        {
            if (string.IsNullOrEmpty(projectFilter))
                return true;
            if (string.IsNullOrEmpty(relativePath))
                return false;

            return ProjectFilter.Create(projectFilter, normalizedSolutionDir).Matches(relativePath, 0);
        }

        private static string NormalizeSeparators(string value)
        {
            if (string.IsNullOrEmpty(value))
                return value;

            var sb = new System.Text.StringBuilder(value.Length);
            bool previousWasSeparator = false;
            foreach (char c in value)
            {
                bool isSeparator = c == '\\' || c == '/';
                if (isSeparator)
                {
                    if (!previousWasSeparator)
                        sb.Append('\\');
                }
                else
                {
                    sb.Append(c);
                }
                previousWasSeparator = isSeparator;
            }
            return sb.ToString();
        }

        private static bool IsSeparator(char c) => c == '\\' || c == '/';

        /// <summary>Matches a file against a file_name pattern; folders before the last '/' or '\' must be the folders right above the file.</summary>
        internal static bool MatchesNamePattern(string normalizedFilePath, string pattern)
        {
            if (string.IsNullOrEmpty(pattern))
                return true;

            return FileNamePattern.Create(pattern).Matches(normalizedFilePath, Path.GetFileName(normalizedFilePath));
        }

        /// <summary>Splits a file_name pattern into its folders and the name part after the last '/' or '\'; false when it has no separator.</summary>
        internal static bool TrySplitFolderPattern(string pattern, out string[] folders, out string namePart)
        {
            folders = new string[0];
            namePart = pattern;
            if (string.IsNullOrEmpty(pattern) || (pattern.IndexOf('/') < 0 && pattern.IndexOf('\\') < 0))
                return false;

            string normalized = NormalizeSeparators(pattern.Trim());
            int last = normalized.LastIndexOf('\\');
            namePart = normalized.Substring(last + 1);
            folders = normalized.Substring(0, last)
                .Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(segment => segment != ".")
                .ToArray();
            return true;
        }

        internal static HashSet<string> ParseExtensions(string extensionFilter)
        {
            if (string.IsNullOrWhiteSpace(extensionFilter))
                return null;

            var parts = extensionFilter.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in parts)
            {
                var p = part.Trim();
                if (string.IsNullOrEmpty(p)) continue;

                if (p == "*" || p == "*.*" || p == ".*") return null;
                if (p.StartsWith("*.")) p = p.Substring(1);

                if (!p.StartsWith(".")) p = "." + p;
                set.Add(p);
            }
            return set.Count == 0 ? null : set;
        }

        /// <summary>
        /// A file_name pattern prepared once per listing: the folders right above the file and the name part with its '*' wildcards.
        /// </summary>
        internal sealed class FileNamePattern
        {
            private readonly bool _hasFolders;
            private readonly string[] _folders;
            private readonly string _namePart;
            private readonly bool _anyName;
            private readonly bool _containsOnly;
            private readonly string[] _parts;
            private readonly bool _requirePrefix;
            private readonly bool _requireSuffix;

            private FileNamePattern(bool hasFolders, string[] folders, string namePart)
            {
                _hasFolders = hasFolders;
                _folders = folders;
                _namePart = namePart ?? string.Empty;

                if (_namePart.Length == 0 || _namePart == "*")
                {
                    _anyName = true;
                    return;
                }

                if (_namePart.IndexOf('*') < 0)
                {
                    _containsOnly = true;
                    return;
                }

                _parts = _namePart.Split(new[] { '*' }, StringSplitOptions.RemoveEmptyEntries);
                if (_parts.Length == 0)
                {
                    _anyName = true;
                    return;
                }

                _requirePrefix = !_namePart.StartsWith("*");
                _requireSuffix = !_namePart.EndsWith("*");
            }

            /// <summary>
            /// Parses a pattern; null when the filter is empty, which matches every file.
            /// </summary>
            public static FileNamePattern Create(string pattern)
            {
                if (string.IsNullOrEmpty(pattern))
                    return null;

                if (!TrySplitFolderPattern(pattern, out string[] folders, out string namePart))
                    return new FileNamePattern(false, new string[0], pattern);

                return new FileNamePattern(true, folders, namePart);
            }

            public bool Matches(string normalizedFilePath, string fileName)
            {
                if (!MatchesFileName(fileName))
                    return false;

                return !_hasFolders || MatchesFolders(Path.GetDirectoryName(normalizedFilePath));
            }

            private bool MatchesFileName(string fileName)
            {
                if (_anyName)
                    return true;

                if (_containsOnly)
                    return fileName.IndexOf(_namePart, StringComparison.OrdinalIgnoreCase) >= 0;

                if (_requirePrefix && !fileName.StartsWith(_parts[0], StringComparison.OrdinalIgnoreCase))
                    return false;

                if (_requireSuffix && !fileName.EndsWith(_parts[_parts.Length - 1], StringComparison.OrdinalIgnoreCase))
                    return false;

                int currentIndex = 0;
                for (int i = 0; i < _parts.Length; i++)
                {
                    int foundIndex = fileName.IndexOf(_parts[i], currentIndex, StringComparison.OrdinalIgnoreCase);
                    if (foundIndex < 0)
                        return false;
                    currentIndex = foundIndex + _parts[i].Length;
                }

                return true;
            }

            /// <summary>
            /// Compares the folders from the end of the directory path by index, so that no component array is built per file.
            /// </summary>
            private bool MatchesFolders(string directoryPath)
            {
                string directory = directoryPath ?? string.Empty;
                int index = directory.Length;

                for (int i = _folders.Length - 1; i >= 0; i--)
                {
                    while (index > 0 && IsSeparator(directory[index - 1]))
                        index--;

                    int end = index;
                    while (index > 0 && !IsSeparator(directory[index - 1]))
                        index--;

                    int length = end - index;
                    if (length != _folders[i].Length)
                        return false;
                    if (string.Compare(directory, index, _folders[i], 0, length, StringComparison.OrdinalIgnoreCase) != 0)
                        return false;
                }

                return true;
            }
        }

        /// <summary>
        /// A project_filter value prepared once per listing: the normalized filter text, its segments and whether it names a path.
        /// </summary>
        internal sealed class ProjectFilter
        {
            private readonly string _text;
            private readonly bool _isPath;
            private readonly string[] _segments;

            private ProjectFilter(string text, bool isPath, string[] segments)
            {
                _text = text ?? string.Empty;
                _isPath = isPath;
                _segments = segments;
            }

            /// <summary>
            /// Parses a project_filter value; null when the filter is empty, which matches every file.
            /// </summary>
            public static ProjectFilter Create(string projectFilter, string normalizedSolutionDir)
            {
                if (string.IsNullOrEmpty(projectFilter))
                    return null;

                string filter = NormalizeSeparators(projectFilter.Trim());

                if (!string.IsNullOrEmpty(normalizedSolutionDir))
                {
                    string solutionDir = NormalizeSeparators(normalizedSolutionDir).TrimEnd('\\') + "\\";
                    if (filter.StartsWith(solutionDir, StringComparison.OrdinalIgnoreCase))
                        filter = "\\" + filter.Substring(solutionDir.Length);
                }

                bool isPath = filter.IndexOf('\\') >= 0;
                string[] segments = isPath
                    ? filter.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries)
                    : new string[0];

                return new ProjectFilter(filter, isPath, segments);
            }

            /// <summary>
            /// Matches the path, starting at <paramref name="start"/> (the solution-relative part), against the filter.
            /// </summary>
            public bool Matches(string path, int start)
            {
                if (path == null || start >= path.Length)
                    return _text.Length == 0;

                if (!_isPath)
                    return _text.Length == 0 || ContainsInAnyComponent(path, start, _text);

                if (_segments.Length == 0)
                    return true;

                int index = start;
                while (TryReadComponent(path, ref index, out int componentStart, out int componentLength))
                {
                    if (ComponentEquals(path, componentStart, componentLength, _segments[0]) && MatchesFollowingComponents(path, index))
                        return true;
                }

                return false;
            }

            private bool MatchesFollowingComponents(string path, int index)
            {
                for (int i = 1; i < _segments.Length; i++)
                {
                    if (!TryReadComponent(path, ref index, out int start, out int length))
                        return false;
                    if (!ComponentEquals(path, start, length, _segments[i]))
                        return false;
                }

                return true;
            }

            private static bool ContainsInAnyComponent(string path, int index, string value)
            {
                while (TryReadComponent(path, ref index, out int start, out int length))
                {
                    if (path.IndexOf(value, start, length, StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }

                return false;
            }

            /// <summary>
            /// Reads the next non-empty component and leaves <paramref name="index"/> after it.
            /// </summary>
            private static bool TryReadComponent(string path, ref int index, out int start, out int length)
            {
                while (index < path.Length && IsSeparator(path[index]))
                    index++;

                start = index;
                while (index < path.Length && !IsSeparator(path[index]))
                    index++;

                length = index - start;
                return length > 0;
            }

            private static bool ComponentEquals(string path, int start, int length, string segment)
            {
                return length == segment.Length
                    && string.Compare(path, start, segment, 0, length, StringComparison.OrdinalIgnoreCase) == 0;
            }
        }

        internal class EnumerateSolutionFilesFilter
        {
            public string ExtensionFilter { get; set; }
            public int Limit { get; set; } = 200;
            public string FileName { get; set; }
            public bool ReturnRelative { get; set; } = true;
            public string ProjectFilter { get; set; }
            public bool IncludeProjects { get; set; } = false;
        }
    }
}
