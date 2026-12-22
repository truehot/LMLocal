using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Persistence;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.FileContent
{
    /// <summary>Matches of one search text in the scanned files.</summary>
    internal sealed class TermScanResult
    {
        public string Term { get; set; }

        /// <summary>Files with matches; ranked (score, match count, path) when ranking was requested.</summary>
        public List<SearchResult> Results { get; set; }

        /// <summary>Set when the literal text had no matches and the OR-split / unquoted fallback was searched.</summary>
        public string FallbackNote { get; set; }
    }

    /// <summary>
    /// Literal content search of several texts in one pass over the files. Each text is matched, ranked and
    /// falls back (<see cref="SearchQueryFallback"/>) on its own, exactly as a search for that text alone.
    /// </summary>
    internal static class ContentTermScanner
    {
        /// <summary>Most lines between two match windows that are still merged into one hunk.</summary>
        internal const int HunkGapAllowance = 2;

        public static async Task<List<TermScanResult>> ScanAsync(
            IFileSystem fileSystem,
            IReadOnlyList<string> absolutePaths,
            IReadOnlyList<string> terms,
            bool needRanking,
            Func<string, string> toRelativePath,
            CancellationToken cancellationToken,
            int contextLines = 0)
        {
            var states = terms.Select(t => new TermState(t, needRanking, contextLines)).ToList();

            foreach (var absolutePath in absolutePaths)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    string extension = Path.GetExtension(absolutePath);
                    foreach (var state in states)
                        state.BeginFile();

                    int totalLines = 0;
                    await fileSystem.ReadLinesAsync(absolutePath, (lineNumber, line) =>
                    {
                        totalLines = lineNumber;
                        foreach (var state in states)
                            state.MatchLine(lineNumber, line, extension);
                    }, cancellationToken).ConfigureAwait(false);

                    string relativePath = null;
                    foreach (var state in states)
                    {
                        if (state.FileHasMatches)
                            state.EndFile(relativePath ?? (relativePath = toRelativePath(absolutePath)), absolutePath, totalLines);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    InternalLogger.Warn($"SearchInSolution: error reading '{absolutePath}'", ex);
                }
            }

            return states.Select(s => s.ToResult()).ToList();
        }

        private static int ComputeScore(int matchCount, int exactWordCount, int declarationWeightSum)
        {
            return matchCount + exactWordCount * DeclarationWeights.ExactWordBonus + declarationWeightSum;
        }

        /// <summary>Per-text search state across files: literal matches, and fallback matches while no literal match exists.</summary>
        private sealed class TermState
        {
            private readonly string _term;
            private readonly bool _needRanking;
            private readonly int _contextLines;
            private readonly bool _isIdentifier;
            private readonly SearchQueryFallback _fallback;
            private readonly bool _hasFallback;
            private readonly Dictionary<string, bool> _fallbackIsIdentifier;
            private readonly List<SearchResult> _literalResults = new List<SearchResult>();
            private readonly List<SearchResult> _fallbackResults = new List<SearchResult>();
            private FileMatchAccumulator _literal;
            private FileMatchAccumulator _fallbackAcc;

            public TermState(string term, bool needRanking, int contextLines)
            {
                _term = term;
                _needRanking = needRanking;
                _contextLines = Math.Max(0, contextLines);
                _isIdentifier = QueryClassifier.IsIdentifierQuery(term);
                _fallback = SearchQueryFallback.Create(term);
                _hasFallback = _fallback.HasTerms;
                _fallbackIsIdentifier = _fallback.Terms.ToDictionary(t => t, QueryClassifier.IsIdentifierQuery, StringComparer.OrdinalIgnoreCase);
            }

            public bool FileHasMatches => (_literal != null && _literal.Count > 0) || (_fallbackAcc != null && _fallbackAcc.Count > 0);

            public void BeginFile()
            {
                // Context needs the lines before the first match.
                _literal = _contextLines > 0 ? new FileMatchAccumulator(_needRanking, _contextLines) : null;
                _fallbackAcc = _contextLines > 0 ? new FileMatchAccumulator(_needRanking, _contextLines) : null;
            }

            public void MatchLine(int lineNumber, string line, string extension)
            {
                var m = ContentSearchMatcher.Match(line, _term, extension, _needRanking && _isIdentifier, _needRanking);
                if (m.IsMatch)
                    (_literal ?? (_literal = new FileMatchAccumulator(_needRanking, _contextLines))).Add(lineNumber, line, m, null);
                else if (_literal is object)
                    _literal.ObserveLine(lineNumber, line);

                if (!_hasFallback || _literalResults.Count > 0 || (_literal != null && _literal.Count > 0))
                    return;

                string term = _fallback.FindTerm(line, out int index);
                if (term == null)
                {
                    _fallbackAcc?.ObserveLine(lineNumber, line);
                    return;
                }

                // The term starts at the position the fallback search already found, so the line is not searched twice.
                var fm = ContentSearchMatcher.MatchAt(line, term, index, extension, _needRanking && _fallbackIsIdentifier[term], _needRanking);
                if (fm.IsMatch)
                    (_fallbackAcc ?? (_fallbackAcc = new FileMatchAccumulator(_needRanking, _contextLines))).Add(lineNumber, line, fm, term);
                else
                    _fallbackAcc?.ObserveLine(lineNumber, line);
            }

            public void EndFile(string relativePath, string absolutePath, int totalLines)
            {
                if (_literal != null && _literal.Count > 0)
                {
                    _literalResults.Add(_literal.ToResult(relativePath, absolutePath, totalLines));
                    // A literal match anywhere makes the fallback unused for this text, so its matches collected so far are dropped.
                    _fallbackAcc = null;
                    _fallbackResults.Clear();
                    return;
                }

                if (_literalResults.Count == 0 && _fallbackAcc != null && _fallbackAcc.Count > 0)
                    _fallbackResults.Add(_fallbackAcc.ToResult(relativePath, absolutePath, totalLines));
            }

            public TermScanResult ToResult()
            {
                var results = _literalResults;
                string note = null;
                if (_literalResults.Count == 0 && _hasFallback)
                {
                    results = _fallbackResults;
                    note = _fallback.BuildNote(_fallbackResults.Sum(r => r.MatchCount));
                }

                if (_needRanking)
                {
                    results.Sort((a, b) =>
                    {
                        int c = b.Score.CompareTo(a.Score);
                        if (c != 0) return c;
                        c = b.MatchCount.CompareTo(a.MatchCount);
                        if (c != 0) return c;
                        return string.CompareOrdinal(a.FilePath, b.FilePath);
                    });
                }

                return new TermScanResult { Term = _term, Results = results, FallbackNote = note };
            }
        }

        /// <summary>Collects the matches of one file, their ranking inputs and the context hunks.</summary>
        private sealed class FileMatchAccumulator
        {
            private readonly bool _needRanking;
            private readonly int _contextLines;
            private readonly List<SearchMatch> _matches = new List<SearchMatch>();
            private readonly List<SearchHunk> _hunks = new List<SearchHunk>();
            private readonly List<KeyValuePair<int, string>> _leading = new List<KeyValuePair<int, string>>();
            private readonly List<KeyValuePair<int, string>> _gap = new List<KeyValuePair<int, string>>();
            private SearchHunk _open;
            private int _trailingLeft;
            private int _exactWordCount;
            private int _declarationWeightSum;

            public FileMatchAccumulator(bool needRanking, int contextLines)
            {
                _needRanking = needRanking;
                _contextLines = contextLines;
            }

            public int Count => _matches.Count;

            /// <summary>Keeps a line without a match as context of the neighbouring hunks.</summary>
            public void ObserveLine(int lineNumber, string line)
            {
                if (_contextLines <= 0)
                    return;

                if (_open == null)
                {
                    AddLeading(lineNumber, line);
                    return;
                }

                if (_trailingLeft > 0)
                {
                    AppendHunkLine(_open, lineNumber, line);
                    _trailingLeft--;
                    return;
                }

                if (_gap.Count < _contextLines + HunkGapAllowance)
                {
                    _gap.Add(new KeyValuePair<int, string>(lineNumber, line));
                    return;
                }

                CloseHunk(lineNumber, line);
            }

            public void Add(int lineNumber, string line, LineMatch m, string matchedTerm)
            {
                var match = new SearchMatch
                {
                    LineNumber = lineNumber,
                    LineText = line.Trim(),
                    MatchedTerm = matchedTerm
                };

                if (_needRanking)
                {
                    match.IsExactWord = m.IsExactWord;
                    match.DeclarationKind = m.Kind == SearchMatchKind.Other ? null : m.Kind.ToString();

                    if (m.IsExactWord)
                        _exactWordCount++;
                    if (m.Kind != SearchMatchKind.Other)
                        _declarationWeightSum += DeclarationWeights.WeightOf(m.Kind);
                }

                _matches.Add(match);

                if (_contextLines > 0)
                    AppendMatchLine(lineNumber, line);
            }

            public SearchResult ToResult(string relativePath, string absolutePath, int totalLines)
            {
                return new SearchResult
                {
                    FilePath = relativePath,
                    AbsolutePath = absolutePath,
                    TotalLines = totalLines,
                    Matches = _matches,
                    MatchCount = _matches.Count,
                    Hunks = _hunks.Count > 0 ? _hunks : null,
                    Score = _needRanking ? ComputeScore(_matches.Count, _exactWordCount, _declarationWeightSum) : 0
                };
            }

            private void AppendMatchLine(int lineNumber, string line)
            {
                if (_open != null)
                {
                    foreach (var pending in _gap)
                        AppendHunkLine(_open, pending.Key, pending.Value);
                    _gap.Clear();
                    AppendHunkLine(_open, lineNumber, line);
                    _open.MatchLines.Add(lineNumber);
                    _trailingLeft = _contextLines;
                    return;
                }

                var hunk = new SearchHunk
                {
                    MatchLines = new List<int> { lineNumber },
                    Lines = new List<object[]>(),
                    ContextLines = _contextLines
                };
                foreach (var leading in _leading)
                    AppendHunkLine(hunk, leading.Key, leading.Value);
                _leading.Clear();
                AppendHunkLine(hunk, lineNumber, line);
                _hunks.Add(hunk);
                _open = hunk;
                _trailingLeft = _contextLines;
            }

            /// <summary>Ends the open hunk; the held gap lines become the leading context of the next one.</summary>
            private void CloseHunk(int lineNumber, string line)
            {
                _open = null;
                _leading.Clear();
                foreach (var pending in _gap)
                    AddLeading(pending.Key, pending.Value);
                _gap.Clear();
                AddLeading(lineNumber, line);
            }

            private void AddLeading(int lineNumber, string line)
            {
                _leading.Add(new KeyValuePair<int, string>(lineNumber, line));
                if (_leading.Count > _contextLines)
                    _leading.RemoveAt(0);
            }

            private static void AppendHunkLine(SearchHunk hunk, int lineNumber, string text)
            {
                if (hunk.Lines.Count == 0)
                    hunk.StartLine = lineNumber;

                hunk.Lines.Add(new object[] { lineNumber, (text ?? string.Empty).Trim() });
                hunk.EndLine = lineNumber;
            }
        }
    }
}
