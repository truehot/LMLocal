using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Persistence;

namespace LMLocal.Application.SubAgents.ReadRefs
{
    /// <summary>
    /// Outcome of expanding ref markers in a final answer.
    /// </summary>
    internal sealed class ReadExpandResult
    {
        public string Content { get; set; }

        /// <summary>Ref markers that were covered by the read ledger and expanded into real content.</summary>
        public int ExpandedRefCount { get; set; }

        /// <summary>Ref markers that were not covered by the ledger and were left as-is.</summary>
        public int UnresolvedRefCount { get; set; }

        /// <summary>Text of each unresolved marker, in answer order (one entry per <see cref="UnresolvedRefCount"/>).</summary>
        public List<string> UnresolvedRefs { get; } = new List<string>();

        /// <summary>Marker-like tokens that could not be parsed (diagnostics only; not part of the public contract).</summary>
        public int MalformedRefCount { get; set; }
    }

    /// <summary>
    /// Replaces ref markers (<c>@path:lines</c>) in a SubAgent final answer with the real file content.
    /// Neighbouring markers of one file merge into a single block, and lines already rendered earlier in the answer are not repeated.
    /// </summary>
    internal sealed class ReadRefExpander
    {
        private static readonly Regex BulletPrefix = new Regex(@"^\s*(?:[-*+]\s+)?$", RegexOptions.CultureInvariant);
        private static readonly Regex NumberedPrefix = new Regex(@"^\s*\d+[.)]\s+$", RegexOptions.CultureInvariant);

        // A whole line that holds nothing but a list bullet or a list number - the punctuation a marker-only answer may keep.
        private static readonly Regex ListPrefixOnly = new Regex(@"^(?:[-*+]|\d+[.)])$", RegexOptions.CultureInvariant);

        // A whole line that is only "[list prefix] path:line[,line...]" - a search marker without its leading '@'.
        private static readonly Regex BareSearchLocation = new Regex(
            @"^(?<prefix>[ \t]*(?:[-*+][ \t]+|\d+[.)][ \t]+)?)(?<path>[^\s""@:`*]+\.[A-Za-z0-9]+):(?<lines>\d+(?:,\d+)*)(?=[ \t]*\r?$)",
            RegexOptions.CultureInvariant | RegexOptions.Multiline);

        private readonly ReadLedger _ledger;
        private readonly SearchLedger _searchLedger;
        private readonly IFileSystem _fileSystem;

        public ReadRefExpander(ReadLedger ledger, IFileSystem fileSystem, SearchLedger searchLedger = null)
        {
            _ledger = ledger ?? throw new ArgumentNullException(nameof(ledger));
            _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
            _searchLedger = searchLedger;
        }

        /// <summary>A marker resolved against the read ledger: the file to read and the line ranges to render.</summary>
        private readonly struct ResolvedMarker
        {
            public ResolvedMarker(string absolutePath, string headerPath, IReadOnlyList<LineRange> ranges)
            {
                AbsolutePath = absolutePath;
                HeaderPath = headerPath;
                Ranges = ranges;
            }

            public string AbsolutePath { get; }

            public string HeaderPath { get; }

            public IReadOnlyList<LineRange> Ranges { get; }
        }

