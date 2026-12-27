using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Syntax;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Abstractions;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Projects;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Parameters;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations
{
    internal interface IInsertFileLines : IBuiltInTool
    {
    }

    internal class InsertFileLines : IInsertFileLines
    {
        private readonly IWorkspaceContext _workspace;
        private readonly IPathResolver _pathResolver;
        private readonly ISnapshotManager _snapshotManager;
        private readonly IFileSystem _fileSystem;
        private readonly ISyntaxCheckerFactory _syntaxFactory;
        private readonly IToolPathResolver _toolPathResolver;
        private readonly IProjectReloader _projectReloader;

        /// <summary>Several inserts, into one file or several, in one call.</summary>
        internal const string InsertsParameter = "inserts";

        internal const int MaxInserts = 20;

        private const string CancelledBeforeWrite = "Not attempted: the call was cancelled before this file was written. The file was not changed.";

        private const string TopLevelInsertLabel = "the top-level insert";

        /// <summary>Top-level fields of the single form; with 'inserts' they make the top-level insert.</summary>
        private static readonly string[] SingleFormFields = { "file_path", "position", "new_lines", "expected_line" };

        public string ToolName => "insert_file_lines";
        public ToolAccessLevel AccessLevel => ToolAccessLevel.FullAccess;

        public WorkspaceSupport SupportedWorkspaces => WorkspaceSupport.SolutionOrFolder;

        public InsertFileLines(
            IWorkspaceContext workspace,
            IPathResolver pathResolver,
            ISnapshotManager snapshotManager,
            IFileSystem fileSystem,
            ISyntaxCheckerFactory syntaxFactory,
            IToolPathResolver toolPathResolver = null,
            IProjectReloader projectReloader = null)
        {
            _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
            _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
            _snapshotManager = snapshotManager ?? throw new ArgumentNullException(nameof(snapshotManager));
            _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
            _syntaxFactory = syntaxFactory ?? throw new ArgumentNullException(nameof(syntaxFactory));
            _toolPathResolver = toolPathResolver ?? new ToolPathResolver(pathResolver, fileSystem);
            _projectReloader = projectReloader;
        }

        public ToolDefinition GetToolInfo()
        {
            return new ToolDefinition
            {
                Name = ToolName,
                Description = "Inserts lines at a specific position in a file. Lines are 1-indexed: position=0 inserts before the first line, position=5 inserts after line 5. Pads the file with empty lines if position exceeds the current line count (at most 50; more is rejected with the real line count). The new_lines string can contain multiple lines separated by \\n or \\r\\n. Must not be empty. Fails if the file does not exist or is outside the workspace root. " +
                              $"SEVERAL INSERTS: put them all in '{InsertsParameter}' in ONE call - up to {MaxInserts}, into one file or several files, in any order, all taken from the same read. Every position and expected_line refers to the file as read: the tool checks all inserts first, then sorts them bottom-up and writes each file once. A top-level insert (file_path, position, new_lines) sent together with '{InsertsParameter}' is applied as its first entry; an exact repeat of an insert is applied once. The answer then has one block per file in files[]; if a write fails after earlier files were written, those files stay written and the remaining files are marked not_attempted - report that partial result. Without a non-empty '{InsertsParameter}' the call is a single insert and the answer has the single shape. " +
                              "If expected_line is provided and the line at 'position' doesn't match, the tool searches nearby lines (±50, trailing whitespace ignored, then after character normalization: typographic spaces, quotes, dashes, and invisible characters such as zero-width, soft hyphen, bidi marks, control characters and noncharacters ignored) and applies a single match there (auto_corrected=true, plus matched_with_normalization=true for the second pass); expected_line is checked even when position is past the end of the file. " +
                              $"SEVERAL INSERTS IN ONE FILE WITHOUT '{InsertsParameter}': send them in ONE turn, ordered bottom-up (LARGEST position first), all taken from the same read; calls run in the order sent, and an insert never shifts the lines above it. success=false means nothing was inserted; error_message says why, and candidates list the positions when expected_line matches several places. Only then re-read the file and retry; after a successful insert you do not need to re-read it. " +
                              "For .cs and .js files the syntax is checked automatically: if syntax_errors is non-empty, the file is saved but re-read the affected range and fix the errors.",
                Parameters = new ToolParameters
                {
                    Type = "object",
                    Properties = new Dictionary<string, ToolDetails>
                    {
                        { "file_path", new ToolDetails
                            { Type = "string", Description = "Absolute or relative path to file. Required unless 'inserts' is passed." }
                        },
                        { "position", new ToolDetails
                            { Type = "integer", Description = "Line number after which to insert (1-indexed). Use 0 to insert before the first line. Must be >= 0. A position more than 50 lines past the end of the file is rejected with the real line count. Required unless 'inserts' is passed." }
                        },
                        { "new_lines", new ToolDetails
                            { Type = "string", Description = "Raw source text to insert. Can contain multiple lines separated by \\n or \\r\\n. Must not be empty. Required unless 'inserts' is passed." }
                        },
                        { "expected_line", new ToolDetails
                            { Type = "string", Description = "The text of the line AFTER which to insert (1-indexed); trailing whitespace is ignored. Used to correct a shifted position (see the tool description). Ignored when position=0." }
                        },
                        { InsertsParameter, new ToolDetails
                            {
                                Type = "array",
                                Description = $"Several inserts in one call (up to {MaxInserts}), each like a single insert, possibly into different files. " +
                                              "Every position and expected_line comes from the same read of its file; any order - the tool applies them bottom-up and writes each file once. " +
                                              "Two inserts of different text resolved to the same position of one file are rejected: merge their text into one entry; the same text there is applied once. " +
                                              "If any insert cannot be applied, nothing is written. If a write fails after earlier files were written, those files stay written: files[] gives the status of each file.",
                                Items = new ToolDetails
                                {
                                    Type = "object",
                                    Properties = new Dictionary<string, ToolDetails>
                                    {
                                        { "file_path", new ToolDetails { Type = "string", Description = "Absolute or relative path to the file of this insert." } },
                                        { "position", new ToolDetails { Type = "integer", Description = "Line number after which to insert (1-indexed) in the file as read; 0 inserts before the first line." } },
                                        { "new_lines", new ToolDetails { Type = "string", Description = "Raw source text to insert at that position. Must not be empty." } },
                                        { "expected_line", new ToolDetails { Type = "string", Description = "The text of the line AFTER which to insert, as read; corrects a shifted position." } }
                                    },
                                    Required = new List<string> { "file_path", "position", "new_lines" }
                                }
                            }
                        }
                    },
                    Required = new List<string>()
                }
            };
        }

        public async Task<object> ExecuteAsync(
            Dictionary<string, object> parameters,
            CancellationToken cancellationToken = default)
        {
            try
            {
                string pruneRejection = PrunedContentGuard.Validate(parameters);
                if (pruneRejection != null)
                    return Error(pruneRejection);

                object insertsObj = null;
                parameters?.TryGetValue(InsertsParameter, out insertsObj);
                if (!ToolParameter.IsMissing(insertsObj))
                    return await InsertManyAsync(parameters, insertsObj, cancellationToken).ConfigureAwait(false);

                var (filePath, position, newLinesText, expectedLine, error) = ExtractAndValidateParameters(parameters);
                if (error != null)
                    return Error(error);

                var workspace = _workspace.Current;
                if (!workspace.IsOpen)
                    return Error(WorkspaceMessages.NothingOpen);

                string solutionDir = workspace.RootDirectory;

                ToolPathResult resolved = await _toolPathResolver.ResolveAsync(
                    filePath, "file_path", ToolPathKind.File, false, solutionDir, cancellationToken).ConfigureAwait(false);
                if (!resolved.Success)
                    return Error(resolved.Error);

                string absolutePath = resolved.AbsolutePath;

                var (originalContent, fileEncoding, hasBom) = await _fileSystem.ReadAllTextWithDetectedEncodingAsync(absolutePath, cancellationToken);

                _pathResolver.TryGetRelativePath(absolutePath, solutionDir, out string relativePath);
                string reportedPath = relativePath ?? filePath;

                string separator = originalContent.Contains("\r\n") ? "\r\n" : "\n";

                string[] lines = LineSplitter.Split(originalContent);
                var linesList = new List<string>(lines);

                bool hadTrailingNewline = LineSplitter.HasTrailingEol(originalContent);

                string[] newLines = LineSplitter.Split(newLinesText);

                int originalPosition = position;
                AnchorResolution resolution = ResolveInsertPosition(linesList, position, expectedLine);
                if (resolution.Error != null)
                {
                    if (resolution.ExpectedLineJsonEscaped)
                        LogJsonEscapedExpectedLine(absolutePath, resolution);

                    return resolution.IsMatchFailure
                        ? MatchFailure(reportedPath, resolution.Error, resolution.Candidates, resolution.ExpectedLineJsonEscaped)
                        : Error(resolution.Error);
                }

                position = resolution.Position;

                int padding = position - linesList.Count;

                if (padding > LineMatcher.MaxPaddingLines)
                {
                    return MatchFailure(
                        reportedPath,
                        $"position {position} is {padding} line(s) past the end of the file, which has {linesList.Count} " +
                        $"line(s); at most {LineMatcher.MaxPaddingLines} empty line(s) may be added. " +
                        $"Re-read the file to get its real line numbers.");
                }

                while (linesList.Count < position)
                    linesList.Add("");

                bool isAppendingToEnd = position >= linesList.Count && linesList.Count > 0;

                if (position == 0)
                {
                    linesList.InsertRange(0, newLines);
                }
                else
                {
                    linesList.InsertRange(position, newLines);
                }

                string newContent = LineSplitter.Join(separator, linesList, hadTrailingNewline || isAppendingToEnd);

                await _snapshotManager.SnapshotFileAsync(absolutePath, SnapshotChangeStatus.BeforeModify, cancellationToken);

                await _fileSystem.WriteAllBytesWithEncodingAsync(absolutePath, newContent, fileEncoding, hasBom, cancellationToken);

                string[] syntaxErrors = null;
                var checker = _syntaxFactory.GetChecker(absolutePath);
                if (checker != null && !checker.IsSyntaxValid(newContent, out var errors))
                {
                    syntaxErrors = errors.Select(e => $"{e.Id}: {e.GetMessage()}").ToArray();
                    InternalLogger.Info($"Syntax errors detected after insertion in {absolutePath}:\n" + string.Join("\n", syntaxErrors));
                }

                var response = new InsertLinesResponse
                {
                    Success = true,
                    FilePath = relativePath ?? absolutePath,
                    LinesInserted = newLines.Length,
                    SyntaxErrors = syntaxErrors
                };

                if (resolution.AutoCorrected)
                {
                    response.AutoCorrected = true;
                    response.OriginalPosition = originalPosition;
                    response.AppliedPosition = position;
                }

                if (resolution.MatchedWithNormalization)
                    response.MatchedWithNormalization = true;

                response.Note = ProjectWriteGuard.Append(
                    resolution.Note,
                    await ProjectWriteGuard.NoteAfterWriteAsync(_projectReloader, absolutePath, workspace.Kind, cancellationToken).ConfigureAwait(false));

                return response;
            }
            catch (OperationCanceledException)
            {
                return Error("Operation was cancelled.");
            }
            catch (Exception ex)
            {
                InternalLogger.Error($"Error in {ToolName}", ex);
                return Error($"Error: {ex.Message}");
            }
        }

        // ── Bulk inserts ──────────────────────────────────────────────────────

        /// <summary>One requested insert of an 'inserts' call; <see cref="Label"/> names it in messages.</summary>
        internal sealed class InsertRequest
        {
            public string Label;
            /// <summary>Index in 'inserts'; null for the top-level insert.</summary>
            public int? Index;
            public string FilePath;
            public int RequestedPosition;
            public int AppliedPosition;
            public string NewLines;
            public string ExpectedLine;
            public int LinesInserted;
            public bool AutoCorrected;
            public bool MatchedWithNormalization;
            public string Note;
        }

        /// <summary>One file the call touches: its inserts, the text read and the text to write.</summary>
        private sealed class FileGroup
        {
            public string AbsolutePath;
            public string ReportedPath;
            public readonly List<InsertRequest> Inserts = new List<InsertRequest>();
            /// <summary>Inserts applied once because another one put the same text at the same place.</summary>
            public readonly List<string> MergeNotes = new List<string>();
            public Encoding Encoding;
            public bool HasBom;
            public string NewContent;
        }

        /// <summary>
        /// Applies an 'inserts' call: every path, anchor and final text is prepared for all files first, then each file is
        /// snapshotted and written once. A preparation error writes nothing; a write error reports what was written.
        /// </summary>
        private async Task<object> InsertManyAsync(Dictionary<string, object> parameters, object insertsObj, CancellationToken cancellationToken)
        {
            try
            {
                var (callNote, requests, error) = ExtractInserts(parameters, insertsObj);
                if (error != null)
                    return BatchError(error);

                var workspace = _workspace.Current;
                if (!workspace.IsOpen)
                    return BatchError(WorkspaceMessages.NothingOpen);

                string solutionDir = workspace.RootDirectory;

                var groups = new List<FileGroup>();
                var byPath = new Dictionary<string, FileGroup>(StringComparer.OrdinalIgnoreCase);

                foreach (InsertRequest request in requests)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    ToolPathResult resolved = await _toolPathResolver.ResolveAsync(
                        request.FilePath, $"{request.Label}.file_path", ToolPathKind.File, false, solutionDir, cancellationToken).ConfigureAwait(false);
                    if (!resolved.Success)
                        return PreparationFailure(resolved.Error, request, groups);

                    if (!byPath.TryGetValue(resolved.AbsolutePath, out FileGroup group))
                    {
                        group = new FileGroup { AbsolutePath = resolved.AbsolutePath, ReportedPath = request.FilePath };
                        if (_pathResolver.TryGetRelativePath(resolved.AbsolutePath, solutionDir, out string relativePath) && !string.IsNullOrEmpty(relativePath))
                            group.ReportedPath = relativePath;

                        byPath[resolved.AbsolutePath] = group;
                        groups.Add(group);
                    }

                    group.Inserts.Add(request);
                }

                foreach (FileGroup group in groups)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    InsertLinesBatchResponse prepareError = await PrepareGroupAsync(group, groups, cancellationToken).ConfigureAwait(false);
                    if (prepareError != null)
                        return prepareError;
                }

                var files = new List<InsertFileResult>(groups.Count);
                bool stopped = false;
                string stopReason = null;

                foreach (FileGroup group in groups)
                {
                    if (!stopped && cancellationToken.IsCancellationRequested)
                    {
                        stopped = true;
                        stopReason = CancelledBeforeWrite;
                    }

                    if (stopped)
                    {
                        files.Add(NotAttempted(group, stopReason));
                        continue;
                    }

                    InsertFileResult fileResult = await WriteGroupAsync(group, workspace.Kind, cancellationToken).ConfigureAwait(false);
                    files.Add(fileResult);

                    if (!fileResult.Written)
                    {
                        stopped = true;
                        stopReason = fileResult.Status == InsertFileResult.StatusNotAttempted
                            ? CancelledBeforeWrite
                            : $"Not attempted: '{group.ReportedPath}' of the same call could not be written.";
                    }
                }

                int writtenCount = files.Count(f => f.Written);
                bool allWritten = writtenCount == files.Count;

                var notes = new List<string>();
                if (!string.IsNullOrEmpty(callNote))
                    notes.Add(callNote);
                notes.AddRange(groups.SelectMany(g => g.MergeNotes));

                return new InsertLinesBatchResponse
                {
                    Success = allWritten,
                    PartialSuccess = !allWritten && writtenCount > 0 ? (bool?)true : null,
                    ErrorMessage = allWritten ? null : DescribeFailure(files),
                    Files = files,
                    Note = notes.Count == 0 ? null : string.Join(" ", notes)
                };
            }
            catch (OperationCanceledException)
            {
                return BatchError("Operation was cancelled. Nothing was written.");
            }
            catch (Exception ex)
            {
                InternalLogger.Error($"Error in {ToolName}", ex);
                return BatchError($"Error: {ex.Message}");
            }
        }

        /// <summary>
        /// Resolves, reads and matches one file of the batch without writing anything; the final text stays in memory.
        /// Null when the file is ready to be written, otherwise the answer that reports why the whole call writes nothing.
        /// </summary>
        private async Task<InsertLinesBatchResponse> PrepareGroupAsync(FileGroup group, List<FileGroup> allGroups, CancellationToken cancellationToken)
        {
            string content;
            Encoding encoding;
            bool hasBom;

            try
            {
                (content, encoding, hasBom) = await _fileSystem.ReadAllTextWithDetectedEncodingAsync(group.AbsolutePath, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return BatchError("Operation was cancelled. Nothing was written.");
            }
            catch (Exception ex)
            {
                InternalLogger.Error($"Error in {ToolName} while reading '{group.AbsolutePath}'", ex);
                return PreparationFailure($"Reading '{group.ReportedPath}' failed: {ex.Message}. Nothing was written.", null, allGroups,
                    cause: $"reading '{group.ReportedPath}' failed");
            }

            group.Encoding = encoding;
            group.HasBom = hasBom;

            string[] fileLines = LineSplitter.Split(content);
            var linesList = new List<string>(fileLines);

            foreach (InsertRequest insert in group.Inserts)
            {
                AnchorResolution resolution = ResolveInsertPosition(linesList, insert.RequestedPosition, insert.ExpectedLine);
                if (resolution.Error != null)
                {
                    if (resolution.ExpectedLineJsonEscaped)
                        LogJsonEscapedExpectedLine(group.AbsolutePath, resolution);

                    return PreparationFailure($"{insert.Label}: {resolution.Error}", insert, allGroups, resolution.Candidates, resolution.ExpectedLineJsonEscaped);
                }

                insert.AppliedPosition = resolution.Position;
                insert.AutoCorrected = resolution.AutoCorrected;
                insert.MatchedWithNormalization = resolution.MatchedWithNormalization;
                insert.Note = resolution.Note;
            }

            // One place, one text: the same text is applied once, different texts are a conflict the model must resolve.
            var kept = new List<InsertRequest>(group.Inserts.Count);
            foreach (InsertRequest insert in group.Inserts)
            {
                InsertRequest same = kept.FirstOrDefault(k => k.AppliedPosition == insert.AppliedPosition);
                if (same == null)
                {
                    kept.Add(insert);
                    continue;
                }

                if (!string.Equals(same.NewLines, insert.NewLines, StringComparison.Ordinal))
                {
                    return PreparationFailure(
                        $"{same.Label} and {insert.Label} insert different text after position {insert.AppliedPosition} of " +
                        $"'{group.ReportedPath}'. Merge their text into one insert. Nothing was written.",
                        insert, allGroups);
                }

                group.MergeNotes.Add($"{insert.Label} inserts the same text as {same.Label} after position {insert.AppliedPosition} " +
                                     $"of '{group.ReportedPath}' and was applied once.");
            }

            group.Inserts.Clear();
            group.Inserts.AddRange(kept);

            int maxPosition = group.Inserts.Max(i => i.AppliedPosition);
            long padding = (long)maxPosition - fileLines.Length;
            if (padding > LineMatcher.MaxPaddingLines)
            {
                InsertRequest farthest = group.Inserts.First(i => i.AppliedPosition == maxPosition);
                return PreparationFailure(
                    $"{farthest.Label}: position {maxPosition} is {padding} line(s) past the end of '{group.ReportedPath}', " +
                    $"which has {fileLines.Length} line(s); at most {LineMatcher.MaxPaddingLines} empty line(s) may be added. " +
                    "Re-read the file to get its real line numbers. Nothing was written.",
                    farthest, allGroups);
            }

            while (linesList.Count < maxPosition)
                linesList.Add("");

            int paddedCount = Math.Max(maxPosition, fileLines.Length);
            bool isAppendingToEnd = maxPosition >= paddedCount && paddedCount > 0;
            string separator = content.Contains("\r\n") ? "\r\n" : "\n";

            foreach (InsertRequest insert in group.Inserts.OrderByDescending(i => i.AppliedPosition))
            {
                string[] insertLines = LineSplitter.Split(insert.NewLines);
                insert.LinesInserted = insertLines.Length;
                linesList.InsertRange(insert.AppliedPosition, insertLines);
            }

            group.NewContent = LineSplitter.Join(separator, linesList, LineSplitter.HasTrailingEol(content) || isAppendingToEnd);
            return null;
        }

        /// <summary>
        /// Writes one prepared file: one snapshot, one write, one syntax check of the final text and one project note.
        /// Never throws, so a failure after earlier writes still returns a truthful answer.
        /// </summary>
        private async Task<InsertFileResult> WriteGroupAsync(FileGroup group, WorkspaceKind workspaceKind, CancellationToken cancellationToken)
        {
            // The snapshot only reads the file: when it fails, the file is still as it was.
            try
            {
                await _snapshotManager.SnapshotFileAsync(group.AbsolutePath, SnapshotChangeStatus.BeforeModify, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return NotAttempted(group, CancelledBeforeWrite);
            }
            catch (Exception ex)
            {
                InternalLogger.Error($"Error in {ToolName} while taking the snapshot of '{group.AbsolutePath}'", ex);
                string reason = (ex.Message ?? string.Empty).TrimEnd('.');
                return Failed(group, $"The snapshot before writing failed: {reason}. The file was not changed.");
            }

            try
            {
                await _fileSystem.WriteAllBytesWithEncodingAsync(group.AbsolutePath, group.NewContent, group.Encoding, group.HasBom, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return Failed(group, "The write was cancelled; re-read the file, it may be partly written.");
            }
            catch (Exception ex)
            {
                InternalLogger.Error($"Error in {ToolName} while writing '{group.AbsolutePath}'", ex);
                string reason = (ex.Message ?? string.Empty).TrimEnd('.');
                return Failed(group, $"Writing failed: {reason}. Re-read the file, it may be partly written.");
            }

            InsertFileResult result = Written(group);

            try
            {
                var checker = _syntaxFactory.GetChecker(group.AbsolutePath);
                if (checker != null && !checker.IsSyntaxValid(group.NewContent, out var errors))
                {
                    result.SyntaxErrors = errors.Select(e => $"{e.Id}: {e.GetMessage()}").ToArray();
                    InternalLogger.Info($"Syntax errors detected after insertion in {group.AbsolutePath}:\n" + string.Join("\n", result.SyntaxErrors));
                }

                result.Note = ProjectWriteGuard.Append(
                    result.Note,
                    await ProjectWriteGuard.NoteAfterWriteAsync(_projectReloader, group.AbsolutePath, workspaceKind, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"The syntax check or the project reload of the written file '{group.AbsolutePath}' failed", ex);
                result.Note = ProjectWriteGuard.Append(result.Note, "The file was written, but its syntax could not be checked: " + ex.Message);
            }

            return result;
        }

        private static InsertFileResult Written(FileGroup group)
        {
            return new InsertFileResult
            {
                FilePath = group.ReportedPath,
                Success = true,
                Status = InsertFileResult.StatusWritten,
                LinesInserted = group.Inserts.Sum(i => i.LinesInserted),
                Inserts = group.Inserts.Select(i => Describe(i, written: true)).ToList()
            };
        }

        private static InsertFileResult Failed(FileGroup group, string message)
        {
            return new InsertFileResult
            {
                FilePath = group.ReportedPath,
                Success = false,
                Status = InsertFileResult.StatusFailed,
                ErrorMessage = message,
                Inserts = group.Inserts.Select(i => Describe(i, written: false)).ToList()
            };
        }

        private static InsertFileResult NotAttempted(FileGroup group, string message)
        {
            return new InsertFileResult
            {
                FilePath = group.ReportedPath,
                Success = false,
                Status = InsertFileResult.StatusNotAttempted,
                ErrorMessage = message,
                Inserts = group.Inserts.Select(i => Describe(i, written: false)).ToList()
            };
        }

        /// <summary>What one insert of the batch did; <paramref name="written"/> keeps an unwritten file from claiming lines.</summary>
        private static InsertPlacement Describe(InsertRequest insert, bool written)
        {
            return new InsertPlacement
            {
                Index = insert.Index,
                TopLevel = insert.Index == null ? (bool?)true : null,
                Position = insert.RequestedPosition,
                AppliedPosition = insert.AutoCorrected ? (int?)insert.AppliedPosition : null,
                LinesInserted = written ? insert.LinesInserted : 0,
                AutoCorrected = insert.AutoCorrected ? (bool?)true : null,
                MatchedWithNormalization = insert.MatchedWithNormalization ? (bool?)true : null,
                Note = insert.Note
            };
        }

        /// <summary>
        /// Nothing was written: the answer names the insert that stopped the preparation and the files it had accepted.
        /// <paramref name="cause"/> replaces the insert in the file messages when no insert is to blame (a read error).
        /// </summary>
        private static InsertLinesBatchResponse PreparationFailure(
            string error, InsertRequest failed, List<FileGroup> groups, List<LineCandidate> candidates = null,
            bool expectedLineJsonEscaped = false, string cause = null)
        {
            string fileMessage = $"Not attempted: {cause ?? failed?.Label + " could not be applied"}, so no file was written.";

            return new InsertLinesBatchResponse
            {
                Success = false,
                ErrorMessage = error,
                FailedInsert = failed?.Label,
                Candidates = candidates,
                ExpectedLineJsonEscaped = expectedLineJsonEscaped ? (bool?)true : null,
                Files = groups == null
                    ? new List<InsertFileResult>()
                    : groups.Select(g => NotAttempted(g, fileMessage)).ToList()
            };
        }

        private static InsertLinesBatchResponse BatchError(string message)
        {
            return new InsertLinesBatchResponse { Success = false, ErrorMessage = message, Files = new List<InsertFileResult>() };
        }

        private static string DescribeFailure(List<InsertFileResult> files)
        {
            InsertFileResult failed = files.FirstOrDefault(f => f.Status == InsertFileResult.StatusFailed);
            var written = files.Where(f => f.Written).Select(f => f.FilePath).ToList();
            var notAttempted = files.Where(f => f.Status == InsertFileResult.StatusNotAttempted).Select(f => f.FilePath).ToList();

            // Without a failed file only a cancellation stopped the writes.
            var message = new StringBuilder(failed != null
                ? $"'{failed.FilePath}': {failed.ErrorMessage}"
                : "The call was cancelled.");

            if (written.Count > 0)
                message.Append(" Written: ").Append(string.Join(", ", written)).Append('.');
            if (notAttempted.Count > 0)
                message.Append(" Not attempted: ").Append(string.Join(", ", notAttempted)).Append('.');

            return message.ToString();
        }

        // ── Parsing and anchor resolution ─────────────────────────────────────

        /// <summary>Where one insert landed in the file as read, and how its expected_line was matched.</summary>
        private sealed class AnchorResolution
        {
            public int Position;
            public bool AutoCorrected;
            public bool MatchedWithNormalization;
            public string Note;
            public string Error;
            public bool IsMatchFailure;
            public List<LineCandidate> Candidates;

            /// <summary>Set when expected_line matched only after one level of JSON escaping was removed.</summary>
            public bool ExpectedLineJsonEscaped;

            /// <summary>Line the JSON-unescaped expected_line matches; 0 when not diagnosed.</summary>
            public int EscapedMatchLine;

            /// <summary>Column where the JSON-unescaped expected_line first differs from the file; null for a whole-line match.</summary>
            public int? EscapedMatchColumn;
        }

        /// <summary>
        /// Confirms one insert position against the file as read: the exact line at the position, a single match in the
        /// window (±50) or a single match after character normalization. expected_line is ignored when position is 0.
        /// </summary>
        private static AnchorResolution ResolveInsertPosition(List<string> linesList, int position, string expectedLine)
        {
            var resolution = new AnchorResolution { Position = position };

            if (string.IsNullOrEmpty(expectedLine) || position <= 0)
                return resolution;

            string[] expectedLines = LineSplitter.Split(expectedLine);
            if (expectedLines.Length != 1)
            {
                resolution.Error = $"expected_line must be a single line (got {expectedLines.Length}). Use replace_file_lines for a multi-line block.";
                return resolution;
            }

            string anchor = expectedLines[0];
            int originalPosition = position;

            int checkIdx = position - 1;
            if (checkIdx < linesList.Count && LineMatcher.LinesEqual(linesList[checkIdx], anchor))
                return resolution;

            List<int> matches = LineMatcher.FindMatches(linesList, anchor, position);

            if (matches.Count == 1)
            {
                resolution.Position = matches[0];
                resolution.AutoCorrected = matches[0] != originalPosition;
                return resolution;
            }

            if (matches.Count > 1)
            {
                resolution.Error = $"expected_line matches {matches.Count} locations. Re-read the file or use a more specific expected_line.";
                resolution.IsMatchFailure = true;
                resolution.Candidates = LineMatcher.BuildCandidates(linesList, matches);
                return resolution;
            }

            List<int> canonicalMatches = LineMatcher.FindMatchesCanonical(linesList, anchor, position);

            if (canonicalMatches.Count == 1)
            {
                resolution.Position = canonicalMatches[0];
                resolution.AutoCorrected = canonicalMatches[0] != originalPosition;
                resolution.MatchedWithNormalization = true;
                return resolution;
            }

            if (canonicalMatches.Contains(position))
            {
                resolution.MatchedWithNormalization = true;
                resolution.Note = $"expected_line also matches line(s) {string.Join(", ", canonicalMatches.Where(m => m != position))} " +
                                  $"(after character normalization); position {position} was used.";
                return resolution;
            }

            if (canonicalMatches.Count > 1)
            {
                resolution.Error = $"expected_line matches {canonicalMatches.Count} locations after character normalization. Re-read the file or use a more specific expected_line.";
                resolution.IsMatchFailure = true;
                resolution.Candidates = LineMatcher.BuildCandidates(linesList, canonicalMatches);
                return resolution;
            }

            AnchorResolution escaped = DiagnoseJsonEscapedExpectedLine(linesList, anchor, position);
            if (escaped != null)
                return escaped;

            string beyondEnd = position > linesList.Count
                ? $" Position {position} is past the end of the file, which has {linesList.Count} line(s)."
                : string.Empty;

            resolution.Error = $"expected_line not found.{beyondEnd} The file may have changed. Re-read the file.";
            resolution.IsMatchFailure = true;
            return resolution;
        }

        /// <summary>
        /// Diagnoses the "JSON escape confusion" failure of expected_line: the anchor matches the file, as a whole or up to a reported column, only after one level of JSON string escaping is removed.
        /// </summary>
        private static AnchorResolution DiagnoseJsonEscapedExpectedLine(List<string> linesList, string anchor, int position)
        {
            if (!JsonEscapes.TryUnescape(anchor, out string unescaped))
                return null;

            string[] unescapedLines = LineSplitter.Split(unescaped);
            if (unescapedLines.Length != 1)
                return null;

            string unescapedAnchor = unescapedLines[0];
            int foundLine = FindUnescapedAnchor(linesList, unescapedAnchor, position, out bool ambiguous);
            if (ambiguous)
                return null;

            if (foundLine > 0)
            {
                return new AnchorResolution
                {
                    Position = position,
                    IsMatchFailure = true,
                    ExpectedLineJsonEscaped = true,
                    EscapedMatchLine = foundLine,
                    Error = $"expected_line looks JSON-escaped: it matches line {foundLine} only after removing one level of escaping " +
                            "(\\\" -> \", \\\\ -> \\, \\n -> newline). Nothing was inserted. Resend expected_line AND new_lines as raw source text " +
                            "without JSON escaping; the candidate below is the real file text at that location.",
                    Candidates = LineMatcher.BuildCandidates(linesList, new List<int> { foundLine })
                };
            }

            JsonEscapePartialMatch partial = JsonEscapes.FindPartialMatch(linesList, anchor, unescaped, position, new[] { position });
            if (partial == null || partial.PastEndOfFile)
                return null;

            return new AnchorResolution
            {
                Position = position,
                IsMatchFailure = true,
                ExpectedLineJsonEscaped = true,
                EscapedMatchLine = partial.Line,
                EscapedMatchColumn = partial.Column,
                Error = $"expected_line looks JSON-escaped: after removing one level of escaping (\\\" -> \", \\\\ -> \\, \\n -> newline) " +
                        $"it matches line {partial.Line} up to column {partial.Column}, where the file has {partial.FileChar} and expected_line has {partial.UnescapedChar}. " +
                        "Nothing was inserted. Resend expected_line AND new_lines as raw source text without JSON escaping; the candidate below is the real file text at that location.",
                Candidates = LineMatcher.BuildCandidates(linesList, new List<int> { partial.Position })
            };
        }

        /// <summary>
        /// Finds the line the anchor matches after the escaping was removed, in the same passes as the anchor itself; returns 0 when it matches nothing, and sets <paramref name="ambiguous"/> when it matches several lines without the position among them.
        /// </summary>
        private static int FindUnescapedAnchor(List<string> linesList, string anchor, int position, out bool ambiguous)
        {
            ambiguous = false;

            if (position - 1 < linesList.Count && LineMatcher.LinesEqual(linesList[position - 1], anchor))
                return position;

            List<int> matches = LineMatcher.FindMatches(linesList, anchor, position);
            if (matches.Count > 1)
            {
                ambiguous = true;
                return 0;
            }
            if (matches.Count == 1)
                return matches[0];

            List<int> canonicalMatches = LineMatcher.FindMatchesCanonical(linesList, anchor, position);
            if (canonicalMatches.Count == 1)
                return canonicalMatches[0];

            if (canonicalMatches.Count > 1)
            {
                if (canonicalMatches.Contains(position))
                    return position;

                ambiguous = true;
                return 0;
            }

            return FindMatchIgnoringLeadingWhitespace(linesList, anchor, position, out ambiguous);
        }

        /// <summary>
        /// Finds the line the anchor equals with its leading whitespace ignored, at the position or as the single match in the window (±50), strict comparison first and canonical second; returns 0 when none or several, and sets <paramref name="ambiguous"/> when several.
        /// </summary>
        private static int FindMatchIgnoringLeadingWhitespace(List<string> linesList, string anchor, int position, out bool ambiguous)
        {
            ambiguous = false;

            int checkIdx = position - 1;
            if (checkIdx < linesList.Count && LineMatcher.LinesEqualIgnoringLeadingWhitespace(linesList[checkIdx], anchor))
                return position;

            List<int> matches = FindLinesInWindow(linesList, anchor, position, LineMatcher.LinesEqualIgnoringLeadingWhitespace);
            if (matches.Count == 1)
                return matches[0];
            if (matches.Count > 1)
            {
                ambiguous = true;
                return 0;
            }

            if (checkIdx < linesList.Count && LineMatcher.LinesEqualCanonicalIgnoringLeadingWhitespace(linesList[checkIdx], anchor))
                return position;

            matches = FindLinesInWindow(linesList, anchor, position, LineMatcher.LinesEqualCanonicalIgnoringLeadingWhitespace);
            if (matches.Count == 1)
                return matches[0];

            ambiguous = matches.Count > 1;
            return 0;
        }

        /// <summary>1-indexed line numbers in the window (±<see cref="LineMatcher.MaxSearchWindowLines"/>) of aroundLine whose line satisfies the comparison.</summary>
        private static List<int> FindLinesInWindow(List<string> linesList, string anchor, int aroundLine, Func<string, string, bool> equal)
        {
            int lower = Math.Max(0, aroundLine - 1 - LineMatcher.MaxSearchWindowLines);
            int upper = Math.Min(linesList.Count - 1, aroundLine - 1 + LineMatcher.MaxSearchWindowLines);
            var result = new List<int>();
            for (int i = lower; i <= upper; i++)
            {
                if (equal(linesList[i], anchor))
                    result.Add(i + 1);
            }
            return result;
        }

        /// <summary>Logs the JSON-escape diagnosis of expected_line with the file path, the line found and, for a partial match, the column where it first differs.</summary>
        private static void LogJsonEscapedExpectedLine(string absolutePath, AnchorResolution resolution)
        {
            string where = resolution.EscapedMatchColumn.HasValue
                ? $"line {resolution.EscapedMatchLine} column {resolution.EscapedMatchColumn.Value}"
                : $"line {resolution.EscapedMatchLine}";
            InternalLogger.Warn(
                $"insert_file_lines: expected_line for '{absolutePath}' looks JSON-escaped; it matches {where} after removing one level of escaping. Nothing written.");
        }

        /// <summary>
        /// Reads an 'inserts' call: an array of {file_path, position, new_lines, expected_line}, or such an array serialized
        /// into a string. A top-level insert joins the list first; without a top-level new_lines the other top-level fields
        /// are placeholders. Exact duplicates are kept once, and the limit counts what is left.
        /// </summary>
        internal static (string Note, List<InsertRequest> Inserts, string Error) ExtractInserts(
            Dictionary<string, object> parameters, object insertsObj)
        {
            if (parameters == null)
                return (null, null, "Parameters cannot be null.");

            string shapeError = $"Parameter '{InsertsParameter}' must be an array of objects {{file_path, position, new_lines, expected_line}}.";

            if (insertsObj is JValue scalar)
                insertsObj = scalar.Value;

            if (insertsObj is string text)
            {
                try
                {
                    insertsObj = ToolParameter.ParseJsonArray(text);
                }
                catch (JsonException)
                {
                    return (null, null, shapeError);
                }

                // The keys and markers of a serialized array were invisible to the guard that ran before parsing.
                string parsedRejection = PrunedContentGuard.ValidateValue(insertsObj);
                if (parsedRejection != null)
                    return (null, null, parsedRejection);
            }

            if (!(insertsObj is IEnumerable items) || insertsObj is string || insertsObj is JObject)
                return (null, null, shapeError);

            var entries = new List<(string Label, int? Index, Dictionary<string, object> Values)>();
            var notes = new List<string>();

            // A top-level new_lines is a single insert: it joins the list first, as the top-level edit of replace_file_lines.
            // Without it the other top-level fields are placeholders.
            if (HasTopLevelInsert(parameters))
            {
                entries.Add((TopLevelInsertLabel, null, new Dictionary<string, object>
                {
                    ["file_path"] = parameters.TryGetValue("file_path", out object f) ? f : null,
                    ["position"] = parameters.TryGetValue("position", out object p) ? p : null,
                    ["new_lines"] = parameters.TryGetValue("new_lines", out object n) ? n : null,
                    ["expected_line"] = parameters.TryGetValue("expected_line", out object e) ? e : null
                }));
            }
            else
            {
                var ignoredFields = SingleFormFields.Where(k => k != "new_lines" && !IsSinglePlaceholder(parameters, k)).ToList();
                if (ignoredFields.Count > 0)
                {
                    notes.Add($"The top-level {string.Join(", ", ignoredFields)} {Pluralizer.Pluralize(ignoredFields.Count, "was", "were")} ignored: " +
                              $"without a top-level new_lines there is no top-level insert, and every item of '{InsertsParameter}' names its own file_path, position and new_lines.");
                }
            }

            int index = 0;
            foreach (object item in items)
            {
                Dictionary<string, object> values;
                if (item is JObject obj)
                    values = obj.ToObject<Dictionary<string, object>>();
                else if (item is Dictionary<string, object> dict)
                    values = dict;
                else
                    return (null, null, $"Each item of '{InsertsParameter}' must be an object {{file_path, position, new_lines, expected_line}}.");

                entries.Add(($"{InsertsParameter}[{index}]", index, values));
                index++;
            }

            if (entries.Count == 0)
                return (null, null, $"Parameter '{InsertsParameter}' has no inserts.");

            var inserts = new List<InsertRequest>(entries.Count);
            foreach (var (label, itemIndex, values) in entries)
            {
                if (ToolParameter.ReadString(values, "file_path", out string filePath) != ParameterStatus.Valid || string.IsNullOrWhiteSpace(filePath))
                {
                    return (null, null, itemIndex == null
                        ? $"{label}: file_path is required with a top-level new_lines."
                        : $"{label}: file_path is required and must be a non-empty string. " +
                          $"Each item names its own file; the top-level file_path is not applied to the items.");
                }

                ParameterStatus positionStatus = ToolParameter.ReadInt(values, "position", out int position, 0, int.MaxValue);
                if (positionStatus == ParameterStatus.Missing || positionStatus == ParameterStatus.InvalidType)
                    return (null, null, $"{label}: position is required and must be an integer.");

                if (positionStatus == ParameterStatus.OutOfRange)
                    return (null, null, $"{label}: position must be >= 0.");

                if (ToolParameter.ReadString(values, "new_lines", out string newLines) != ParameterStatus.Valid)
                    return (null, null, $"{label}: new_lines is required and must be a string.");

                if (newLines.Length == 0)
                    return (null, null, $"{label}: new_lines must not be empty.");

                ParameterStatus expectedStatus = ToolParameter.ReadString(values, "expected_line", out string expected);
                if (expectedStatus == ParameterStatus.InvalidType)
                    return (null, null, $"{label}: expected_line must be a string.");

                string expectedLine = expectedStatus == ParameterStatus.Valid && expected.Length > 0 ? expected : null;

                InsertRequest duplicateOf = inserts.FirstOrDefault(i => i.RequestedPosition == position
                    && string.Equals(i.FilePath, filePath, StringComparison.Ordinal)
                    && string.Equals(i.NewLines, newLines, StringComparison.Ordinal)
                    && string.Equals(i.ExpectedLine, expectedLine, StringComparison.Ordinal));
                if (duplicateOf != null)
                {
                    notes.Add($"{label} repeats {duplicateOf.Label} (same file_path, position, new_lines and expected_line) and was applied once.");
                    continue;
                }

                inserts.Add(new InsertRequest
                {
                    Label = label,
                    Index = itemIndex,
                    FilePath = filePath,
                    RequestedPosition = position,
                    AppliedPosition = position,
                    NewLines = newLines,
                    ExpectedLine = expectedLine
                });
            }

            // Counted after exact duplicates are dropped: a repeated entry costs nothing to apply.
            if (inserts.Count > MaxInserts)
                return (null, null, $"At most {MaxInserts} inserts per call (got {inserts.Count}). Split them into several calls.");

            return (notes.Count == 0 ? null : string.Join(" ", notes), inserts, null);
        }

        /// <summary>
        /// True when the call carries a top-level insert: new_lines is present and not an empty string. Text of spaces or
        /// line breaks is content, as in an item and in the single call.
        /// </summary>
        private static bool HasTopLevelInsert(Dictionary<string, object> parameters)
        {
            if (!parameters.TryGetValue("new_lines", out object value))
                return false;

            value = ToolParameter.Unwrap(value);
            return value != null && !(value is string text && text.Length == 0);
        }

        /// <summary>True when the top-level field is absent, null or an empty string: a placeholder of the unused single form.</summary>
        private static bool IsPlaceholder(Dictionary<string, object> parameters, string key)
        {
            if (parameters == null || !parameters.TryGetValue(key, out object value) || ToolParameter.IsMissing(value))
                return true;

            return ToolParameter.Unwrap(value) is string text && string.IsNullOrWhiteSpace(text);
        }

        /// <summary><see cref="IsPlaceholder"/>, plus position=0: the default a model fills in for the unused single form.</summary>
        private static bool IsSinglePlaceholder(Dictionary<string, object> parameters, string key)
        {
            if (IsPlaceholder(parameters, key))
                return true;

            return key == "position" && ToolParameter.TryParseInt(parameters[key], out int position) && position == 0;
        }

        private (string filePath, int position, string newLines, string expectedLine,
            string error) ExtractAndValidateParameters(
                Dictionary<string, object> parameters)
        {
            if (parameters == null)
                return (null, 0, null, null, "Parameters cannot be null.");

            if (ToolParameter.ReadString(parameters, "file_path", out string filePath) != ParameterStatus.Valid)
                return (null, 0, null, null, "file_path parameter is required and must be a string.");

            ParameterStatus positionStatus = ToolParameter.ReadInt(parameters, "position", out int position, 0, int.MaxValue);
            if (positionStatus == ParameterStatus.Missing || positionStatus == ParameterStatus.InvalidType)
                return (null, 0, null, null, "position parameter is required and must be an integer.");

            if (ToolParameter.ReadString(parameters, "new_lines", out string newLines) != ParameterStatus.Valid)
                return (null, 0, null, null, "new_lines parameter is required and must be a string.");

            if (positionStatus == ParameterStatus.OutOfRange)
                return (null, 0, null, null, "position must be >= 0.");

            if (string.IsNullOrEmpty(newLines))
                return (null, 0, null, null, "new_lines must not be empty.");

            ParameterStatus expectedStatus = ToolParameter.ReadString(parameters, "expected_line", out string expected);
            if (expectedStatus == ParameterStatus.InvalidType)
                return (null, 0, null, null, "expected_line parameter must be a string.");

            string expectedLine = expectedStatus == ParameterStatus.Valid && expected.Length > 0 ? expected : null;

            return (filePath, position, newLines, expectedLine, null);
        }

        public string GetProcessingMessage(Dictionary<string, object> parameters)
        {
            object insertsObj = null;
            parameters?.TryGetValue(InsertsParameter, out insertsObj);
            if (!ToolParameter.IsMissing(insertsObj))
            {
                var (_, inserts, error) = ExtractInserts(parameters, insertsObj);
                if (error != null || inserts == null)
                    return "Inserting lines... ";

                int fileCount = inserts
                    .Select(i => i.FilePath.Replace('/', '\\'))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count();

                return $"Inserting {inserts.Count} {Pluralizer.Pluralize(inserts.Count, "insert", "inserts")} into " +
                       $"{fileCount} {Pluralizer.Pluralize(fileCount, "file", "files")}... ";
            }

            var filePath = parameters?.TryGetValue("file_path", out var f) == true ? f?.ToString() : "";
            var pos = parameters?.TryGetValue("position", out var p) == true ? p?.ToString() : "?";
            return $"Inserting lines after position {pos} in '{filePath}'... ";
        }

        public string GetCompletionMessage(object result)
        {
            if (result is InsertLinesBatchResponse batch)
                return DescribeBatch(batch);

            if (result is InsertLinesResponse response)
            {
                if (!response.Success)
                {
                    if (response.ExpectedLineJsonEscaped == true)
                        return "Lines not inserted: expected_line looks JSON-escaped.";

                    return response.IsMatchFailure
                        ? "Lines not inserted: expected_line did not match the file."
                        : $"Inserting lines failed: {response.ErrorMessage}";
                }

                string msg = $"{response.LinesInserted} {Pluralizer.Pluralize(response.LinesInserted, "line", "lines")} inserted";

                var notes = new List<string>();
                if (response.AutoCorrected == true)
                    notes.Add($"auto-corrected from position {response.OriginalPosition} to {response.AppliedPosition}");
                if (response.MatchedWithNormalization == true)
                    notes.Add("matched after character normalization");
                if (notes.Count > 0)
                    msg += " (" + string.Join(", ", notes) + ")";
                if (response.SyntaxErrors?.Length > 0)
                    msg += $" with {response.SyntaxErrors.Length} syntax {Pluralizer.Pluralize(response.SyntaxErrors.Length, "error", "errors")}";

                msg += ".";
                return msg;
            }
            return "Inserting lines finished.";
        }

        private static string DescribeBatch(InsertLinesBatchResponse batch)
        {
            var files = batch.Files ?? new List<InsertFileResult>();
            int written = files.Count(f => f.Written);

            if (written == 0)
            {
                return string.IsNullOrEmpty(batch.ErrorMessage)
                    ? "Lines not inserted."
                    : $"Lines not inserted: {batch.ErrorMessage}";
            }

            var placements = files.Where(f => f.Written).SelectMany(f => f.Inserts ?? new List<InsertPlacement>()).ToList();
            int lines = files.Where(f => f.Written).Sum(f => f.LinesInserted);

            string msg = (batch.Success ? "" : "Partial result: ") +
                         $"{placements.Count} {Pluralizer.Pluralize(placements.Count, "insert", "inserts")} applied to " +
                         $"{written} {Pluralizer.Pluralize(written, "file", "files")}, " +
                         $"{lines} {Pluralizer.Pluralize(lines, "line", "lines")} inserted";

            var notes = new List<string>();
            int corrected = placements.Count(p => p.AutoCorrected == true);
            if (corrected > 0)
                notes.Add($"{corrected} auto-corrected");

            int syntax = files.Where(f => f.Written).Sum(f => f.SyntaxErrors?.Length ?? 0);
            if (syntax > 0)
                notes.Add($"{syntax} syntax {Pluralizer.Pluralize(syntax, "error", "errors")}");

            int skipped = files.Count - written;
            if (skipped > 0)
                notes.Add($"{skipped} {Pluralizer.Pluralize(skipped, "file", "files")} not written");

            if (notes.Count > 0)
                msg += " (" + string.Join(", ", notes) + ")";

            return msg + ".";
        }

        private static InsertLinesResponse Error(string message)
        {
            return new InsertLinesResponse
            { Success = false, ErrorMessage = message };
        }

        /// <summary>
        /// The insert position could not be confirmed.
        /// </summary>
        private static InsertLinesResponse MatchFailure(
            string filePath, string message, List<LineCandidate> candidates = null, bool expectedLineJsonEscaped = false)
        {
            return new InsertLinesResponse
            {
                Success = false,
                FilePath = filePath,
                ErrorMessage = message,
                Candidates = candidates,
                IsMatchFailure = true,
                ExpectedLineJsonEscaped = expectedLineJsonEscaped ? (bool?)true : null
            };
        }
    }

    internal class InsertLinesResponse : IToolFileOpenResult
    {
        string IToolFileOpenResult.FileToOpen => FilePath;

        bool IToolFileOpenResult.WroteFile => Success;

        [JsonProperty("success")]
        public bool Success { get; set; }

        [JsonProperty("file_path")]
        public string FilePath { get; set; }

        [JsonProperty("error_message", NullValueHandling = NullValueHandling.Ignore)]
        public string ErrorMessage { get; set; }

        /// <summary>
        /// Set when the call failed only because the insert position could not be confirmed (the tool itself worked); used for the UI message.
        /// </summary>
        [JsonIgnore]
        internal bool IsMatchFailure { get; set; }

        [JsonProperty("lines_inserted")]
        public int LinesInserted { get; set; }

        [JsonProperty("syntax_errors", NullValueHandling = NullValueHandling.Ignore)]
        public string[] SyntaxErrors { get; set; }

        [JsonProperty("auto_corrected", NullValueHandling = NullValueHandling.Ignore)]
        public bool? AutoCorrected { get; set; }

        [JsonProperty("original_position", NullValueHandling = NullValueHandling.Ignore)]
        public int? OriginalPosition { get; set; }

        [JsonProperty("applied_position", NullValueHandling = NullValueHandling.Ignore)]
        public int? AppliedPosition { get; set; }

        [JsonProperty("matched_with_normalization", NullValueHandling = NullValueHandling.Ignore)]
        public bool? MatchedWithNormalization { get; set; }

        /// <summary>Set when expected_line did not match but matches, fully or up to a reported column, after removing one level of JSON escaping.</summary>
        [JsonProperty("expected_line_json_escaped", NullValueHandling = NullValueHandling.Ignore)]
        public bool? ExpectedLineJsonEscaped { get; set; }

        /// <summary>Set when expected_line matched several lines and the one at position was used: lists the others.</summary>
        [JsonProperty("note", NullValueHandling = NullValueHandling.Ignore)]
        public string Note { get; set; }

        [JsonProperty("candidates", NullValueHandling = NullValueHandling.Ignore)]
        public List<LineCandidate> Candidates { get; set; }
    }

    /// <summary>
    /// Response of an insert_file_lines call with 'inserts': one result per file, or the insert that stopped the call
    /// (then nothing was written).
    /// </summary>
    internal class InsertLinesBatchResponse : IToolFilesOpenResult
    {
        IReadOnlyList<string> IToolFilesOpenResult.FilesToOpen =>
            Files == null
                ? (IReadOnlyList<string>)Array.Empty<string>()
                : Files.Where(f => f.Written).Select(f => f.FilePath).ToList();

        [JsonProperty("success")]
        public bool Success { get; set; }

        /// <summary>Set when only some of the files were written.</summary>
        [JsonProperty("partial_success", NullValueHandling = NullValueHandling.Ignore)]
        public bool? PartialSuccess { get; set; }

        [JsonProperty("error_message", NullValueHandling = NullValueHandling.Ignore)]
        public string ErrorMessage { get; set; }

        /// <summary>The insert that stopped the call ("inserts[2]").</summary>
        [JsonProperty("failed_insert", NullValueHandling = NullValueHandling.Ignore)]
        public string FailedInsert { get; set; }

        /// <summary>Set when expected_line of the failed insert did not match but matches, fully or up to a reported column, after removing one level of JSON escaping.</summary>
        [JsonProperty("expected_line_json_escaped", NullValueHandling = NullValueHandling.Ignore)]
        public bool? ExpectedLineJsonEscaped { get; set; }

        /// <summary>What the call ignored: a placeholder top-level file_path.</summary>
        [JsonProperty("note", NullValueHandling = NullValueHandling.Ignore)]
        public string Note { get; set; }

        [JsonProperty("candidates", NullValueHandling = NullValueHandling.Ignore)]
        public List<LineCandidate> Candidates { get; set; }

        [JsonProperty("files")]
        public List<InsertFileResult> Files { get; set; }
    }

    /// <summary>Result of the inserts into one file of an 'inserts' call.</summary>
    internal class InsertFileResult
    {
        internal const string StatusWritten = "written";
        internal const string StatusFailed = "failed";
        internal const string StatusNotAttempted = "not_attempted";

        [JsonProperty("file_path")]
        public string FilePath { get; set; }

        [JsonProperty("success")]
        public bool Success { get; set; }

        /// <summary>"written", "failed" (this write failed) or "not_attempted" (an earlier file stopped the call).</summary>
        [JsonProperty("status")]
        public string Status { get; set; }

        [JsonProperty("lines_inserted")]
        public int LinesInserted { get; set; }

        [JsonProperty("syntax_errors", NullValueHandling = NullValueHandling.Ignore)]
        public string[] SyntaxErrors { get; set; }

        [JsonProperty("note", NullValueHandling = NullValueHandling.Ignore)]
        public string Note { get; set; }

        [JsonProperty("error_message", NullValueHandling = NullValueHandling.Ignore)]
        public string ErrorMessage { get; set; }

        [JsonProperty("inserts")]
        public List<InsertPlacement> Inserts { get; set; }

        [JsonIgnore]
        internal bool Written => string.Equals(Status, StatusWritten, StringComparison.Ordinal);
    }

    /// <summary>Where one item of 'inserts' landed in its file.</summary>
    internal class InsertPlacement
    {
        /// <summary>Index in 'inserts'; absent for the top-level insert.</summary>
        [JsonProperty("index", NullValueHandling = NullValueHandling.Ignore)]
        public int? Index { get; set; }

        [JsonProperty("top_level", NullValueHandling = NullValueHandling.Ignore)]
        public bool? TopLevel { get; set; }

        /// <summary>position as sent.</summary>
        [JsonProperty("position")]
        public int Position { get; set; }

        [JsonProperty("applied_position", NullValueHandling = NullValueHandling.Ignore)]
        public int? AppliedPosition { get; set; }

        /// <summary>Lines this insert writes; 0 when the file was not written.</summary>
        [JsonProperty("lines_inserted")]
        public int LinesInserted { get; set; }

        [JsonProperty("auto_corrected", NullValueHandling = NullValueHandling.Ignore)]
        public bool? AutoCorrected { get; set; }

        [JsonProperty("matched_with_normalization", NullValueHandling = NullValueHandling.Ignore)]
        public bool? MatchedWithNormalization { get; set; }

        /// <summary>Set when expected_line matched several lines and the one at position was used: lists the others.</summary>
        [JsonProperty("note", NullValueHandling = NullValueHandling.Ignore)]
        public string Note { get; set; }
    }
}
