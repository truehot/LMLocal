using LMLocal.Core.Models;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Abstractions;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Parameters;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations
{
    internal interface IReadFileLines : IBuiltInTool
    {
    }

    internal class ReadFileLines : IReadFileLines
    {
        private readonly IVsDependencies _vsDependencies;
        private readonly IPathResolver _pathResolver;
        private readonly IFileSystem _fileSystem;
        private readonly IMissingFileHint _missingFileHint;
        private readonly IToolPathResolver _toolPathResolver;

        internal const int MaxFiles = 20;

        /// <summary>Files up to this many lines report total_lines even when the read stops before the end (the rest is read only to count lines).</summary>
        internal const int MaxCountedLines = 20000;

        /// <summary>Lines read from start_line when end_line is omitted.</summary>
        internal const int DefaultWindowLines = 200;
        internal const string FilesParameter = "files";
        private const string StartLineDescription =
            "1-indexed start line (>= 1), or negative -N to read the last N lines of the file (e.g. -60). Optional, default 1.";

        private static readonly string EndLineDescription =
            $"Optional inclusive last line, at or after start_line. Defaults to start_line plus {DefaultWindowLines - 1}. Omit when start_line is negative.";

        public string ToolName => "read_file_lines";
        public ToolAccessLevel AccessLevel => ToolAccessLevel.ReadOnly;

        public ReadFileLines(IVsDependencies vsDependencies, IPathResolver pathResolver, IFileSystem fileSystem, IMissingFileHint missingFileHint = null, IToolPathResolver toolPathResolver = null)
        {
            _vsDependencies = vsDependencies ?? throw new ArgumentNullException(nameof(vsDependencies));
            _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
            _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
            _missingFileHint = missingFileHint ?? new MissingFileHint(pathResolver, fileSystem);
            _toolPathResolver = toolPathResolver ?? new ToolPathResolver(pathResolver, fileSystem, _missingFileHint);
        }

        public ToolDefinition GetToolInfo()
        {
            return new ToolDefinition
            {
                Name = ToolName,
                Description = "Read lines from files in the open solution. Set start_line and end_line if you know the line range. " +
                    "To read the last N lines of a file, set start_line to -N (e.g. start_line: -60) and omit end_line. " +
                    $"With positive start_line and no end_line, one call reads up to {DefaultWindowLines} lines. " +
                    $"When several ranges are known up front, read them in ONE call: one entry of files per range (up to {MaxFiles}), including different ranges of the same file or multiple files - do not send separate read_file_lines calls for them. " +
                    "Example: {\"files\":[{\"file_path\":\"a.cs\",\"start_line\":10,\"end_line\":40},{\"file_path\":\"a.cs\",\"start_line\":-60},{\"file_path\":\"b.cs\",\"start_line\":1,\"end_line\":30}]}. " +
                    "Split into several calls only when the limit is exceeded or a later range depends on an earlier result. " +
                    "The result contains [line_number, text] pairs and total_lines. Use the returned line numbers when citing source.",
                Parameters = new ToolParameters
                {
                    Type = "object",
                    Properties = new Dictionary<string, ToolDetails>
                    {
                        { "file_path", new ToolDetails { Type = "string", Description = "Relative path to the file. Required unless 'files' is passed." } },
                        { "start_line", new ToolDetails { Type = "integer", Description = StartLineDescription } },
                        { "end_line", new ToolDetails { Type = "integer", Description = EndLineDescription } },
                        {
                            FilesParameter, new ToolDetails
                            {
                                Type = "array",
                                Description = $"One entry per range: put every range known up front here, up to {MaxFiles}, including different ranges of the same file, instead of sending separate calls.",
                                Items = new ToolDetails
                                {
                                    Type = "object",
                                    Properties = new Dictionary<string, ToolDetails>
                                    {
                                        { "file_path", new ToolDetails { Type = "string", Description = "Relative path to the file." } },
                                        { "start_line", new ToolDetails { Type = "integer", Description = StartLineDescription } },
                                        { "end_line", new ToolDetails { Type = "integer", Description = EndLineDescription } }
                                    },
                                    Required = new List<string> { "file_path" }
                                }
                            }
                        }
                    },
                    Required = new List<string>()
                }
            };
        }

        public async Task<object> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken cancellationToken = default)
        {
            object filesObj = null;
            parameters?.TryGetValue(FilesParameter, out filesObj);
            if (ToolParameter.IsMissing(filesObj))
                return await ReadOneAsync(parameters, cancellationToken).ConfigureAwait(false);

            var (entries, error) = ExtractEntries(parameters, filesObj);
            if (error != null)
                return new ReadFilesResponse { Files = new List<FileLinesResponse>(), Success = false, ErrorMessage = error };

            var blocks = new List<FileLinesResponse>(entries.Count);
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                blocks.Add(await ReadOneAsync(entry, cancellationToken).ConfigureAwait(false));
            }

            bool any = blocks.Any(b => b.Success);
            return new ReadFilesResponse
            {
                Files = blocks,
                Success = any,
                ErrorMessage = any ? null : "No range was read: see error_message of each block."
            };
        }

        private async Task<FileLinesResponse> ReadOneAsync(Dictionary<string, object> parameters, CancellationToken cancellationToken)
        {
            try
            {
                var (filePath, startLine, endLine, error) = ExtractAndValidateParameters(parameters);

                if (!string.IsNullOrEmpty(error))
                    return Error(error, parameters?.TryGetValue("file_path", out var fp) == true ? fp?.ToString() : "");

                if (!_vsDependencies.IsSolutionOpen)
                    return Error("No solution is currently open.", filePath);

                string solutionDir = _vsDependencies.GetSolutionDirectory();
                ToolPathResult resolved = await _toolPathResolver.ResolveAsync(
                    filePath, "file_path", ToolPathKind.File, true, solutionDir, cancellationToken).ConfigureAwait(false);

                if (!resolved.Success)
                    return Error(resolved.Error, filePath);

                string absolutePath = resolved.AbsolutePath;
                string pathNote = resolved.Note;
                string relativePath = string.IsNullOrEmpty(resolved.RelativePath) ? absolutePath : resolved.RelativePath;

                if (!endLine.HasValue)
                {
                    var (tailLines, tailEnd) = await ReadTailLinesAsync(absolutePath, -startLine, cancellationToken).ConfigureAwait(false);
                    return new FileLinesResponse
                    {
                        Success = true,
                        FilePath = relativePath,
                        AbsolutePath = absolutePath,
                        Content = tailLines,
                        HasMoreResults = false,
                        TotalLines = tailEnd,
                        Note = pathNote
                    };
                }

                int lastLine = endLine.Value;
                int readEnd = lastLine == int.MaxValue ? int.MaxValue : lastLine + 1;

                var (lines, totalLines) = await _fileSystem
                    .ReadLinesRangeWithTotalAsync(absolutePath, startLine, readEnd, cancellationToken, MaxCountedLines)
                    .ConfigureAwait(false);

                bool hasMore = lines.Count > (lastLine - startLine + 1);
                if (hasMore && lines.Count > 0)
                    lines.RemoveAt(lines.Count - 1);

                return new FileLinesResponse
                {
                    Success = true,
                    FilePath = relativePath,
                    AbsolutePath = absolutePath,
                    Content = NumberLines(lines, startLine),
                    HasMoreResults = hasMore,
                    TotalLines = totalLines,
                    Note = pathNote
                };
            }
            catch (Exception ex)
            {
                return new FileLinesResponse
                {
                    Success = false,
                    ErrorMessage = ex.Message,
                    FilePath = parameters?.TryGetValue("file_path", out var fp) == true ? fp?.ToString() : "",
                    Content = null,
                    HasMoreResults = false
                };
            }
        }

        /// <summary>Reads the last <paramref name="tailCount"/> lines with their line numbers and counts every line of the file.</summary>
        private async Task<(List<FileLineEntry> Content, int TotalLines)> ReadTailLinesAsync(string absolutePath, int tailCount, CancellationToken cancellationToken)
        {
            var queue = new Queue<FileLineEntry>(Math.Min(tailCount, 256));
            int totalLines = 0;

            await _fileSystem.ReadLinesAsync(absolutePath, (lineNumber, text) =>
            {
                totalLines = lineNumber;
                if (queue.Count == tailCount)
                    queue.Dequeue();
                queue.Enqueue(new FileLineEntry { LineNumber = lineNumber, Text = text ?? string.Empty });
            }, cancellationToken).ConfigureAwait(false);

            return (new List<FileLineEntry>(queue), totalLines);
        }

        /// <summary>
        /// Reads 'files' (an array of range objects, or such an array serialized into a string).
        /// A top-level file_path, when also passed, becomes the first entry, unless it is empty, repeats a 'files' item, or names a 'files' file without start_line and end_line. Each entry is validated when it is read,
        /// so a bad entry fails only its own block.
        /// </summary>
        internal static (List<Dictionary<string, object>> Entries, string Error) ExtractEntries(Dictionary<string, object> parameters, object filesObj)
        {
            if (filesObj is JValue scalar)
                filesObj = scalar.Value;

            if (filesObj is string text)
            {
                try
                {
                    filesObj = ToolParameter.ParseJsonArray(text);
                }
                catch (JsonException)
                {
                    return (null, $"Parameter '{FilesParameter}' must be an array of objects {{file_path, start_line, end_line}}.");
                }
            }

            if (!(filesObj is IEnumerable items) || filesObj is string || filesObj is JObject)
                return (null, $"Parameter '{FilesParameter}' must be an array of objects {{file_path, start_line, end_line}}.");

            var entries = new List<Dictionary<string, object>>();
            foreach (object item in items)
            {
                Dictionary<string, object> entry;
                if (item is JObject obj)
                    entry = obj.ToObject<Dictionary<string, object>>();
                else if (item is Dictionary<string, object> dict)
                    entry = dict;
                else
                    return (null, $"Each item of '{FilesParameter}' must be an object {{file_path, start_line, end_line}}.");
                entries.Add(entry);
            }

            // A top-level range is skipped when its file_path is empty (a placeholder), it repeats a 'files' item, or it only names a 'files' file without bounds.
            if (parameters != null && parameters.TryGetValue("file_path", out object single) && !ToolParameter.IsMissing(single)
                && !(ToolParameter.Unwrap(single) is string blank && string.IsNullOrWhiteSpace(blank)))
            {
                var topLevel = new Dictionary<string, object>
                {
                    ["file_path"] = single,
                    ["start_line"] = parameters.TryGetValue("start_line", out object s) ? s : null,
                    ["end_line"] = parameters.TryGetValue("end_line", out object e) ? e : null
                };

                bool unbounded = IsAbsent(topLevel, "start_line") && IsAbsent(topLevel, "end_line");
                bool repeats = unbounded
                    ? entries.Any(entry => SamePath(entry, topLevel))
                    : entries.Any(entry => SameRange(entry, topLevel));
                if (!repeats)
                    entries.Insert(0, topLevel);
            }

            if (entries.Count == 0)
                return (null, $"Parameter '{FilesParameter}' has no entries.");
            if (entries.Count > MaxFiles)
                return (null, $"At most {MaxFiles} ranges per call (got {entries.Count}). Split them into several calls.");

            return (entries, null);
        }

        /// <summary>Same file_path (case-insensitive) and the same bounds; absent equals null.</summary>
        private static bool SameRange(Dictionary<string, object> a, Dictionary<string, object> b)
        {
            return SamePath(a, b)
                && SameBound(a, b, "start_line")
                && SameBound(a, b, "end_line");
        }

        /// <summary>Both bounds absent, or both read as the same integer; an unreadable bound (1.0, "x") never matches, so neither range is dropped.</summary>
        private static bool SameBound(Dictionary<string, object> a, Dictionary<string, object> b, string key)
        {
            bool aMissing = IsAbsent(a, key);
            bool bMissing = IsAbsent(b, key);
            if (aMissing || bMissing)
                return aMissing && bMissing;

            return ToolParameter.TryParseInt(a[key], out int aNumber)
                && ToolParameter.TryParseInt(b[key], out int bNumber)
                && aNumber == bNumber;
        }

        /// <summary>Both file_paths are strings and equal, case-insensitive, with '/' and '\' treated as equal.</summary>
        private static bool SamePath(Dictionary<string, object> a, Dictionary<string, object> b)
        {
            return ToolParameter.ReadString(a, "file_path", out string aPath) == ParameterStatus.Valid
                && ToolParameter.ReadString(b, "file_path", out string bPath) == ParameterStatus.Valid
                && string.Equals(aPath.Trim().Replace('\\', '/'), bPath.Trim().Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The key is absent, null or a JValue holding no value.</summary>
        private static bool IsAbsent(Dictionary<string, object> entry, string key) =>
            !entry.TryGetValue(key, out object value) || ToolParameter.IsMissing(value);

        public string GetProcessingMessage(Dictionary<string, object> parameters)
        {
            if (parameters == null) return "Reading lines of ''... ";

            parameters.TryGetValue(FilesParameter, out object filesObj);
            if (!ToolParameter.IsMissing(filesObj))
            {
                var (entries, error) = ExtractEntries(parameters, filesObj);
                if (error != null || entries == null)
                    return "Reading files... ";
                return "Reading " + string.Join(", ", entries.Select(DescribeRange)) + "... ";
            }

            var file = parameters.TryGetValue("file_path", out var f) ? f?.ToString() : "";
            long tailCount = TailCount(parameters);
            if (tailCount > 0)
                return $"Reading last {tailCount} {Pluralizer.Pluralize((int)Math.Min(tailCount, int.MaxValue), "line", "lines")} of '{file}'... ";

            return $"Reading lines {DisplayLines(parameters)} of '{file}'... ";
        }

        private static string DescribeRange(Dictionary<string, object> entry)
        {
            var file = entry.TryGetValue("file_path", out var f) ? f?.ToString() : "";
            long tailCount = TailCount(entry);
            return tailCount > 0 ? $"'{file}' last {tailCount}" : $"'{file}' {DisplayLines(entry)}";
        }

        /// <summary>Lines asked from the end of the file: a negative start_line without end_line gives -start_line, any other range 0.</summary>
        private static long TailCount(Dictionary<string, object> entry)
        {
            if (entry == null || !IsAbsent(entry, "end_line"))
                return 0;
            if (!entry.TryGetValue("start_line", out object rawStart) || ToolParameter.IsMissing(rawStart))
                return 0;

            return ToolParameter.TryParseInt(rawStart, out int start) && start < 0 ? -(long)start : 0;
        }

        /// <summary>The range as it will be read: omitted bounds show their defaults, unparsable ones show '?'.</summary>
        private static string DisplayLines(Dictionary<string, object> entry)
        {
            string start = "1";
            int startValue = 1;
            if (entry.TryGetValue("start_line", out object rawStart) && !ToolParameter.IsMissing(rawStart))
                start = ToolParameter.TryParseInt(rawStart, out startValue) ? startValue.ToString() : "?";

            if (!entry.TryGetValue("end_line", out object rawEnd) || ToolParameter.IsMissing(rawEnd))
                return start == "?" ? "?" : $"{start}-{Math.Min((long)startValue + DefaultWindowLines - 1, int.MaxValue)}";

            return $"{start}-{(ToolParameter.TryParseInt(rawEnd, out int endValue) ? endValue.ToString() : "?")}";
        }

        public string GetCompletionMessage(object result)
        {
            if (result is FileLinesResponse fileResult)
            {
                if (!fileResult.Success)
                    return $"Read lines failed: {fileResult.ErrorMessage}";

                var total = fileResult.Content?.Count ?? 0;
                return total > 0
                    ? $"Read {total} {Pluralizer.Pluralize(total, "line", "lines")}."
                    : "No lines found.";
            }

            if (result is ReadFilesResponse multi)
            {
                if (multi.Files == null || multi.Files.Count == 0)
                    return $"Read lines failed: {multi.ErrorMessage}";

                int ok = multi.Files.Count(b => b.Success);
                int lines = multi.Files.Where(b => b.Success).Sum(b => b.Content?.Count ?? 0);
                if (multi.Files.Count == 1)
                {
                    return ok == 1
                        ? $"Read {lines} {Pluralizer.Pluralize(lines, "line", "lines")} from 1 range."
                        : $"Read lines failed: {multi.Files[0].ErrorMessage}";
                }

                var message = $"Read {lines} {Pluralizer.Pluralize(lines, "line", "lines")} from {ok} of {multi.Files.Count} {Pluralizer.Pluralize(multi.Files.Count, "range", "ranges")}";
                int failed = multi.Files.Count - ok;
                if (failed > 0)
                    message += $" ({failed} failed: {multi.Files.First(b => !b.Success).ErrorMessage})";
                return message + ".";
            }

            return "Reading lines finished.";
        }

        /// <summary>
        /// Maps each raw line to a <see cref="FileLineEntry"/> carrying its 1-based line number and the exact raw line text (no prefix, no trailing newline).
        /// </summary>
        private static List<FileLineEntry> NumberLines(List<string> lines, int startLine)
        {
            var result = new List<FileLineEntry>(lines?.Count ?? 0);
            if (lines == null)
                return result;

            for (int i = 0; i < lines.Count; i++)
            {
                result.Add(new FileLineEntry
                {
                    LineNumber = startLine + i,
                    Text = lines[i] ?? string.Empty
                });
            }
            return result;
        }

        /// <summary>Validates one range; endLine is null when a negative start_line asks for the last lines of the file.</summary>
        private (string filePath, int startLine, int? endLine, string error) ExtractAndValidateParameters(
            Dictionary<string, object> parameters)
        {
            if (parameters == null)
                return (null, 0, null, "Parameters cannot be null.");

            if (ToolParameter.ReadString(parameters, "file_path", out string filePath) != ParameterStatus.Valid)
                return (null, 0, null, "file_path parameter is required and must be a string.");

            ParameterStatus startStatus = ToolParameter.ReadInt(parameters, "start_line", out int startLine, int.MinValue + 1, int.MaxValue);
            if (startStatus == ParameterStatus.InvalidType)
                return (null, 0, null, "start_line parameter must be an integer.");
            if (startStatus == ParameterStatus.Missing)
                startLine = 1;
            if (startStatus == ParameterStatus.OutOfRange || startLine == 0)
                return (null, 0, null, "start_line must be a non-zero integer (>= 1 from the start, or -N for the last N lines).");

            ParameterStatus endStatus = ToolParameter.ReadInt(parameters, "end_line", out int endLine, 1, int.MaxValue);
            if (endStatus == ParameterStatus.InvalidType)
                return (null, 0, null, "end_line parameter must be an integer.");

            if (startLine < 0)
            {
                if (endStatus != ParameterStatus.Missing)
                    return (null, 0, null, "end_line cannot be used with a negative start_line: omit end_line to read the last N lines (e.g. start_line: -60).");
                return (filePath, startLine, null, null);
            }

            if (endStatus == ParameterStatus.Missing)
                endLine = (int)Math.Min((long)startLine + DefaultWindowLines - 1, int.MaxValue);
            else if (endStatus == ParameterStatus.OutOfRange)
                return (null, 0, null, "end_line must be a positive integer (>= 1).");

            if (endLine < startLine)
            {
                long countedEnd = (long)startLine + endLine - 1;
                string hint = countedEnd <= int.MaxValue
                    ? $"to read {endLine} lines from line {startLine}, pass end_line {countedEnd}, or omit end_line."
                    : $"omit end_line to read from line {startLine}.";
                return (null, 0, null,
                    $"end_line must be greater than or equal to start_line (got start_line {startLine}, end_line {endLine}). " +
                    $"end_line is the last line number to read, not a line count: {hint}");
            }

            return (filePath, startLine, endLine, null);
        }

        private static FileLinesResponse Error(string message, string filePath = "")
        {
            return new FileLinesResponse
            {
                Success = false,
                ErrorMessage = message,
                FilePath = filePath,
                Content = null,
                HasMoreResults = false
            };
        }

        public class FileLinesResponse
        {
            [JsonProperty("file_path")]
            public string FilePath { get; set; }

            [JsonProperty("content")]
            public List<FileLineEntry> Content { get; set; }

            [JsonProperty("has_more_results")]
            public bool HasMoreResults { get; set; }

            /// <summary>
            /// Number of lines in the file; omitted for files longer than <see cref="MaxCountedLines"/> when the read stopped before the end.
            /// </summary>
            [JsonProperty("total_lines", NullValueHandling = NullValueHandling.Ignore)]
            public int? TotalLines { get; set; }

            [JsonProperty("success")]
            public bool Success { get; set; }

            [JsonProperty("error_message", NullValueHandling = NullValueHandling.Ignore)]
            public string ErrorMessage { get; set; }

            /// <summary>
            /// Set when the requested path did not exist and the only file of that name in the solution was read instead;
            /// <see cref="FilePath"/> is then the real path.
            /// </summary>
            [JsonProperty("note", NullValueHandling = NullValueHandling.Ignore)]
            public string Note { get; set; }

            /// <summary>
            /// Absolute on-disk path of the file that was read.
            /// </summary>
            [JsonIgnore]
            public string AbsolutePath { get; set; }
        }

        /// <summary>
        /// Response of a call with 'files': one <see cref="FileLinesResponse"/> block per entry, in request order.
        /// Success is true when at least one block was read.
        /// </summary>
        public class ReadFilesResponse
        {
            [JsonProperty("files")]
            public List<FileLinesResponse> Files { get; set; }

            [JsonProperty("success")]
            public bool Success { get; set; }

            [JsonProperty("error_message", NullValueHandling = NullValueHandling.Ignore)]
            public string ErrorMessage { get; set; }
        }

        /// <summary>
        /// One line of a read. Serialized as a pair of strings ["60","text"] to keep the response short.
        /// </summary>
        [JsonConverter(typeof(FileLineEntryConverter))]
        public class FileLineEntry
        {
            public int LineNumber { get; set; }

            public string Text { get; set; }
        }

        internal sealed class FileLineEntryConverter : JsonConverter<FileLineEntry>
        {
            public override void WriteJson(JsonWriter writer, FileLineEntry value, JsonSerializer serializer)
            {
                if (value == null)
                {
                    writer.WriteNull();
                    return;
                }

                writer.WriteStartArray();
                writer.WriteValue(value.LineNumber.ToString(System.Globalization.CultureInfo.InvariantCulture));
                writer.WriteValue(value.Text ?? string.Empty);
                writer.WriteEndArray();
            }

            public override FileLineEntry ReadJson(JsonReader reader, Type objectType, FileLineEntry existingValue, bool hasExistingValue, JsonSerializer serializer)
            {
                var token = JToken.Load(reader);
                return TryParse(token, out var entry) ? entry : null;
            }

            /// <summary>Reads a line in either form: ["60","text"] or {"line_number":60,"text":"text"}.</summary>
            internal static bool TryParse(JToken token, out FileLineEntry entry)
            {
                entry = null;
                if (token is JArray pair && pair.Count == 2
                    && int.TryParse(pair[0]?.ToString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int number))
                {
                    entry = new FileLineEntry { LineNumber = number, Text = pair[1]?.Type == JTokenType.Null ? string.Empty : pair[1]?.ToString() ?? string.Empty };
                    return true;
                }

                if (token is JObject obj && obj["line_number"] != null)
                {
                    entry = new FileLineEntry { LineNumber = obj["line_number"].Value<int>(), Text = obj["text"]?.Value<string>() ?? string.Empty };
                    return true;
                }

                return false;
            }
        }
    }
}
