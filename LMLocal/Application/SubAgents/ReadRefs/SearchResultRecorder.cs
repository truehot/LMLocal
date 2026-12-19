using System;
using System.Collections;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search;

namespace LMLocal.Application.SubAgents.ReadRefs
{
    /// <summary>
    /// Records successful <c>search_file_content</c> results into the per-run <see cref="SearchLedger"/>.
    /// </summary>
    internal static class SearchResultRecorder
    {
        public const string SearchFileContentToolName = "search_file_content";

        /// <summary>Adds every returned line; returns the number of recorded lines.</summary>
        public static int TryRecord(SearchLedger ledger, object result)
        {
            if (ledger == null || result == null)
                return 0;

            int recorded = 0;

            if (result is SearchMultiTermResponse multi)
            {
                if (multi.Success && multi.Terms != null)
                {
                    foreach (var block in multi.Terms)
                        recorded += TryRecord(ledger, block);
                }
            }
            else if (result is SearchResultsResponse byFile && byFile.Success && byFile.Results != null)
            {
                foreach (var file in byFile.Results)
                {
                    if (file == null || string.IsNullOrEmpty(file.FilePath))
                        continue;

                    if (file.Hunks != null)
                    {
                        recorded += RecordHunks(ledger, file);
                        continue;
                    }

                    if (file.Matches == null)
                        continue;

                    foreach (var match in file.Matches)
                    {
                        if (match == null)
                            continue;
                        ledger.Add(new SearchRecord(file.FilePath, match.LineNumber, match.LineText, file.AbsolutePath));
                        recorded++;
                    }
                }
            }
            else if (result is SearchTextGroupResponse byText && byText.Success && byText.Results != null)
            {
                foreach (var group in byText.Results)
                {
                    if (group?.Files == null)
                        continue;

                    foreach (var file in group.Files)
                    {
                        if (file?.Lines == null || string.IsNullOrEmpty(file.FilePath))
                            continue;

                        foreach (var line in file.Lines)
                        {
                            ledger.Add(new SearchRecord(file.FilePath, line, group.Text, file.AbsolutePath));
                            recorded++;
                        }
                    }
                }
            }

            return recorded;
        }

        private static int RecordHunks(SearchLedger ledger, SearchResult file)
        {
            int recorded = 0;
            foreach (var hunk in file.Hunks)
            {
                if (hunk?.Lines == null)
                    continue;

                foreach (var line in hunk.Lines)
                {
                    if (!TryReadHunkLine(line, out int lineNumber, out string text))
                        continue;

                    ledger.Add(new SearchRecord(file.FilePath, lineNumber, text, file.AbsolutePath));
                    recorded++;
                }
            }

            return recorded;
        }

        /// <summary>Reads one [line, text] pair; a pair deserialized from JSON is accepted too.</summary>
        private static bool TryReadHunkLine(object item, out int lineNumber, out string text)
        {
            lineNumber = 0;
            text = null;
            if (!(item is IList pair) || pair.Count < 2)
                return false;

            object number = pair[0];
            lineNumber = number is int value ? value : (int.TryParse(number?.ToString(), out int parsed) ? parsed : 0);
            text = pair[1]?.ToString() ?? string.Empty;
            return lineNumber > 0;
        }
    }
}
