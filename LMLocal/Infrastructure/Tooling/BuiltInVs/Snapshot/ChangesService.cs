using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Changes;
using LMLocal.Application.Changes.Models;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Persistence;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot
{
    /// <summary>
    /// Builds the diff of the pending (uncommitted) changes from the live snapshots.
    /// </summary>
    internal sealed class ChangesService : IChangesReader
    {
        /// <summary>Largest file (either side) that is diffed at all.</summary>
        internal const long MaxFileBytes = 2L * 1024 * 1024;

        /// <summary>Largest number of lines (either side) that is diffed at all.</summary>
        internal const int MaxLinesPerFile = 20000;

        /// <summary>Largest number of skipped files named in the note.</summary>
        internal const int MaxNamedSkippedFiles = 10;

        private const string TooLargeReason = "too large to diff";
        private const string UnreadableReason = "could not be read";
        private const string NoBackupReason = "its pre-change copy is missing";
        private const string FileMissingReason = "the file no longer exists";

        private const int ContextLines = UnifiedDiffBuilder.DefaultContextLines;

        private const string StatusCreated = "created";
        private const string StatusDeleted = "deleted";

        private readonly ISnapshotManager _snapshotManager;
        private readonly IFileSystem _fileSystem;

        public ChangesService(ISnapshotManager snapshotManager, IFileSystem fileSystem)
        {
            _snapshotManager = snapshotManager ?? throw new ArgumentNullException(nameof(snapshotManager));
            _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        }

        public async Task<ChangesResult> GetChangesAsync(
            IReadOnlyCollection<string> files,
            bool includeDiff,
            int maxFiles,
            int maxTotalLines,
            CancellationToken cancellationToken = default)
        {
            var changed = await _snapshotManager.GetChangedFilesWithStatusAsync(cancellationToken).ConfigureAwait(false);
            if (changed == null || changed.Count == 0)
                return Empty(ChangesOutcome.NoPendingChanges);

            var selected = SelectChanges(changed, files);
            if (selected.Count == 0)
                return Empty(ChangesOutcome.NoPendingChanges);

            var built = new List<BuiltEntry>(selected.Count);
            var skipped = new List<string>();

            foreach (var change in selected)
            {
                cancellationToken.ThrowIfCancellationRequested();

                BuiltEntry entry;
                try
                {
                    entry = await BuildEntryAsync(change, includeDiff, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex) when (!IsFatal(ex))
                {
                    InternalLogger.Warn(
                        $"get_changes_diff: skipping '{change.RelativePath}', reading it failed: " +
                        $"{ex.GetType().Name}: {ex.Message}");
                    skipped.Add(DescribeSkipped(change.RelativePath, UnreadableReason));
                    continue;
                }

                if (entry == null)
                    continue;

                if (entry.SkipReason != null)
                {
                    skipped.Add(DescribeSkipped(entry.FilePath, entry.SkipReason));
                    continue;
                }

                built.Add(entry);
            }

            var result = new ChangesResult
            {
                Success = true,
                TotalFiles = built.Count,
                TotalAdded = 0,
                TotalRemoved = 0,
                Files = new List<ChangesFile>(),
                Note = BuildSkippedNote(skipped)
            };

            for (int i = 0; i < built.Count; i++)
            {
                result.TotalAdded += built[i].Added;
                result.TotalRemoved += built[i].Removed;
            }

            bool truncated = false;

            int fileLimit = maxFiles > 0 ? Math.Min(maxFiles, built.Count) : built.Count;
            if (built.Count > fileLimit)
                truncated = true;

            int lineBudget = includeDiff && maxTotalLines > 0 ? maxTotalLines : int.MaxValue;

            for (int i = 0; i < fileLimit; i++)
            {
                BuiltEntry entry = built[i];

                if (includeDiff)
                {
                    if (entry.RenderedLines > lineBudget)
                    {
                        truncated = true;
                        InternalLogger.Debug(
                            $"get_changes_diff: '{entry.FilePath}' omitted, its diff needs {entry.RenderedLines} lines " +
                            $"but only {lineBudget} remain in the max_lines budget.");
                        continue;
                    }

                    lineBudget -= entry.RenderedLines;
                }

                result.Files.Add(new ChangesFile
                {
                    FilePath = entry.FilePath,
                    Status = entry.Status,
                    Added = entry.Added,
                    Removed = entry.Removed,
                    Hunks = entry.Hunks
                });
            }

            result.HasMoreResults = truncated;
            result.Outcome = built.Count > 0
                ? ChangesOutcome.Success
                : ChangesOutcome.SnapshotHistoryUnavailable;

            if (skipped.Count > 0)
            {
                InternalLogger.Info(
                    $"get_changes_diff: {skipped.Count} of {selected.Count} changed file(s) skipped, {built.Count} diffed.");
            }

            if (truncated)
            {
                InternalLogger.Info(
                    $"get_changes_diff: response truncated (total_files={result.TotalFiles}, " +
                    $"returned={result.Files.Count}, has_more_results=true).");
            }

            return result;
        }

        /// <summary>
        /// Applies the optional path filter and returns the selected changes ordered by path.
        /// </summary>
        private static List<SnapshotFileChange> SelectChanges(
            IReadOnlyList<SnapshotFileChange> changed,
            IReadOnlyCollection<string> files)
        {
            var result = new List<SnapshotFileChange>(changed.Count);

            HashSet<string> requested = null;
            if (files != null && files.Count > 0)
            {
                requested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string file in files)
                {
                    string normalized = NormalizePath(file);
                    if (normalized != null)
                        requested.Add(normalized);
                }
            }

            foreach (var change in changed)
            {
                if (change == null || string.IsNullOrEmpty(change.RelativePath))
                    continue;

                if (requested != null && !requested.Contains(NormalizePath(change.RelativePath)))
                    continue;

                result.Add(change);
            }

            result.Sort((left, right) => string.CompareOrdinal(left.RelativePath, right.RelativePath));
            return result;
        }

        /// <summary>
        /// Normalizes a solution-relative path for comparison.
        /// </summary>
        private static string NormalizePath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return null;

            string normalized = path.Trim().Replace('\\', '/');
            while (normalized.StartsWith("./", StringComparison.Ordinal))
                normalized = normalized.Substring(2);
            while (normalized.IndexOf("//", StringComparison.Ordinal) >= 0)
                normalized = normalized.Replace("//", "/");

            normalized = normalized.TrimStart('/');
            return normalized.Length == 0 ? null : normalized;
        }

        private static string DescribeSkipped(string relativePath, string reason) => $"'{relativePath}' ({reason})";

        /// <summary>Names the changed files that are not in the answer; null when there are none.</summary>
        private static string BuildSkippedNote(IReadOnlyList<string> skipped)
        {
            if (skipped.Count == 0)
                return null;

            string names = string.Join(", ", skipped.Take(MaxNamedSkippedFiles));
            if (skipped.Count > MaxNamedSkippedFiles)
                names += $" and {skipped.Count - MaxNamedSkippedFiles} more";

            return $"Not all changes are shown. Changed files without a diff, not counted in the totals ({skipped.Count}): {names}.";
        }

        /// <summary>
        /// Reads both sides of one change and diffs them; null when there is nothing to show, an entry with a skip reason when a side cannot be read.
        /// </summary>
        private async Task<BuiltEntry> BuildEntryAsync(SnapshotFileChange change, bool includeDiff, CancellationToken cancellationToken)
        {
            string relativePath = change.RelativePath;
            string status = change.Status ?? "modified";

            SnapshotFilePaths paths = await _snapshotManager
                .GetFilePathsAsync(relativePath, cancellationToken).ConfigureAwait(false);
            if (paths == null)
            {
                InternalLogger.Warn($"get_changes_diff: skipping '{relativePath}', it is not a pending change of the open workspace.");
                return null;
            }

            string[] originalLines;
            string[] modifiedLines;
            string skipReason;

            if (string.Equals(status, StatusCreated, StringComparison.OrdinalIgnoreCase))
            {
                (modifiedLines, skipReason) = await TryReadLinesAsync(paths.CurrentPath, relativePath, FileMissingReason, cancellationToken).ConfigureAwait(false);
                if (modifiedLines == null)
                    return BuiltEntry.Skipped(relativePath, skipReason);

                originalLines = Array.Empty<string>();
            }
            else if (string.Equals(status, StatusDeleted, StringComparison.OrdinalIgnoreCase))
            {
                (originalLines, skipReason) = await TryReadLinesAsync(paths.BackupPath, relativePath, NoBackupReason, cancellationToken).ConfigureAwait(false);
                if (originalLines == null)
                    return BuiltEntry.Skipped(relativePath, skipReason);

                modifiedLines = Array.Empty<string>();
            }
            else
            {
                (originalLines, skipReason) = await TryReadLinesAsync(paths.BackupPath, relativePath, NoBackupReason, cancellationToken).ConfigureAwait(false);
                if (originalLines == null)
                    return BuiltEntry.Skipped(relativePath, skipReason);

                (modifiedLines, skipReason) = await TryReadLinesAsync(paths.CurrentPath, relativePath, FileMissingReason, cancellationToken).ConfigureAwait(false);
                if (modifiedLines == null)
                    return BuiltEntry.Skipped(relativePath, skipReason);
            }

            var hunks = UnifiedDiffBuilder.Compute(originalLines, modifiedLines, ContextLines);
            if (hunks.Count == 0)
            {
                InternalLogger.Debug($"get_changes_diff: '{relativePath}' has no line differences, skipped.");
                return null;
            }

            var entry = new BuiltEntry
            {
                FilePath = relativePath,
                Status = status,
                Added = UnifiedDiffBuilder.CountAdded(hunks),
                Removed = UnifiedDiffBuilder.CountRemoved(hunks),
                RenderedLines = UnifiedDiffBuilder.CountRenderedLines(hunks)
            };

            if (includeDiff)
            {
                var rendered = new List<string>(hunks.Count);
                for (int i = 0; i < hunks.Count; i++)
                    rendered.Add(hunks[i].ToText());

                entry.Hunks = rendered;
            }

            return entry;
        }

        /// <summary>The lines of one side, or null with the reason why the file is skipped.</summary>
        private async Task<(string[] Lines, string SkipReason)> TryReadLinesAsync(string path, string relativePath, string missingReason, CancellationToken cancellationToken)
        {
            if (string.IsNullOrEmpty(path) || !_fileSystem.FileExists(path))
            {
                InternalLogger.Warn(
                    $"get_changes_diff: skipping '{relativePath}', file '{path ?? "<null>"}' does not exist.");
                return (null, missingReason);
            }

            var (fileLength, _) = _fileSystem.GetFileInfo(path);
            if (fileLength > MaxFileBytes)
            {
                InternalLogger.Warn(
                    $"get_changes_diff: skipping '{relativePath}', {fileLength} bytes exceeds the {MaxFileBytes} byte limit.");
                return (null, TooLargeReason);
            }

            string content = await _fileSystem
                .ReadAllTextWithSharedReadAsync(path, cancellationToken).ConfigureAwait(false);

            if (content == null || (content.Length == 0 && fileLength > 0))
            {
                InternalLogger.Warn($"get_changes_diff: skipping '{relativePath}', '{path}' could not be read.");
                return (null, UnreadableReason);
            }

            string[] lines = UnifiedDiffBuilder.SplitLines(content);
            if (lines.Length > MaxLinesPerFile)
            {
                InternalLogger.Warn(
                    $"get_changes_diff: skipping '{relativePath}', {lines.Length} lines exceeds the {MaxLinesPerFile} line limit.");
                return (null, TooLargeReason);
            }

            return (lines, null);
        }

        /// <summary>
        /// True for exceptions that mean the process itself is in trouble rather than one file being unreadable.
        /// </summary>
        private static bool IsFatal(Exception ex)
        {
            return ex is OutOfMemoryException
                || ex is StackOverflowException
                || ex is AccessViolationException;
        }

        private static ChangesResult Empty(ChangesOutcome outcome)
        {
            return new ChangesResult
            {
                Success = true,
                TotalFiles = 0,
                TotalAdded = 0,
                TotalRemoved = 0,
                Files = new List<ChangesFile>(),
                HasMoreResults = false,
                Outcome = outcome
            };
        }

        /// <summary>One file whose diff was built, before the response caps are applied.</summary>
        private sealed class BuiltEntry
        {
            public string FilePath;
            public string Status;
            public int Added;
            public int Removed;
            public int RenderedLines;
            public List<string> Hunks;
            // Set only for a file that could not be diffed; the other fields are then empty.
            public string SkipReason;

            public static BuiltEntry Skipped(string filePath, string reason) => new BuiltEntry { FilePath = filePath, SkipReason = reason };
        }
    }
}
