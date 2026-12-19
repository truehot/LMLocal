using System;
using System.Collections.Generic;
using System.IO;

namespace LMLocal.Application.SubAgents.ReadRefs
{
    /// <summary>
    /// A single search_file_content line that was returned to the model, with its text exactly as the tool returned it.
    /// </summary>
    internal readonly struct SearchRecord
    {
        public SearchRecord(string relativePath, int lineNumber, string text, string absolutePath = null)
        {
            RelativePath = relativePath ?? string.Empty;
            LineNumber = lineNumber;
            Text = text ?? string.Empty;
            AbsolutePath = absolutePath ?? string.Empty;
        }

        public string RelativePath { get; }

        public int LineNumber { get; }

        public string Text { get; }

        /// <summary>Empty when the tool result did not carry it.</summary>
        public string AbsolutePath { get; }
    }

    /// <summary>
    /// Per-run ledger of the search_file_content lines that were actually returned to the model.
    /// </summary>
    internal sealed class SearchLedger
    {
        /// <summary>Most missing lines inside a marker range that may be read from the file.</summary>
        public const int MaxGapLines = 10;

        private readonly Dictionary<string, SearchRecord> _records = new Dictionary<string, SearchRecord>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _relativePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _absolutePaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public int Count => _records.Count;

        public void Add(SearchRecord record)
        {
            if (string.IsNullOrEmpty(record.RelativePath) || record.LineNumber < 1)
                return;

            _records[Key(record.RelativePath, record.LineNumber)] = record;
            string normalized = ReadLedger.Normalize(record.RelativePath);
            _relativePaths.Add(normalized);
            if (!string.IsNullOrEmpty(record.AbsolutePath))
                _absolutePaths[normalized] = record.AbsolutePath;
        }

        /// <summary>
        /// Resolves every line of <paramref name="range"/>; succeeds only when each line was returned by a search.
        /// </summary>
        public bool TryResolve(string path, LineRange range, out IReadOnlyList<SearchRecord> records)
        {
            records = null;
            if (string.IsNullOrEmpty(path) || !range.IsValid)
                return false;

            path = ToRecordedPath(ReadLedger.Normalize(path));

            var list = new List<SearchRecord>(range.End - range.Start + 1);
            for (int line = range.Start; line <= range.End; line++)
            {
                if (!_records.TryGetValue(Key(path, line), out var record))
                    return false;
                list.Add(record);
            }

            records = list;
            return true;
        }

        /// <summary>Resolves a range whose first and last lines were returned by a search; <paramref name="gaps"/> holds its missing lines, at most <see cref="MaxGapLines"/>.</summary>
        public bool TryResolveWithGaps(string path, LineRange range, out IReadOnlyList<SearchRecord> records, out IReadOnlyList<LineRange> gaps)
        {
            records = null;
            gaps = null;
            if (string.IsNullOrEmpty(path) || !range.IsValid)
                return false;

            string normalized = ToRecordedPath(ReadLedger.Normalize(path));
            if (!_records.TryGetValue(Key(normalized, range.Start), out _) || !_records.TryGetValue(Key(normalized, range.End), out _))
                return false;

            var found = new List<SearchRecord>(range.End - range.Start + 1);
            var missing = new List<LineRange>();
            int gapStart = 0;
            int gapEnd = 0;
            int missingCount = 0;

            for (int line = range.Start; line <= range.End; line++)
            {
                if (_records.TryGetValue(Key(normalized, line), out var record))
                {
                    if (gapStart > 0)
                    {
                        missing.Add(new LineRange(gapStart, gapEnd));
                        gapStart = 0;
                    }

                    found.Add(record);
                    continue;
                }

                missingCount++;
                if (missingCount > MaxGapLines)
                    return false;

                if (gapStart == 0)
                    gapStart = line;
                gapEnd = line;
            }

            if (gapStart > 0)
                missing.Add(new LineRange(gapStart, gapEnd));

            records = found;
            gaps = missing;
            return true;
        }

        public string GetAbsolutePath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return null;

            string normalized = ToRecordedPath(ReadLedger.Normalize(path));
            if (_absolutePaths.TryGetValue(normalized, out string absolute) && !string.IsNullOrEmpty(absolute))
                return absolute;

            return Path.IsPathRooted(path) ? path : null;
        }

        /// <summary>
        /// Maps an absolute marker path (subagents copy the full path from their task) to the recorded solution-relative path it ends with; the longest match wins.
        /// </summary>
        private string ToRecordedPath(string normalizedPath)
        {
            bool rooted = (normalizedPath.Length > 2 && normalizedPath[1] == ':') || normalizedPath.StartsWith("\\", StringComparison.Ordinal);
            if (!rooted || _relativePaths.Contains(normalizedPath))
                return normalizedPath;

            string best = null;
            foreach (string relative in _relativePaths)
            {
                if (normalizedPath.Length > relative.Length
                    && normalizedPath[normalizedPath.Length - relative.Length - 1] == '\\'
                    && normalizedPath.EndsWith(relative, StringComparison.OrdinalIgnoreCase)
                    && (best == null || relative.Length > best.Length))
                    best = relative;
            }

            return best ?? normalizedPath;
        }

        private static string Key(string path, int line) => ReadLedger.Normalize(path) + "|" + line;
    }
}