        public async Task<ReadExpandResult> ExpandAsync(string content, CancellationToken cancellationToken)
        {
            var result = new ReadExpandResult { Content = content };
            if (string.IsNullOrEmpty(content))
                return result;

            content = AddMissingSearchMarkerPrefixes(content);

            var markers = FileRefMarker.ParseAll(content, out int malformedRefCount);
            result.MalformedRefCount = malformedRefCount;
            if (result.MalformedRefCount > 0)
                InternalLogger.Debug($"ReadRefExpander: {result.MalformedRefCount} malformed ref-like token(s) in the final answer.");

            if (markers.Count == 0)
                return result;

            int maxUnreadLines = IsOnlyMarkers(content, markers) ? int.MaxValue : ReadLedger.MaxUnreadLines;

            var resolvedMarkers = new ResolvedMarker[markers.Count];
            for (int i = 0; i < markers.Count; i++)
                resolvedMarkers[i] = ResolveMarkerSafe(markers[i], content, maxUnreadLines);

            var shownByFile = new Dictionary<string, List<LineRange>>(StringComparer.OrdinalIgnoreCase);
            var sb = new StringBuilder(content.Length + 256);
            int cursor = 0;
            int index = 0;

            while (index < markers.Count)
            {
                var marker = markers[index];
                var resolved = resolvedMarkers[index];
                int last = index;
                string renderedGroup = null;
                if (resolved.AbsolutePath != null)
                {
                    last = GrowGroup(markers, resolvedMarkers, index, content, out var groupRanges);
                    renderedGroup = await RenderGroupSafeAsync(resolved, groupRanges, shownByFile, content, marker, cancellationToken).ConfigureAwait(false);
                }

                if (renderedGroup != null)
                {
                    sb.Append(content, cursor, marker.StartIndex - cursor);
                    sb.Append(renderedGroup);
                    result.ExpandedRefCount += last - index + 1;
                    cursor = markers[last].StartIndex + markers[last].Length;
                }
                else
                {
                    for (int i = index; i <= last; i++)
                    {
                        sb.Append(content, cursor, markers[i].StartIndex - cursor);
                        await AppendFallbackAsync(markers[i], content, result, sb, cancellationToken).ConfigureAwait(false);
                        cursor = markers[i].StartIndex + markers[i].Length;
                    }
                }

                index = last + 1;
            }

            sb.Append(content, cursor, content.Length - cursor);
            result.Content = sb.ToString();
            return result;
        }

        /// <summary>Resolves a marker against the read ledger; an empty <see cref="ResolvedMarker"/> when it is not covered or resolution failed.</summary>
        private ResolvedMarker ResolveMarkerSafe(FileRefMarker marker, string content, int maxUnreadLines)
        {
            try
            {
                return TryResolveMarker(marker, maxUnreadLines, out var resolved) ? resolved : default;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"ReadRefExpander: failed to expand ref '{content.Substring(marker.StartIndex, marker.Length)}'", ex);
                return default;
            }
        }

        /// <summary>Resolves every range of a marker against the read ledger; false when a range is not covered.</summary>
        private bool TryResolveMarker(FileRefMarker marker, int maxUnreadLines, out ResolvedMarker resolved)
        {
            resolved = default;
            string absolutePath = null;
            string headerPath = null;
            IReadOnlyList<LineRange> requested = marker.Ranges;
            if (marker.TailLines > 0)
            {
                if (!_ledger.TryGetTailRange(marker.Path, marker.TailLines, out var tailRange))
                    return false;

                InternalLogger.Info($"ReadRefExpander: tail '{marker.Path}:-{marker.TailLines}' -> {tailRange}");
                requested = new[] { tailRange };
            }

            var ranges = new List<LineRange>(requested.Count);
            for (int i = 0; i < requested.Count; i++)
            {
                if (!_ledger.TryResolve(marker.Path, requested[i], out var record, out var range, out var rule, maxUnreadLines) || string.IsNullOrEmpty(record.AbsolutePath))
                    return false;

                if (rule != ReadResolveRule.Covered)
                    InternalLogger.Info($"ReadRefExpander: {rule} '{marker.Path}:{requested[i]}' -> {range}");

                ranges.Add(range);
                if (absolutePath == null)
                    absolutePath = record.AbsolutePath;
                if (headerPath == null)
                    headerPath = string.IsNullOrEmpty(record.RelativePath) ? marker.Path : record.RelativePath;
            }

            if (absolutePath == null)
                return false;

            resolved = new ResolvedMarker(absolutePath, headerPath, ranges);
            return true;
        }

