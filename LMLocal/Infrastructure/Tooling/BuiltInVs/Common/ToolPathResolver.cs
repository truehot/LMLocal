using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Parameters;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common
{
    /// <summary>
    /// What a path parameter of a built-in tool accepts.
    /// </summary>
    internal enum ToolPathKind
    {
        /// <summary>An existing file.</summary>
        File,

        /// <summary>An existing folder.</summary>
        Folder,

        /// <summary>An existing project file.</summary>
        Project,

        /// <summary>A file, a folder, an exact project name, or a file with a <c>file:line</c> suffix.</summary>
        Scope,

        /// <summary>Several scopes: an array, or one string separated by commas, semicolons or <c>OR</c>.</summary>
        ScopeList,

        /// <summary>Any path inside the solution directory; existence is not checked (a new file, a deleted file).</summary>
        Target
    }

    /// <summary>
    /// Outcome of resolving one path parameter: an absolute path, a search scope, a replacement note, or the error text for the model.
    /// </summary>
    internal sealed class ToolPathResult
    {
        /// <summary>Absolute path of the file or folder; null for a scope built from several places.</summary>
        public string AbsolutePath { get; set; }

        /// <summary>Solution-relative form of <see cref="AbsolutePath"/>; null when it cannot be made relative.</summary>
        public string RelativePath { get; set; }

        /// <summary>Set when the path was replaced by the only match; the model must cite the real path.</summary>
        public string Note { get; set; }

        /// <summary>Error text for the model; null when the path resolved.</summary>
        public string Error { get; set; }

        /// <summary>Scope of a <see cref="ToolPathKind.Scope"/> or <see cref="ToolPathKind.ScopeList"/> path.</summary>
        public SearchScope Scope { get; set; }

        /// <summary>Line of a <c>file:line</c> scope; null when the value had no line.</summary>
        public int? Line { get; set; }

        /// <summary>True when the value resolved to an existing folder.</summary>
        public bool IsFolder { get; set; }

        public bool Success => Error == null;

        public static ToolPathResult Failed(string error)
        {
            return new ToolPathResult { Error = error };
        }
    }

    /// <summary>
    /// One step that turns every path parameter of a built-in tool into an absolute path: type check, normalization,
    /// solution boundary, existence, single-match replacement and the error texts.
    /// </summary>
    internal interface IToolPathResolver
    {
        Task<ToolPathResult> ResolveAsync(
            object value,
            string parameterName,
            ToolPathKind kind,
            bool allowReplacement,
            string solutionDir,
            CancellationToken cancellationToken = default,
            Func<string, Task<IReadOnlyList<string>>> findProjectDirectoriesAsync = null);
    }

    /// <summary>
    /// Default <see cref="IToolPathResolver"/>: resolves against the solution directory and explains a miss through <see cref="IMissingFileHint"/>.
    /// </summary>
    internal sealed class ToolPathResolver : IToolPathResolver
    {
        /// <summary>File name with a trailing <c>:line</c> or <c>:line-endline</c> range, allowed in a scope.</summary>
        private static readonly Regex FileLineRegex = new Regex(@"^(?<path>..+):(?<line>[0-9]+)(?:-[0-9]+)?$", RegexOptions.CultureInvariant);

        private static readonly IPathResolver StaticPathResolver = new PathResolver();

        private readonly IPathResolver _pathResolver;
        private readonly IFileSystem _fileSystem;
        private readonly IMissingFileHint _missingFileHint;
        private readonly SearchScopeResolver _scopeLookup;

        public ToolPathResolver(IPathResolver pathResolver, IFileSystem fileSystem, IMissingFileHint missingFileHint = null, SearchScopeResolver scopeLookup = null)
        {
            _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
            _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
            _missingFileHint = missingFileHint ?? new MissingFileHint(pathResolver, fileSystem);
            _scopeLookup = scopeLookup ?? new SearchScopeResolver(pathResolver, fileSystem);
        }

        /// <summary>
        /// Trims spaces and strips one pair of surrounding quotes, then trims again; a quote inside the name stays.
        /// </summary>
        public static string Normalize(string raw)
        {
            if (raw == null)
                return null;

            return raw.Trim().Trim('"', '\'').Trim();
        }

        /// <summary>
        /// Identity of a path for repeat detection and cache keys: the absolute path without normalization noise, case-insensitive;
        /// a value that cannot be resolved keeps its normalized text.
        /// </summary>
        public static string Key(string raw, string solutionDir)
        {
            string normalized = Normalize(raw) ?? string.Empty;
            if (normalized.Length > 0 && !string.IsNullOrEmpty(solutionDir)
                && StaticPathResolver.TryResolveFilePath(normalized, solutionDir, out string absolute)
                && !string.IsNullOrEmpty(absolute))
                return absolute.ToLowerInvariant();

            return normalized.ToLowerInvariant();
        }

        /// <summary>
        /// Splits a value that may hold several paths: an array, an array serialized into a string, or one string separated by
        /// commas, semicolons, newlines or <c>OR</c>. Only a top-level string is split, and only when it is not an existing place
        /// as a whole; an array item is one path as written.
        /// </summary>
        public static IReadOnlyList<string> SplitList(object value, Func<string, bool> isExisting)
        {
            var result = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (value is JValue scalar)
                value = scalar.Value;

            if (value is string text)
            {
                string trimmed = text.Trim();
                if (trimmed.StartsWith("[", StringComparison.Ordinal) && TryParseJsonArray(trimmed, out JArray parsed))
                    AddItems(parsed, result, seen);
                else if (!LooksLikeList(trimmed) || IsExisting(isExisting, trimmed))
                    AddOne(trimmed, result, seen);
                else
                {
                    foreach (string part in SplitText(trimmed))
                        AddOne(part, result, seen);
                }
            }
            else if (value is IEnumerable items)
            {
                AddItems(items, result, seen);
            }
            else if (value != null)
            {
                AddOne(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture), result, seen);
            }

            return result;
        }

        private static void AddItems(IEnumerable items, List<string> result, HashSet<string> seen)
        {
            foreach (object item in items)
            {
                object element = item is JValue scalar ? scalar.Value : item;
                if (element != null)
                    AddOne(Convert.ToString(element, System.Globalization.CultureInfo.InvariantCulture), result, seen);
            }
        }

        /// <summary>A string that <see cref="SplitList"/> would cut into several paths; null otherwise.</summary>
        private static string SplittableText(object value)
        {
            if (value is JValue scalar)
                value = scalar.Value;

            if (!(value is string text))
                return null;

            string trimmed = text.Trim();
            if (trimmed.StartsWith("[", StringComparison.Ordinal) && TryParseJsonArray(trimmed, out _))
                return null;

            return LooksLikeList(trimmed) ? trimmed : null;
        }

        private static bool LooksLikeList(string text)
        {
            return text.IndexOfAny(new[] { ',', ';', '\n', '\r' }) >= 0
                || text.IndexOf(" OR ", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static IEnumerable<string> SplitText(string text)
        {
            string[] parts = Regex.Split(text, @"\s+OR\s+", RegexOptions.IgnoreCase);
            foreach (string part in parts)
            {
                foreach (string piece in part.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries))
                    yield return piece;
            }
        }

        private static void AddOne(string raw, List<string> result, HashSet<string> seen)
        {
            string path = Normalize(raw);
            if (string.IsNullOrEmpty(path))
                return;

            if (seen.Add(path))
                result.Add(path);
        }

        private static bool IsExisting(Func<string, bool> isExisting, string path)
        {
            if (isExisting == null)
                return false;

            try
            {
                return isExisting(Normalize(path));
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static bool TryParseJsonArray(string text, out JArray array)
        {
            try
            {
                array = ToolParameter.ParseJsonArray(text);
                return true;
            }
            catch (Exception)
            {
                array = null;
                return false;
            }
        }

        public async Task<ToolPathResult> ResolveAsync(
            object value,
            string parameterName,
            ToolPathKind kind,
            bool allowReplacement,
            string solutionDir,
            CancellationToken cancellationToken = default,
            Func<string, Task<IReadOnlyList<string>>> findProjectDirectoriesAsync = null)
        {
            if (kind == ToolPathKind.Scope || kind == ToolPathKind.ScopeList)
                return await ResolveScopeAsync(value, parameterName, kind == ToolPathKind.ScopeList, allowReplacement, solutionDir, cancellationToken, findProjectDirectoriesAsync).ConfigureAwait(false);

            string typeError = ReadScalar(value, parameterName, out string raw);
            if (typeError != null)
                return ToolPathResult.Failed(typeError);

            return await ResolveOneAsync(raw, parameterName, kind, allowReplacement, solutionDir, cancellationToken, null).ConfigureAwait(false);
        }

        /// <summary>
        /// Resolves one scalar path of the given kind; <paramref name="prefix"/> is prepended to the error of a list item.
        /// </summary>
        private async Task<ToolPathResult> ResolveOneAsync(
            string raw, string parameterName, ToolPathKind kind, bool allowReplacement, string solutionDir, CancellationToken cancellationToken, string prefix)
        {
            string normalized = Normalize(raw);
            if (string.IsNullOrEmpty(normalized))
                return ToolPathResult.Failed(prefix + $"Parameter '{parameterName}' is empty.");
            if (string.IsNullOrEmpty(solutionDir))
                return ToolPathResult.Failed(prefix + "The solution directory is unknown.");

            if (!_pathResolver.TryResolveFilePath(normalized, solutionDir, out string absolute) || string.IsNullOrEmpty(absolute))
                return ToolPathResult.Failed(prefix + BuildInvalidPathError(parameterName, normalized, "it cannot be turned into an absolute path"));

            if (kind != ToolPathKind.Folder)
            {
                try
                {
                    _fileSystem.ValidateFilePath(absolute);
                }
                catch (ArgumentException ex)
                {
                    return ToolPathResult.Failed(prefix + BuildInvalidPathError(parameterName, normalized, ex.Message.TrimEnd('.')));
                }
            }

            if (!_pathResolver.IsPathInsideDirectory(absolute, solutionDir))
                return ToolPathResult.Failed(prefix + BuildOutsideError(normalized, solutionDir, absolute));

            switch (kind)
            {
                case ToolPathKind.File:
                    if (_fileSystem.FileExists(absolute))
                        return Succeeded(absolute, solutionDir, ToolPathKind.File);

                    return await MissingFileAsync(normalized, solutionDir, allowReplacement, cancellationToken, prefix).ConfigureAwait(false);

                case ToolPathKind.Folder:
                    if (_fileSystem.FileExists(absolute))
                        return ToolPathResult.Failed(prefix + $"Folder not found: '{normalized}'. It is a file.");
                    if (_fileSystem.DirectoryExists(absolute))
                        return Succeeded(absolute.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), solutionDir, ToolPathKind.Folder);

                    return await MissingFolderAsync(normalized, solutionDir, allowReplacement, cancellationToken, prefix).ConfigureAwait(false);

                case ToolPathKind.Project:
                    if (_fileSystem.FileExists(absolute))
                        return Succeeded(absolute, solutionDir, ToolPathKind.Project);

                    return ToolPathResult.Failed(prefix + $"Project file not found: '{normalized}'.");

                default:
                    return Succeeded(absolute, solutionDir, ToolPathKind.Target);
            }
        }

        private async Task<ToolPathResult> ResolveScopeAsync(
            object value, string parameterName, bool allowList, bool allowReplacement, string solutionDir, CancellationToken cancellationToken,
            Func<string, Task<IReadOnlyList<string>>> findProjectDirectoriesAsync)
        {
            if (!allowList)
            {
                string typeError = ReadScalar(value, parameterName, out string raw);
                if (typeError != null)
                    return ToolPathResult.Failed(typeError);

                return await ResolveScopeItemAsync(raw, parameterName, allowReplacement, solutionDir, cancellationToken, findProjectDirectoriesAsync).ConfigureAwait(false);
            }

            string listError = ValidateListValue(value, parameterName);
            if (listError != null)
                return ToolPathResult.Failed(listError);

            IReadOnlyList<string> items = SplitList(value, item => IsExistingScope(item, solutionDir));

            // A string whose parts all exist is a list; otherwise it may be one project name with a separator, which wins over the parts.
            string whole = SplittableText(value);
            if (items.Count > 1 && whole != null && findProjectDirectoriesAsync != null && !string.IsNullOrEmpty(solutionDir)
                && items.Any(item => !IsExistingScope(item, solutionDir)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                IReadOnlyList<string> projects = await findProjectDirectoriesAsync(Normalize(whole)).ConfigureAwait(false);
                if (projects != null && projects.Count > 0)
                    items = new[] { Normalize(whole) };
            }

            if (items.Count == 0)
                return ToolPathResult.Failed($"Parameter '{parameterName}' is empty.");
            if (string.IsNullOrEmpty(solutionDir))
                return ToolPathResult.Failed("The solution directory is unknown.");

            var files = new List<string>();
            var directories = new List<string>();
            var notes = new List<string>();

            for (int i = 0; i < items.Count; i++)
            {
                var one = await ResolveScopeItemAsync(items[i], parameterName, allowReplacement, solutionDir, cancellationToken, findProjectDirectoriesAsync).ConfigureAwait(false);
                if (!one.Success)
                {
                    string prefix = items.Count > 1 ? $"Item {i + 1} of '{parameterName}': " : string.Empty;
                    return ToolPathResult.Failed(prefix + one.Error);
                }

                if (one.Scope != null)
                {
                    files.AddRange(one.Scope.Files);
                    directories.AddRange(one.Scope.Directories);
                }

                if (!string.IsNullOrEmpty(one.Note) && !notes.Contains(one.Note))
                    notes.Add(one.Note);
            }

            var scope = SearchScope.Create(Distinct(files), Distinct(directories));
            if (notes.Count > 0)
                scope.Note = string.Join(" ", notes);

            return new ToolPathResult { Scope = scope };
        }

        /// <summary>
        /// Resolves one scope: an existing file or folder (a file may carry ':line'), an exact project name, or the only file/folder of that name.
        /// </summary>
        private async Task<ToolPathResult> ResolveScopeItemAsync(
            string raw, string parameterName, bool allowReplacement, string solutionDir, CancellationToken cancellationToken,
            Func<string, Task<IReadOnlyList<string>>> findProjectDirectoriesAsync)
        {
            string normalized = Normalize(raw);
            if (string.IsNullOrEmpty(normalized))
                return ToolPathResult.Failed($"Parameter '{parameterName}' is empty.");
            if (string.IsNullOrEmpty(solutionDir))
                return ToolPathResult.Failed("The solution directory is unknown.");

            int? line = null;
            string pathPart = normalized;
            Match match = FileLineRegex.Match(normalized);
            if (match.Success && int.TryParse(match.Groups["line"].Value, out int parsedLine))
            {
                pathPart = match.Groups["path"].Value;
                line = parsedLine;
            }

            if (_pathResolver.TryResolveFilePath(pathPart, solutionDir, out string absolute) && !string.IsNullOrEmpty(absolute))
            {
                if (!_pathResolver.IsPathInsideDirectory(absolute, solutionDir))
                    return ToolPathResult.Failed(BuildOutsideError(normalized, solutionDir, absolute));

                bool isFile = _fileSystem.FileExists(absolute);
                bool isDirectory = !isFile && _fileSystem.DirectoryExists(absolute);

                if (isFile)
                    return new ToolPathResult { AbsolutePath = absolute, RelativePath = Relative(absolute, solutionDir), Line = line, Scope = SearchScope.ForFile(absolute) };

                if (isDirectory)
                {
                    absolute = absolute.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    return new ToolPathResult { AbsolutePath = absolute, RelativePath = Relative(absolute, solutionDir), IsFolder = true, Scope = SearchScope.ForFolders(new[] { absolute }) };
                }
            }

            if (findProjectDirectoriesAsync != null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                IReadOnlyList<string> projectDirectories = await findProjectDirectoriesAsync(pathPart).ConfigureAwait(false) ?? new string[0];
                var inside = projectDirectories
                    .Where(d => !string.IsNullOrEmpty(d))
                    .Select(d => d.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                    .Where(d => _fileSystem.DirectoryExists(d) && _pathResolver.IsPathInsideDirectory(d, solutionDir))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (inside.Count > 0)
                    return new ToolPathResult { Scope = SearchScope.ForFolders(inside) };
            }

            var (fileName, fileCandidates) = await _scopeLookup.FindFilesByNameAsync(pathPart, solutionDir, cancellationToken).ConfigureAwait(false);
            if (fileName != null && fileCandidates.Count > 0)
            {
                if (allowReplacement && fileCandidates.Count == 1 && TryResolveInside(fileCandidates[0], solutionDir, false, out string uniqueFile))
                {
                    return new ToolPathResult
                    {
                        AbsolutePath = uniqueFile,
                        RelativePath = fileCandidates[0],
                        Note = SearchScopeResolver.BuildReplacedPathNote(normalized, fileCandidates[0]),
                        Line = line,
                        Scope = SearchScope.ForFile(uniqueFile)
                    };
                }

                return ToolPathResult.Failed(SearchScopeResolver.BuildNotFoundError(parameterName, normalized, fileName, fileCandidates, new string[0]));
            }

            var (_, folderCandidates) = await _scopeLookup.FindFoldersByTailAsync(pathPart, solutionDir, cancellationToken).ConfigureAwait(false);
            if (allowReplacement && folderCandidates.Count == 1 && TryResolveInside(folderCandidates[0], solutionDir, true, out string uniqueFolder))
            {
                uniqueFolder = uniqueFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return new ToolPathResult
                {
                    AbsolutePath = uniqueFolder,
                    RelativePath = folderCandidates[0],
                    Note = SearchScopeResolver.BuildReplacedFolderNote(normalized, folderCandidates[0]),
                    IsFolder = true,
                    Scope = SearchScope.ForFolders(new[] { uniqueFolder })
                };
            }

            return ToolPathResult.Failed(SearchScopeResolver.BuildNotFoundError(parameterName, normalized, fileName, fileCandidates, folderCandidates));
        }

        /// <summary>Absolute path of a solution-relative lookup candidate that exists and lies inside the solution.</summary>
        private bool TryResolveInside(string relative, string solutionDir, bool folder, out string absolute)
        {
            if (!_pathResolver.TryResolveFilePath(relative, solutionDir, out absolute) || string.IsNullOrEmpty(absolute))
                return false;

            bool exists = folder ? _fileSystem.DirectoryExists(absolute) : _fileSystem.FileExists(absolute);
            return exists && _pathResolver.IsPathInsideDirectory(absolute, solutionDir);
        }

        private bool IsExistingScope(string raw, string solutionDir)
        {
            string normalized = Normalize(raw);
            if (string.IsNullOrEmpty(normalized) || string.IsNullOrEmpty(solutionDir))
                return false;

            if (!_pathResolver.TryResolveFilePath(normalized, solutionDir, out string absolute) || string.IsNullOrEmpty(absolute))
                return false;

            return _fileSystem.FileExists(absolute) || _fileSystem.DirectoryExists(absolute);
        }

        private async Task<ToolPathResult> MissingFileAsync(
            string normalized, string solutionDir, bool allowReplacement, CancellationToken cancellationToken, string prefix)
        {
            if (allowReplacement)
            {
                var replacement = await _missingFileHint.TryResolveUniqueAsync(normalized, solutionDir, cancellationToken).ConfigureAwait(false);
                if (replacement != null)
                    return new ToolPathResult { AbsolutePath = replacement.AbsolutePath, RelativePath = replacement.RelativePath, Note = replacement.Note };
            }

            string message = await _missingFileHint.BuildFileNotFoundErrorAsync(normalized, normalized, solutionDir, cancellationToken).ConfigureAwait(false);
            return ToolPathResult.Failed(prefix + message);
        }

        private async Task<ToolPathResult> MissingFolderAsync(
            string normalized, string solutionDir, bool allowReplacement, CancellationToken cancellationToken, string prefix)
        {
            if (allowReplacement)
            {
                var replacement = await _missingFileHint.TryResolveUniqueFolderAsync(normalized, solutionDir, cancellationToken).ConfigureAwait(false);
                if (replacement != null)
                    return new ToolPathResult { AbsolutePath = replacement.AbsolutePath, RelativePath = replacement.RelativePath, Note = replacement.Note, IsFolder = true };
            }

            string message = await _missingFileHint.BuildFolderNotFoundErrorAsync(normalized, normalized, solutionDir, cancellationToken).ConfigureAwait(false);
            return ToolPathResult.Failed(prefix + message);
        }

        private ToolPathResult Succeeded(string absolute, string solutionDir, ToolPathKind kind)
        {
            return new ToolPathResult
            {
                AbsolutePath = absolute,
                RelativePath = Relative(absolute, solutionDir),
                IsFolder = kind == ToolPathKind.Folder
            };
        }

        private string Relative(string absolute, string solutionDir)
        {
            return _pathResolver.TryGetRelativePath(absolute, solutionDir, out string relative) && !string.IsNullOrEmpty(relative) ? relative : absolute;
        }

        private static List<string> Distinct(IEnumerable<string> values)
        {
            return values
                .Where(v => !string.IsNullOrEmpty(v))
                .GroupBy(v => v, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
        }

        /// <summary>Error text for a path parameter whose value is not a string; null when the value is a string or absent.</summary>
        public static string ValidateScalarValue(object value, string parameterName)
        {
            if (value is JValue scalar)
                value = scalar.Value;

            if (value == null || value is string)
                return null;

            return BuildTypeError(parameterName, value);
        }

        /// <summary>Reads a scalar path value; a list, object or non-string value is an error naming the parameter.</summary>
        private static string ReadScalar(object value, string parameterName, out string raw)
        {
            raw = null;
            if (value is JValue scalar)
                value = scalar.Value;

            if (value is string text)
            {
                raw = text;
                return null;
            }

            if (value == null)
                return $"Parameter '{parameterName}' is empty.";

            return BuildTypeError(parameterName, value);
        }

        private static string BuildTypeError(string parameterName, object value)
        {
            return $"Parameter '{parameterName}' must be a path string, not {DescribeType(value)}.";
        }

        /// <summary>
        /// Type error of a list of places: the value is a string or an array of strings (also serialized into a string); null when it is.
        /// </summary>
        internal static string ValidateListValue(object value, string parameterName)
        {
            if (value is JValue scalar)
                value = scalar.Value;

            if (value is string text)
            {
                string trimmed = text.Trim();
                if (!trimmed.StartsWith("[", StringComparison.Ordinal) || !TryParseJsonArray(trimmed, out JArray parsed))
                    return null;
                value = parsed;
            }

            if (value == null)
                return null;

            if (IsObject(value) || !(value is IEnumerable items))
                return $"Parameter '{parameterName}' must be a path string or an array of path strings, not {DescribeType(value)}.";

            int index = 0;
            foreach (object item in items)
            {
                index++;
                object element = item is JValue itemScalar ? itemScalar.Value : item;
                if (element == null || element is string)
                    continue;

                return $"Item {index} of '{parameterName}' must be a path string, not {DescribeType(element)}.";
            }

            return null;
        }

        private static bool IsObject(object value)
        {
            return value is JObject || value is IDictionary<string, object> || value is IDictionary;
        }

        private static string DescribeType(object value)
        {
            if (IsObject(value))
                return "an object";
            if (value is IEnumerable)
                return "an array";
            if (value is bool)
                return "a boolean";
            return "a number";
        }

        /// <summary>Error for a value that cannot be turned into a path.</summary>
        public static string BuildInvalidPathError(string parameterName, string shownPath, string reason)
        {
            return $"Invalid path in '{parameterName}': '{shownPath}' ({reason}).";
        }

        /// <summary>Error for a path that resolves outside the open solution.</summary>
        public static string BuildOutsideError(string shownPath, string solutionDir, string absolutePath)
        {
            return $"Path '{shownPath}' is outside the solution directory '{solutionDir}' (resolves to '{absolutePath}').";
        }
    }
}
