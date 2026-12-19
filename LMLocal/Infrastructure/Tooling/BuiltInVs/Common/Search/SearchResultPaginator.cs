using System;
using System.Collections.Generic;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search
{
    /// <summary>
    /// Selects one page of already-ranked search results for both grouping modes.
    /// </summary>
    internal static class SearchResultPaginator
    {
        /// <summary>
        /// File mode: the page that starts at match <paramref name="offset"/> and holds at most
        /// <paramref name="matchesPerPage"/> matches.
        /// </summary>
        public static List<SearchResult> SliceByMatches(IReadOnlyList<SearchResult> allResults, int offset, int matchesPerPage)
        {
            var page = new List<SearchResult>();
            if (allResults == null || allResults.Count == 0)
                return page;

            if (matchesPerPage <= 0)
                matchesPerPage = 1;
            if (offset < 0)
                offset = 0;

            int skipped = 0;
            int filled = 0;

            foreach (var result in allResults)
            {
                int available = result?.Matches?.Count ?? 0;
                int startIndex = 0;

                if (skipped < offset)
                {
                    int toSkip = Math.Min(offset - skipped, available);
                    skipped += toSkip;
                    startIndex = toSkip;
                }

                int remainingInFile = available - startIndex;
                if (remainingInFile <= 0)
                    continue;

                int take = Math.Min(remainingInFile, matchesPerPage - filled);
                if (take <= 0)
                    break;

                if (take == available)
                {
                    page.Add(result);
                }
                else
                {
                    page.Add(new SearchResult
                    {
                        FilePath = result.FilePath,
                        AbsolutePath = result.AbsolutePath,
                        TotalLines = result.TotalLines,
                        Matches = result.Matches.GetRange(startIndex, take),
                        MatchCount = take,
                        Score = result.Score,
                        Hunks = result.Hunks
                    });
                }

                filled += take;
                if (filled >= matchesPerPage)
                    break;
            }

            return page;
        }

        /// <summary>Cuts the hunks of every file to the matches of this page and drops 'matches', which repeats their lines.</summary>
        public static List<SearchResult> ProjectHunks(List<SearchResult> page)
        {
            bool hasHunks = false;
            foreach (var result in page)
            {
                if (result?.Hunks != null)
                {
                    hasHunks = true;
                    break;
                }
            }

            if (!hasHunks)
                return page;

            var projected = new List<SearchResult>(page.Count);
            foreach (var result in page)
            {
                if (result == null || result.Hunks == null)
                {
                    projected.Add(result);
                    continue;
                }

                projected.Add(new SearchResult
                {
                    FilePath = result.FilePath,
                    AbsolutePath = result.AbsolutePath,
                    TotalLines = result.TotalLines,
                    MatchCount = result.MatchCount,
                    Score = result.Score,
                    Matches = null,
                    Hunks = FilterHunks(result.Hunks, result.Matches)
                });
            }

            return projected;
        }

        private static List<SearchHunk> FilterHunks(List<SearchHunk> hunks, List<SearchMatch> matches)
        {
            if (matches == null)
                return hunks;

            var lines = new HashSet<int>();
            foreach (var match in matches)
            {
                if (match != null)
                    lines.Add(match.LineNumber);
            }

            var kept = new List<SearchHunk>(hunks.Count);
            foreach (var hunk in hunks)
            {
                if (hunk?.MatchLines == null)
                    continue;

                var pageMatches = hunk.MatchLines.FindAll(lines.Contains);
                if (pageMatches.Count > 0)
                    kept.Add(pageMatches.Count == hunk.MatchLines.Count ? hunk : CutHunk(hunk, pageMatches));
            }

            return kept;
        }

        /// <summary>Returns a copy: the original hunk stays in the cache.</summary>
        private static SearchHunk CutHunk(SearchHunk hunk, List<int> pageMatches)
        {
            int start = Math.Max(hunk.StartLine, pageMatches[0] - hunk.ContextLines);
            int end = Math.Min(hunk.EndLine, pageMatches[pageMatches.Count - 1] + hunk.ContextLines);

            return new SearchHunk
            {
                StartLine = start,
                EndLine = end,
                MatchLines = pageMatches,
                Lines = hunk.Lines.GetRange(start - hunk.StartLine, end - start + 1),
                ContextLines = hunk.ContextLines
            };
        }

        /// <summary>
        /// Text mode: the page of groups that starts at group <paramref name="offset"/>.
        /// </summary>
        public static List<SearchTextGroupResult> SliceByGroups(IReadOnlyList<SearchTextGroupResult> groups, int offset, int groupsPerPage)
        {
            var page = new List<SearchTextGroupResult>();
            if (groups == null || groups.Count == 0)
                return page;

            if (groupsPerPage <= 0)
                groupsPerPage = 1;
            if (offset < 0)
                offset = 0;

            for (int i = offset; i < groups.Count && page.Count < groupsPerPage; i++)
                page.Add(groups[i]);

            return page;
        }
    }
}