        /// <summary>
        /// Extends a group with the following markers of the same file that are separated only by list punctuation and whose every line touches the group's lines.
        /// A marker that would add a separate block ends the group, so blocks keep the order of the answer. Returns the group's sorted, merged ranges.
        /// </summary>
        private static int GrowGroup(IReadOnlyList<FileRefMarker> markers, ResolvedMarker[] resolvedMarkers, int index, string content, out List<LineRange> ranges)
        {
            ranges = MergeRanges(resolvedMarkers[index].Ranges);
            string fileKey = FileKey(resolvedMarkers[index]);
            int last = index;

            while (last + 1 < markers.Count)
            {
                var previous = markers[last];
                var next = resolvedMarkers[last + 1];
                if (next.AbsolutePath == null
                    || !string.Equals(FileKey(next), fileKey, StringComparison.OrdinalIgnoreCase)
                    || !IsListPunctuation(content, previous.StartIndex + previous.Length, markers[last + 1].StartIndex)
                    || !TouchesAll(ranges, MergeRanges(next.Ranges)))
                    break;

                var combined = new List<LineRange>(ranges);
                combined.AddRange(next.Ranges);
                ranges = MergeRanges(combined);
                last++;
            }

            return last;
        }

        private static string FileKey(ResolvedMarker resolved) => ReadLedger.Normalize(resolved.AbsolutePath);

        /// <summary>True when each of <paramref name="candidates"/> is adjacent to or overlaps one of <paramref name="ranges"/>.</summary>
        private static bool TouchesAll(List<LineRange> ranges, List<LineRange> candidates)
        {
            for (int c = 0; c < candidates.Count; c++)
            {
                bool touches = false;
                for (int r = 0; r < ranges.Count && !touches; r++)
                    touches = candidates[c].Start <= ranges[r].End + 1 && candidates[c].End >= ranges[r].Start - 1;

                if (!touches)
                    return false;
            }

            return true;
        }

