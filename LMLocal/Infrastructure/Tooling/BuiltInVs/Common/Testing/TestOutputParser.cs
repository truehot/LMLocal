using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing
{
    /// <summary>
    /// Pure parsing of `dotnet test` / `dotnet vstest` console output: summary statistics, failed-test detail blocks and a
    /// sampled list of test results for the detailed run output.
    /// </summary>
    internal static class TestOutputParser
    {
        private const string OutcomePassed = "Passed";
        private const string OutcomeFailed = "Failed";
        private const string OutcomeSkipped = "Skipped";

        public static (int Total, int Passed, int Failed, int Skipped) ParseStatisticsUniversal(string output)
        {
            int total = 0, passed = 0, failed = 0, skipped = 0;

            var totalMatch = Regex.Match(output, @"(?:Total tests:|total:)\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.RightToLeft);
            if (totalMatch.Success) int.TryParse(totalMatch.Groups[1].Value, out total);

            var passedMatch = Regex.Match(output, @"(?:Passed:|succeeded:)\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.RightToLeft);
            if (passedMatch.Success) int.TryParse(passedMatch.Groups[1].Value, out passed);

            var failedMatch = Regex.Match(output, @"(?:Failed:|failed:)\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.RightToLeft);
            if (failedMatch.Success) int.TryParse(failedMatch.Groups[1].Value, out failed);

            var skippedMatch = Regex.Match(output, @"(?:Skipped:|skipped:)\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.RightToLeft);
            if (skippedMatch.Success) int.TryParse(skippedMatch.Groups[1].Value, out skipped);

            if (total == 0 && (passed > 0 || failed > 0 || skipped > 0))
                total = passed + failed + skipped;

            return (total, passed, failed, skipped);
        }

        /// <summary>
        /// One test result line of the VSTest console logger: "  Passed Name [2 s]", "  Failed Name [5 ms]",
        /// "  Skipped Name". The name is anything followed by the duration in brackets, or a single token without it, so
        /// prose such as "Failed to load the adapter." is not a result line.
        /// </summary>
        private static readonly Regex ResultLineRegex = new Regex(
            @"^\s*(?<outcome>Passed|Failed|Skipped)\s+(?:(?<name>.+?)\s+\[[^\]]*\]|(?<name>\S+))\s*$",
            RegexOptions.Compiled);

        /// <summary>
        /// Result line of a console logger that marks the outcome instead of spelling it out: "[FAIL] Name",
        /// "[PASS] Name", "[SKIP] Name".
        /// </summary>
        private static readonly Regex ResultMarkerRegex = new Regex(
            @"^\s*\[(?<outcome>PASS|FAIL|SKIP)\]\s*(?<name>.+?)\s*$",
            RegexOptions.Compiled);

        /// <summary>
        /// Bracketed prefix before the test name of a "... Name [FAIL]" line, such as "[xUnit.net 00:00:00.50]".
        /// </summary>
        private static readonly Regex MarkerPrefixRegex = new Regex(@"^\s*\[[^\]]*\]", RegexOptions.Compiled);

        private static readonly Regex RunSummaryLineRegex = new Regex(
            @"^\s*(?:Test Run (?:Failed|Successful|Aborted)|Total tests:)",
            RegexOptions.Compiled);

        private const string BlockSeparator = "\n\n";
        private const string BlockTruncatedMarker = "\n  [details truncated]";

        /// <summary>
        /// Smallest share of the budget a failed block gets before blocks start being dropped: enough for the name
        /// and the error message, with the stack trace cut first.
        /// </summary>
        private const int MinCharsPerBlock = 600;

        /// <summary>
        /// Budget kept for the names of the failed tests whose blocks did not fit.
        /// </summary>
        private const int MoreFailedTailChars = 800;

        /// <summary>
        /// Extracts from the full output only the blocks of failed tests (the "Failed" / "[FAIL]" line and its details).
        /// </summary>
        public static string ExtractFailedDetails(string fullOutput, int maxChars = 0)
        {
            if (string.IsNullOrWhiteSpace(fullOutput))
                return null;

            var lines = SplitLines(fullOutput);
            var errorBlocks = new List<string>();
            for (int i = 0; i < lines.Length; i++)
            {
                if (!IsFailedTestLine(lines[i]))
                    continue;

                errorBlocks.Add(CollectBlock(lines, i, out int lastLineIndex));
                i = lastLineIndex;
            }

            return FormatFailedBlocks(errorBlocks, maxChars);
        }

        /// <summary>
        /// Sampled results of a run log: failed tests first, then the remaining results in their original order, every
        /// failed test followed by the message and stack trace the budget allowed. At most
        /// <paramref name="maxResults"/> result lines and <paramref name="maxChars"/> characters in total, so a huge log
        /// never turns into a huge tool response.
        /// </summary>
        public static TestResultSample ExtractTestResults(string fullOutput, int maxResults, int maxChars)
        {
            if (string.IsNullOrWhiteSpace(fullOutput) || maxResults <= 0 || maxChars <= 0)
                return TestResultSample.Empty;

            var entries = ParseResultEntries(SplitLines(fullOutput));
            if (entries.Count == 0)
                return TestResultSample.Empty;

            var ordered = new List<TestResultEntry>(entries.Count);
            foreach (var entry in entries)
            {
                if (entry.IsFailure)
                    ordered.Add(entry);
            }

            foreach (var entry in entries)
            {
                if (!entry.IsFailure)
                    ordered.Add(entry);
            }

            var selected = new List<TestResultEntry>(Math.Min(ordered.Count, maxResults));
            int selectedLength = 0;
            foreach (var entry in ordered)
            {
                if (selected.Count >= maxResults || selectedLength + entry.Line.Length + 1 > maxChars)
                    break;

                selected.Add(entry);
                selectedLength += entry.Line.Length + 1;
            }

            string text = FormatSelectedResults(selected, selectedLength, maxChars);
            return new TestResultSample(text, selected.Count, entries.Count);
        }

        /// <summary>
        /// Result lines of the selection, each failure followed by its details. Failures share the room the result lines
        /// left equally, so a huge stack trace never hides the messages of the others; when there are too many, each gets
        /// at least <see cref="MinCharsPerBlock"/> in order and the rest keep only their result line, so a common cause
        /// shows in full instead of as many cut copies.
        /// </summary>
        private static string FormatSelectedResults(List<TestResultEntry> selected, int selectedLength, int maxChars)
        {
            var sb = new StringBuilder();
            int detailsBudget = Math.Max(0, maxChars - selectedLength);
            int blocksLeft = 0;
            foreach (var entry in selected)
            {
                if (entry.Details != null)
                    blocksLeft++;
            }

            foreach (var entry in selected)
            {
                if (sb.Length > 0)
                    sb.Append('\n');
                sb.Append(entry.Line);

                if (entry.Details == null)
                    continue;

                int share = Math.Max(MinCharsPerBlock, (detailsBudget - 1) / blocksLeft);
                blocksLeft--;

                int room = Math.Min(share, detailsBudget - 1);
                if (room < Math.Min(MinCharsPerBlock, entry.Details.Length))
                    continue;

                string details = entry.Details.Length <= room ? entry.Details : ShortenBlock(entry.Details, room);
                sb.Append('\n').Append(details);
                detailsBudget -= details.Length + 1;
            }

            return sb.ToString();
        }

        /// <summary>
        /// Result entries of the log. An xUnit marker ("[FAIL]" and the like) for a test that also has a VSTest result line
        /// is left out, so the same test is not counted twice; a marker with no VSTest line of its own is kept.
        /// </summary>
        private static List<TestResultEntry> ParseResultEntries(string[] lines)
        {
            var entries = new List<TestResultEntry>();
            var vsTestNames = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < lines.Length; i++)
            {
                if (!TryParseResultLine(lines[i], out string outcome, out string name, out bool isMarker))
                    continue;

                if (!isMarker)
                    vsTestNames.Add(name);

                string line = lines[i].TrimEnd();
                string details = null;
                if (outcome == OutcomeFailed)
                {
                    details = CollectDetailLines(lines, i, out int lastLineIndex);
                    i = lastLineIndex;
                    if (details.Length == 0)
                        details = null;
                }

                entries.Add(new TestResultEntry(outcome, name, line, details, isMarker));
            }

            entries.RemoveAll(entry => entry.IsMarker && vsTestNames.Contains(entry.Name));
            return entries;
        }

        /// <summary>
        /// Recognizes a test result line and normalizes its outcome to "Passed", "Failed" or "Skipped"; prose such as
        /// "Failed to load the adapter." is not a result line. <paramref name="isMarker"/> is true for an xUnit marker line.
        /// </summary>
        private static bool TryParseResultLine(string line, out string outcome, out string name, out bool isMarker)
        {
            isMarker = false;
            var resultMatch = ResultLineRegex.Match(line);
            if (resultMatch.Success)
            {
                outcome = resultMatch.Groups["outcome"].Value;
                name = resultMatch.Groups["name"].Value;
                return true;
            }

            isMarker = true;
            var markerMatch = ResultMarkerRegex.Match(line);
            if (markerMatch.Success)
            {
                outcome = NormalizeMarkerOutcome(markerMatch.Groups["outcome"].Value);
                name = markerMatch.Groups["name"].Value;
                return true;
            }

            int failIndex = line.IndexOf("[FAIL]", StringComparison.Ordinal);
            if (failIndex >= 0)
            {
                outcome = OutcomeFailed;
                name = MarkerPrefixRegex.Replace(line.Substring(0, failIndex), string.Empty).Trim();
                return true;
            }

            isMarker = false;
            outcome = null;
            name = null;
            return false;
        }

        private static string NormalizeMarkerOutcome(string marker)
        {
            switch (marker)
            {
                case "FAIL": return OutcomeFailed;
                case "PASS": return OutcomePassed;
                default: return OutcomeSkipped;
            }
        }

        /// <summary>
        /// Joins failed blocks within <paramref name="maxChars"/> (no limit when it is not positive).
        /// </summary>
        private static string FormatFailedBlocks(List<string> blocks, int maxChars)
        {
            if (blocks.Count == 0)
                return null;

            string joined = string.Join(BlockSeparator, blocks);
            if (maxChars <= 0 || joined.Length <= maxChars)
                return joined;

            int separatorsLength = BlockSeparator.Length * (blocks.Count - 1);
            int perBlock = Math.Max(MinCharsPerBlock, (maxChars - separatorsLength) / blocks.Count);
            var shortened = new List<string>(blocks.Count);
            foreach (string block in blocks)
                shortened.Add(ShortenBlock(block, perBlock));

            joined = string.Join(BlockSeparator, shortened);
            if (joined.Length <= maxChars)
                return joined;

            int blocksBudget = Math.Max(MinCharsPerBlock, maxChars - MoreFailedTailChars);
            var sb = new StringBuilder();
            int shown = 0;
            while (shown < shortened.Count)
            {
                string block = shortened[shown];
                int separator = sb.Length == 0 ? 0 : BlockSeparator.Length;
                if (sb.Length + separator + block.Length > blocksBudget)
                {
                    if (shown == 0)
                    {
                        sb.Append(ShortenBlock(block, blocksBudget));
                        shown++;
                    }
                    break;
                }

                if (separator > 0)
                    sb.Append(BlockSeparator);
                sb.Append(block);
                shown++;
            }

            if (shown < blocks.Count)
            {
                var names = new List<string>();
                for (int i = shown; i < blocks.Count; i++)
                    names.Add(GetFailedTestName(blocks[i]));

                string tail = $"{BlockSeparator}... and {blocks.Count - shown} more failed: {string.Join(", ", names)}";
                if (tail.Length > MoreFailedTailChars)
                    tail = tail.Substring(0, MoreFailedTailChars - 3) + "...";
                sb.Append(tail);
            }

            return sb.ToString();
        }

        private static string ShortenBlock(string block, int maxChars)
        {
            if (block.Length <= maxChars)
                return block;

            int keep = Math.Max(0, maxChars - BlockTruncatedMarker.Length);
            return block.Substring(0, keep).TrimEnd() + BlockTruncatedMarker;
        }

        /// <summary>
        /// Test name from the first line of a failed block, or the whole trimmed line when it has another format.
        /// </summary>
        private static string GetFailedTestName(string block)
        {
            int lineEnd = block.IndexOfAny(new[] { '\r', '\n' });
            string firstLine = lineEnd < 0 ? block : block.Substring(0, lineEnd);

            var match = ResultLineRegex.Match(firstLine);
            return match.Success ? match.Groups["name"].Value : firstLine.Trim();
        }

        /// <summary>
        /// A line that ends a failed block: the next test result, an xUnit marker, a run summary line or the marker of
        /// dropped output, after which the lines belong to some other test.
        /// </summary>
        private static bool IsBlockEnd(string line)
        {
            if (line.TrimStart().StartsWith(HeadTailBuffer.TruncationMarkerPrefix, StringComparison.Ordinal))
                return true;

            if (line.Contains("[FAIL]") || line.Contains("[PASS]") || line.Contains("[SKIP]") ||
                line.Contains("Passed:") || line.Contains("Failed:") || line.Contains("Skipped:"))
                return true;

            return ResultLineRegex.IsMatch(line) || RunSummaryLineRegex.IsMatch(line);
        }

        /// <summary>
        /// Block that starts at <paramref name="startIndex"/> (the failed result line) and carries its details.
        /// </summary>
        private static string CollectBlock(string[] lines, int startIndex, out int lastLineIndex)
        {
            string details = CollectDetailLines(lines, startIndex, out lastLineIndex);
            string firstLine = lines[startIndex].TrimEnd();
            return details.Length == 0 ? firstLine : firstLine + Environment.NewLine + details;
        }

        /// <summary>
        /// Lines after <paramref name="startIndex"/> that belong to the same block: up to the next result line, run
        /// summary or a gap of blank lines; <paramref name="lastLineIndex"/> is the index of the last line taken.
        /// </summary>
        private static string CollectDetailLines(string[] lines, int startIndex, out int lastLineIndex)
        {
            var sb = new StringBuilder();
            lastLineIndex = startIndex;
            for (int j = startIndex + 1; j < lines.Length; j++)
            {
                string next = lines[j];
                if (IsBlockEnd(next))
                    break;

                if (string.IsNullOrWhiteSpace(next))
                {
                    if (j + 1 < lines.Length && string.IsNullOrWhiteSpace(lines[j + 1]))
                        break;
                    sb.AppendLine();
                    lastLineIndex = j;
                    continue;
                }

                sb.AppendLine(next);
                lastLineIndex = j;
            }

            return sb.ToString().TrimEnd();
        }

        private static string[] SplitLines(string output)
        {
            return output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>
        /// Extracts only diagnostic lines (compiler/MSBuild errors, warnings, [FAIL] markers, exception stack frames and final summary counters) and caps the result to maxChars.
        /// </summary>
        public static string ExtractDiagnosticSummary(string output, int maxChars = 6000, int tailLineCount = 40)
        {
            if (string.IsNullOrWhiteSpace(output))
                return null;
            if (maxChars <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxChars));

            var lines = output.Split(new[] { '\r', '\n' }, StringSplitOptions.None);
            var relevant = new List<string>();

            foreach (var raw in lines)
            {
                string line = raw.TrimEnd();
                if (line.Length == 0)
                    continue;
                if (IsDiagnosticLine(line))
                    relevant.Add(line);
            }

            if (relevant.Count == 0)
            {
                for (int i = lines.Length - 1; i >= 0 && relevant.Count < tailLineCount; i--)
                {
                    string line = lines[i].TrimEnd();
                    if (line.Length != 0)
                        relevant.Add(line);
                }
                relevant.Reverse();
            }

            var sb = new StringBuilder();
            bool truncated = false;
            foreach (string line in relevant)
            {
                if (sb.Length + line.Length + Environment.NewLine.Length > maxChars)
                {
                    truncated = true;
                    break;
                }
                sb.AppendLine(line);
            }

            if (sb.Length == 0)
                return null;

            string result = sb.ToString().TrimEnd();
            return truncated
                ? result + Environment.NewLine + $"[diagnostic output truncated to {maxChars} chars]"
                : result;
        }

        private static bool IsDiagnosticLine(string line)
        {
            if (line.Contains(": error") || line.Contains("error CS") ||
                line.Contains("error MSB") || line.Contains("error NU"))
                return true;
            if (line.Contains("Exception") || line.Contains("[FAIL]") || line.Contains("Build FAILED"))
                return true;
            if (line.Contains(": warning") || line.Contains("Error(s)") || line.Contains("Warning(s)"))
                return true;

            string trimmed = line.TrimStart();
            return trimmed.StartsWith("at ", StringComparison.Ordinal);
        }

        /// <summary>
        /// Detects a line that starts a failed-test block: an xUnit "[FAIL]" marker or a VSTest result line whose outcome
        /// is "Failed".
        /// </summary>
        private static bool IsFailedTestLine(string line)
        {
            if (line.Contains("[FAIL]"))
                return true;

            var match = ResultLineRegex.Match(line);
            return match.Success && match.Groups["outcome"].Value == "Failed";
        }

        /// <summary>
        /// One result line of a run log together with the detail lines that follow a failed one.
        /// </summary>
        private sealed class TestResultEntry
        {
            public TestResultEntry(string outcome, string name, string line, string details, bool isMarker)
            {
                Outcome = outcome;
                Name = name;
                Line = line;
                Details = details;
                IsMarker = isMarker;
            }

            /// <summary>
            /// Normalized outcome: "Passed", "Failed" or "Skipped".
            /// </summary>
            public string Outcome { get; }

            /// <summary>
            /// Test name as the line gives it; a marker and a VSTest line with the same name are one test.
            /// </summary>
            public string Name { get; }

            /// <summary>
            /// The result line as it appeared in the log, without trailing whitespace.
            /// </summary>
            public string Line { get; }

            /// <summary>
            /// Message and stack trace of a failed test; null for a passed or skipped one.
            /// </summary>
            public string Details { get; }

            /// <summary>
            /// True for an xUnit marker line ("[FAIL] Name", "... Name [FAIL]") rather than a VSTest result line.
            /// </summary>
            public bool IsMarker { get; }

            public bool IsFailure => Outcome == OutcomeFailed;
        }
    }
}
