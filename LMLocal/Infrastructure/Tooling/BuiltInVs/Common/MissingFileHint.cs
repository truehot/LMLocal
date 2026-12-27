using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common
{
    /// <summary>
    /// Explains a missing file or folder to a model that named it with a wrong folder: says where a path with that name or ending exists in the solution.
    /// </summary>
    internal interface IMissingFileHint
    {
        /// <summary>
        /// Builds the error text of a tool whose path does not exist: <c>File not found: '&lt;shownPath&gt;'</c>, followed by the
        /// solution-relative paths of the files with the same name (one: "exists at", several: a list, none: "exists nowhere", plus the file declaring a type of that name).
        /// </summary>
        Task<string> BuildFileNotFoundErrorAsync(string requestedPath, string shownPath, string solutionDir, CancellationToken cancellationToken);

        /// <summary>
        /// For a read-only tool whose <c>file_path</c> does not exist: when exactly one file of that name exists in the solution, returns it,
        /// so the tool can read it instead of failing and costing the model a round.
        /// </summary>
        Task<ResolvedMissingFile> TryResolveUniqueAsync(string requestedPath, string solutionDir, CancellationToken cancellationToken);

        /// <summary>
        /// Builds the error text of a tool whose folder does not exist: <c>Folder not found: '&lt;shownPath&gt;'</c>, followed by the
        /// solution-relative paths of the folders whose path ends with the requested value at a segment boundary.
        /// </summary>
        Task<string> BuildFolderNotFoundErrorAsync(string requestedPath, string shownPath, string solutionDir, CancellationToken cancellationToken);

        /// <summary>
        /// For a read-only tool whose folder path does not exist: when exactly one folder of the solution ends with that value at a segment
        /// boundary, returns it, so the tool can list or search it instead of failing and costing the model a round.
        /// </summary>
        Task<ResolvedMissingFile> TryResolveUniqueFolderAsync(string requestedPath, string solutionDir, CancellationToken cancellationToken);
    }

    /// <summary>
    /// The only file or folder of the requested name in the solution, found for a path that did not exist.
    /// </summary>
    internal sealed class ResolvedMissingFile
    {
        public ResolvedMissingFile(string absolutePath, string relativePath, string note)
        {
            AbsolutePath = absolutePath;
            RelativePath = relativePath;
            Note = note;
        }

        /// <summary>Absolute path of the file or folder, inside the solution directory.</summary>
        public string AbsolutePath { get; }

        /// <summary>Solution-relative path of the file or folder.</summary>
        public string RelativePath { get; }

        /// <summary>Text for the tool response: says which path was replaced by which, so the model cites the real one.</summary>
        public string Note { get; }
    }

    /// <summary>
    /// <see cref="IMissingFileHint"/> over the solution walk of <see cref="SearchScopeResolver"/>.
    /// </summary>
    internal sealed class MissingFileHint : IMissingFileHint
    {
        /// <summary>A C# identifier only: a file name of any other shape cannot name a type.</summary>
        private static readonly Regex TypeNamePattern = new Regex("^[A-Za-z_][A-Za-z0-9_]*$", RegexOptions.Compiled);

        private readonly SearchScopeResolver _lookup;
        private readonly IPathResolver _pathResolver;
        private readonly IFileSystem _fileSystem;

        public MissingFileHint(IPathResolver pathResolver, IFileSystem fileSystem)
        {
            _pathResolver = pathResolver;
            _fileSystem = fileSystem;
            _lookup = new SearchScopeResolver(pathResolver, fileSystem);
        }

        public async Task<ResolvedMissingFile> TryResolveUniqueAsync(string requestedPath, string solutionDir, CancellationToken cancellationToken)
        {
            IReadOnlyList<string> candidates;
            try
            {
                (_, candidates) = await _lookup.FindFilesByNameAsync(requestedPath, solutionDir, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                LMLocal.Core.Common.InternalLogger.Warn($"MissingFileHint: could not search the solution for '{requestedPath}'", ex);
                return null;
            }

            if (candidates == null || candidates.Count != 1)
                return null;

            if (!_pathResolver.TryResolveFilePath(candidates[0], solutionDir, out string absolute)
                || string.IsNullOrEmpty(absolute)
                || !_pathResolver.IsPathInsideDirectory(absolute, solutionDir))
                return null;

            return new ResolvedMissingFile(absolute, candidates[0], SearchScopeResolver.BuildReplacedPathNote(requestedPath, candidates[0]));
        }

        public async Task<ResolvedMissingFile> TryResolveUniqueFolderAsync(string requestedPath, string solutionDir, CancellationToken cancellationToken)
        {
            IReadOnlyList<string> candidates;
            try
            {
                (_, candidates) = await _lookup.FindFoldersByTailAsync(requestedPath, solutionDir, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                LMLocal.Core.Common.InternalLogger.Warn($"MissingFileHint: could not search the solution for the folder '{requestedPath}'", ex);
                return null;
            }

            if (candidates == null || candidates.Count != 1)
                return null;

            if (!_pathResolver.TryResolveFilePath(candidates[0], solutionDir, out string absolute)
                || string.IsNullOrEmpty(absolute)
                || !_pathResolver.IsPathInsideDirectory(absolute, solutionDir))
                return null;

            return new ResolvedMissingFile(absolute, candidates[0], SearchScopeResolver.BuildReplacedFolderNote(requestedPath, candidates[0]));
        }

        public async Task<string> BuildFileNotFoundErrorAsync(string requestedPath, string shownPath, string solutionDir, CancellationToken cancellationToken)
        {
            string message = $"File not found: '{shownPath}'.";

            string fileName;
            IReadOnlyList<string> candidates;
            try
            {
                (fileName, candidates) = await _lookup.FindFilesByNameAsync(requestedPath, solutionDir, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                LMLocal.Core.Common.InternalLogger.Warn($"MissingFileHint: could not search the solution for '{requestedPath}' while building the not-found message", ex);
                return message;
            }

            if (fileName == null)
                return message;

            if (candidates.Count == 0)
            {
                string typeHint = await BuildTypeDeclarationHintAsync(fileName, solutionDir, cancellationToken).ConfigureAwait(false);
                return $"{message} No file named '{fileName}' exists anywhere in the workspace.{typeHint}";
            }

            if (candidates.Count == 1)
                return $"{message} The file '{fileName}' exists at '{candidates[0]}': call again with that path.";

            return $"{message} Files named '{fileName}' exist at: {SearchScopeResolver.JoinCandidates(candidates)}. Call again with the right one.";
        }

        /// <summary>Text naming the file and line where a type with the missing file's name is declared, with a leading space; empty when there is none.</summary>
        private async Task<string> BuildTypeDeclarationHintAsync(string fileName, string solutionDir, CancellationToken cancellationToken)
        {
            if (!string.Equals(Path.GetExtension(fileName), ".cs", StringComparison.OrdinalIgnoreCase))
                return string.Empty;

            string typeName = Path.GetFileNameWithoutExtension(fileName);
            if (string.IsNullOrEmpty(typeName) || !TypeNamePattern.IsMatch(typeName))
                return string.Empty;

            IReadOnlyList<(string RelativePath, int Line)> declarations = await FindTypeDeclarationsAsync(typeName, solutionDir, cancellationToken).ConfigureAwait(false);
            if (declarations.Count == 0)
                return string.Empty;

            if (declarations.Count == 1)
                return $" A type named '{typeName}' is declared in '{declarations[0].RelativePath}' at line {declarations[0].Line}: read that file.";

            string all = string.Join(", ", declarations.Select(d => $"'{d.RelativePath}' (line {d.Line})"));
            return $" A type named '{typeName}' is declared in: {all}. Read the one you need.";
        }

        /// <summary>Solution-relative path and 1-based line of each declaration of <paramref name="typeName"/> in the .cs files of the solution, shortest path first; empty when none is found or the scan times out or fails, an unreadable file is skipped.</summary>
        private async Task<IReadOnlyList<(string RelativePath, int Line)>> FindTypeDeclarationsAsync(string typeName, string solutionDir, CancellationToken cancellationToken)
        {
            var declarations = new List<(string RelativePath, int Line)>();
            if (string.IsNullOrEmpty(typeName) || string.IsNullOrEmpty(solutionDir))
                return declarations;

            var declaration = new Regex(
                @"^\s*(?:(?:public|internal|private|protected|static|sealed|abstract|partial|readonly|ref|unsafe|new)\s+)*(?:class|interface|struct|enum|record)\s+"
                + Regex.Escape(typeName) + @"\b");

            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeout.CancelAfter(SearchScopeResolver.NameLookupTimeoutMs);
                try
                {
                    List<string> files = await _lookup.EnumerateFolderFilesAsync(new[] { solutionDir }, ".cs", 0, timeout.Token).ConfigureAwait(false);
                    foreach (string file in files)
                    {
                        if (!_pathResolver.TryGetRelativeNormalizedPath(file, solutionDir, out string relative) || string.IsNullOrEmpty(relative))
                            continue;

                        int line = 0;
                        try
                        {
                            await _fileSystem.ReadLinesAsync(file, (number, text) =>
                            {
                                if (line == 0 && declaration.IsMatch(text))
                                    line = number;
                            }, timeout.Token).ConfigureAwait(false);
                        }
                        catch (Exception ex) when (!(ex is OperationCanceledException))
                        {
                            LMLocal.Core.Common.InternalLogger.Warn($"MissingFileHint: could not read '{file}' while looking for the type '{typeName}'", ex);
                            continue;
                        }

                        if (line > 0)
                            declarations.Add((relative, line));
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    LMLocal.Core.Common.InternalLogger.Warn($"MissingFileHint: the solution scan for a declaration of the type '{typeName}' timed out");
                    return new List<(string RelativePath, int Line)>();
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    LMLocal.Core.Common.InternalLogger.Warn($"MissingFileHint: could not scan the solution for a declaration of the type '{typeName}'", ex);
                    return new List<(string RelativePath, int Line)>();
                }
            }

            return declarations
                .OrderBy(d => d.RelativePath.Length)
                .ThenBy(d => d.RelativePath, StringComparer.OrdinalIgnoreCase)
                .Take(SearchScopeResolver.MaxNameCandidates)
                .ToList();
        }

        public async Task<string> BuildFolderNotFoundErrorAsync(string requestedPath, string shownPath, string solutionDir, CancellationToken cancellationToken)
        {
            string message = $"Folder not found: '{shownPath}'.";

            IReadOnlyList<string> candidates;
            try
            {
                (_, candidates) = await _lookup.FindFoldersByTailAsync(requestedPath, solutionDir, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                LMLocal.Core.Common.InternalLogger.Warn($"MissingFileHint: could not search the solution for the folder '{requestedPath}' while building the not-found message", ex);
                return message;
            }

            if (candidates == null || candidates.Count == 0)
                return $"{message} No folder whose path ends with that exists in the workspace. A path starts with the project folder: 'MyApp/Services', not 'Services'.";

            if (candidates.Count == 1)
                return $"{message} The folder exists at '{candidates[0]}': call again with that path.";

            return $"{message} Folders whose path ends with it exist at: {SearchScopeResolver.JoinCandidates(candidates)}. Call again with the right one.";
        }
    }
}