        /// <summary>
        /// Renders the sorted, merged ranges of a marker or a marker group; ranges already shown earlier in the answer become a one-line notice, and only the new lines of a partly shown range are rendered.
        /// </summary>
        private async Task<string> RenderGroupSafeAsync(ResolvedMarker resolved, List<LineRange> merged, Dictionary<string, List<LineRange>> shownByFile, string content, FileRefMarker marker, CancellationToken cancellationToken)
        {
            try
            {
                string key = FileKey(resolved);
                if (!shownByFile.TryGetValue(key, out var shown))
                {
                    shown = new List<LineRange>();
                    shownByFile[key] = shown;
                }

                var sb = new StringBuilder();
                var renderedRanges = new List<LineRange>();

                for (int i = 0; i < merged.Count; i++)
                {
                    var range = merged[i];
                    var fresh = SubtractShown(shown, range);
                    if (fresh.Count == 0)
                    {
                        AppendItemSeparator(sb);
                        FileContentRenderer.AppendRefShownAboveLine(sb, resolved.HeaderPath, range.Start, range.End);
                        continue;
                    }

                    for (int f = 0; f < fresh.Count; f++)
                    {
                        var part = fresh[f];
                        var rawLines = await _fileSystem
                            .ReadLinesRangeAsync(resolved.AbsolutePath, part.Start, part.End, cancellationToken)
                            .ConfigureAwait(false);

                        var numbered = new List<NumberedLine>(rawLines?.Count ?? 0);
                        if (rawLines != null)
                        {
                            for (int n = 0; n < rawLines.Count; n++)
                                numbered.Add(new NumberedLine(part.Start + n, rawLines[n] ?? string.Empty));
                        }

                        AppendItemSeparator(sb);
                        FileContentRenderer.AppendRefContentBlock(sb, resolved.HeaderPath, part.Start, part.End, numbered);
                        renderedRanges.Add(part);
                    }
                }

                AddShown(shown, renderedRanges);
                return sb.ToString();
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"ReadRefExpander: failed to expand ref '{content.Substring(marker.StartIndex, marker.Length)}'", ex);
                return null;
            }
        }

        /// <summary>
        /// Renders a marker whose lines were returned by search_file_content as location lines with the exact matched text; short gaps are read from the file.
        /// </summary>
        private async Task<string> TryRenderSearchAsync(FileRefMarker marker, string content, CancellationToken cancellationToken)
        {
            if (_searchLedger == null || _searchLedger.Count == 0)
                return null;

            if (marker.TailLines > 0)
                return null;

            var lines = new List<SearchRecord>();
            for (int i = 0; i < marker.Ranges.Count; i++)
            {
                var range = marker.Ranges[i];
                if (_searchLedger.TryResolve(marker.Path, range, out var records))
                {
                    lines.AddRange(records);
                    continue;
                }

                var resolved = await ResolveSearchRangeWithGapsAsync(marker, range, cancellationToken).ConfigureAwait(false);
                if (resolved == null)
                    return null;
                lines.AddRange(resolved);
            }

            if (lines.Count == 0)
                return null;

            string separator = BuildSeparator(content, marker.StartIndex);
            var sb = new StringBuilder();
            for (int i = 0; i < lines.Count; i++)
            {
                if (i > 0)
                    sb.Append(separator);
                FileContentRenderer.AppendSearchLocation(sb, lines[i].RelativePath, lines[i].LineNumber, lines[i].Text);
            }

            return sb.ToString();
        }

        /// <summary>Lines of a range with its short gaps read from the file; null when the range cannot be resolved.</summary>
        private async Task<List<SearchRecord>> ResolveSearchRangeWithGapsAsync(FileRefMarker marker, LineRange range, CancellationToken cancellationToken)
        {
            if (!_searchLedger.TryResolveWithGaps(marker.Path, range, out var records, out var gaps))
                return null;

            if (records.Count == 0)
                return null;

            var texts = new Dictionary<int, string>(range.End - range.Start + 1);
            foreach (var record in records)
                texts[record.LineNumber] = record.Text;

            if (gaps.Count > 0)
            {
                string absolutePath = _searchLedger.GetAbsolutePath(marker.Path);
                if (string.IsNullOrEmpty(absolutePath))
                    return null;

                foreach (var gap in gaps)
                {
                    var gapLines = await _fileSystem.ReadLinesRangeAsync(absolutePath, gap.Start, gap.End, cancellationToken).ConfigureAwait(false);
                    if (gapLines == null)
                        return null;

                    for (int i = 0; i < gapLines.Count; i++)
                        texts[gap.Start + i] = (gapLines[i] ?? string.Empty).Trim();
                }
            }

            string relativePath = records[0].RelativePath;
            var resolved = new List<SearchRecord>(range.End - range.Start + 1);
            for (int line = range.Start; line <= range.End; line++)
            {
                if (!texts.TryGetValue(line, out string text))
                    return null;

                resolved.Add(new SearchRecord(relativePath, line, text));
            }

            return resolved;
        }

        private async Task<string> TryRenderSearchSafeAsync(FileRefMarker marker, string content, CancellationToken cancellationToken)
        {
            try
            {
                return await TryRenderSearchAsync(marker, content, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"ReadRefExpander: failed to expand ref '{content.Substring(marker.StartIndex, marker.Length)}'", ex);
                return null;
            }
        }

        /// <summary>Renders a marker that could not be expanded as file content from the search ledger, or keeps it unresolved.</summary>
        private async Task AppendFallbackAsync(FileRefMarker marker, string content, ReadExpandResult result, StringBuilder sb, CancellationToken cancellationToken)
        {
            string renderedSearch = await TryRenderSearchSafeAsync(marker, content, cancellationToken).ConfigureAwait(false);
            if (renderedSearch != null)
            {
                sb.Append(renderedSearch);
                result.ExpandedRefCount++;
                return;
            }

            AppendUnresolved(content, marker, result, sb);
        }

        /// <summary>Counts the marker as unresolved and writes it back unchanged.</summary>
        private static void AppendUnresolved(string content, FileRefMarker marker, ReadExpandResult result, StringBuilder sb)
        {
            string markerText = content.Substring(marker.StartIndex, marker.Length);
            result.UnresolvedRefCount++;
            result.UnresolvedRefs.Add(markerText);
            InternalLogger.Warn($"ReadRefExpander: unresolved ref '{markerText}'");
            sb.Append(content, marker.StartIndex, marker.Length);
        }

        /// <summary>Models sometimes drop the leading <c>@</c> and write a bare <c>path:line</c> list item.</summary>
        private string AddMissingSearchMarkerPrefixes(string content)
        {
            if (_searchLedger == null || _searchLedger.Count == 0)
                return content;

            return BareSearchLocation.Replace(content, m =>
            {
                string path = m.Groups["path"].Value;
                foreach (var part in m.Groups["lines"].Value.Split(','))
                {
                    if (!int.TryParse(part, out int line) || !_searchLedger.TryResolve(path, new LineRange(line, line), out _))
                        return m.Value;
                }

                return m.Groups["prefix"].Value + "@" + path + ":" + m.Groups["lines"].Value;
            });
        }

        /// <summary>True when the answer holds nothing but ref markers and list punctuation, so no prose describes lines that were never read.</summary>
        private static bool IsOnlyMarkers(string content, IReadOnlyList<FileRefMarker> markers)
        {
            int cursor = 0;
            for (int i = 0; i < markers.Count; i++)
            {
                var marker = markers[i];
                if (!IsListPunctuation(content, cursor, marker.StartIndex))
                    return false;

                cursor = marker.StartIndex + marker.Length;
            }

            return IsListPunctuation(content, cursor, content.Length);
        }

        /// <summary>Checks that content[start..end) holds only whitespace, commas and list bullets or numbers, one item per line.</summary>
        private static bool IsListPunctuation(string content, int start, int end)
        {
            int lineStart = start;
            for (int i = start; i <= end; i++)
            {
                if (i < end && content[i] != '\n')
                    continue;

                string line = content.Substring(lineStart, i - lineStart).Trim().Trim(',').Trim();
                if (line.Length > 0 && !ListPrefixOnly.IsMatch(line))
                    return false;

                lineStart = i + 1;
            }

            return true;
        }

        /// <summary>Sorts ranges and merges adjacent or overlapping ones.</summary>
        private static List<LineRange> MergeRanges(IReadOnlyList<LineRange> ranges)
        {
            var sorted = new List<LineRange>(ranges);
            sorted.Sort((a, b) => a.Start.CompareTo(b.Start));

            var merged = new List<LineRange>(sorted.Count);
            for (int i = 0; i < sorted.Count; i++)
            {
                var range = sorted[i];
                if (merged.Count > 0 && range.Start <= merged[merged.Count - 1].End + 1)
                {
                    var previous = merged[merged.Count - 1];
                    if (range.End > previous.End)
                        merged[merged.Count - 1] = new LineRange(previous.Start, range.End);
                    continue;
                }

                merged.Add(range);
            }

            return merged;
        }

        /// <summary>Parts of <paramref name="range"/> not yet rendered; <paramref name="shown"/> is sorted and merged.</summary>
        private static List<LineRange> SubtractShown(List<LineRange> shown, LineRange range)
        {
            var parts = new List<LineRange>();
            int start = range.Start;
            for (int i = 0; i < shown.Count; i++)
            {
                var part = shown[i];
                if (part.End < start)
                    continue;
                if (part.Start > range.End)
                    break;
                if (part.Start > start)
                    parts.Add(new LineRange(start, part.Start - 1));

                start = part.End + 1;
                if (start > range.End)
                    break;
            }

            if (start <= range.End)
                parts.Add(new LineRange(start, range.End));

            return parts;
        }

        /// <summary>Records newly rendered ranges as shown, keeping the list sorted and merged.</summary>
        private static void AddShown(List<LineRange> shown, List<LineRange> ranges)
        {
            if (ranges.Count == 0)
                return;

            var combined = new List<LineRange>(shown.Count + ranges.Count);
            combined.AddRange(shown);
            combined.AddRange(ranges);
            shown.Clear();
            shown.AddRange(MergeRanges(combined));
        }

        private static void AppendItemSeparator(StringBuilder sb)
        {
            if (sb.Length > 0)
                sb.Append('\n');
        }

        private static string BuildSeparator(string content, int markerStart)
        {
            int lineStart = markerStart > 0 ? content.LastIndexOf('\n', markerStart - 1) + 1 : 0;
            string before = content.Substring(lineStart, markerStart - lineStart);

            if (BulletPrefix.IsMatch(before))
                return "\n" + before;
            if (NumberedPrefix.IsMatch(before))
                return "\n" + new string(' ', before.Length);
            return "; ";
        }
    }
}
