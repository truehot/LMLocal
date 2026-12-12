using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using LMLocal.Core.Common;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing
{
    /// <summary>
    /// Statistics and failure detail of one Python test run.
    /// </summary>
    internal sealed class PythonTestStatistics
    {
        public int Total { get; set; }
        public int Passed { get; set; }
        public int Failed { get; set; }
        public int Skipped { get; set; }

        /// <summary>True when the summary line of the runner was found; without it the numbers say nothing.</summary>
        public bool HasStatistics { get; set; }

        /// <summary>Blocks of failed tests, already limited to the summary budget; null when nothing failed.</summary>
        public string FailureDetails { get; set; }

        /// <summary>Collection or import failure of the run; null when the tests were collected.</summary>
        public string CollectionError { get; set; }
    }

    /// <summary>
    /// Pure parsing of pytest (JUnit XML first, then its console summary) and unittest (console) output.
    /// </summary>
    internal static class PythonTestOutputParser
    {
        private const int CollectionErrorMaxChars = 2000;

        private static readonly Regex RanTests = new Regex(@"Ran (?<count>\d+) tests? in", RegexOptions.CultureInvariant);
        private static readonly Regex UnittestOutcomeDetails = new Regex(@"(?:FAILED|OK) \((?<details>[^)]*)\)", RegexOptions.CultureInvariant);
        private static readonly Regex DetailCount = new Regex(
            @"(?:^|,\s*)(?<name>expected failures|unexpected successes|failures|errors|skipped)=(?<count>\d+)",
            RegexOptions.CultureInvariant);
        private static readonly Regex PytestSummaryLine = new Regex(@"\b\d+\s+(?:passed|failed|errors?|skipped|xfailed|xpassed)\b", RegexOptions.CultureInvariant);
        private static readonly Regex PytestCollectionLine = new Regex(@"^[_\s]*(?:E\s+)?ERROR collecting .+$", RegexOptions.CultureInvariant);
        private static readonly Regex PytestCollectionSummary = new Regex(@"\berrors? during collection\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
        private static readonly Regex PytestResultLine = new Regex(@"^\s*(?:FAILED|ERROR)\s+\S+", RegexOptions.CultureInvariant);
        private static readonly Regex UnittestResultLine = new Regex(
            @"^(?<name>.+?)\s+\.\.\.\s+(?<outcome>ok|FAIL|ERROR|skipped.*|expected failure|unexpected success)\s*$",
            RegexOptions.CultureInvariant);
        private static readonly Regex UnittestBaseTestName = new Regex(
            @"^(?<base>[^\s(]+\s+\([^)]+\))",
            RegexOptions.CultureInvariant);
        private static readonly Regex UnittestSubtestLinePrefix = new Regex(
            @"^  (?<base>[^\s(]+\s+\([^)]+\))\s+(?:\[|\()",
            RegexOptions.CultureInvariant);
        private static readonly Regex UnittestSkippedSuffix = new Regex(
            @"\s+\.\.\.\s+skipped\b",
            RegexOptions.CultureInvariant);

        /// <summary>
        /// Statistics of the JUnit report pytest writes when asked; empty (no statistics) when the file is missing or broken.
        /// The document is read with DTD processing prohibited, so a crafted report cannot pull in external resources.
        /// </summary>
        public static PythonTestStatistics ParseJunitXml(string xmlPath, int maxChars = TestOutputBudgets.SummaryMaxChars)
        {
            var statistics = new PythonTestStatistics();
            if (string.IsNullOrEmpty(xmlPath) || !File.Exists(xmlPath))
                return statistics;

            try
            {
                var settings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    IgnoreWhitespace = true,
                    MaxCharactersInDocument = 20L * 1024 * 1024
                };

                XDocument document;
                using (var reader = XmlReader.Create(xmlPath, settings))
                    document = XDocument.Load(reader);

                var details = new List<string>();
                int budget = Math.Max(0, maxChars);

                foreach (XElement testCase in document.Descendants().Where(e => e.Name.LocalName == "testcase"))
                {
                    statistics.Total++;

                    string name = DescribeTestCase(testCase);
                    bool skipped = false;
                    bool failed = false;
                    string failureText = null;

                    foreach (XElement child in testCase.Elements())
                    {
                        if (child.Name.LocalName == "skipped")
                        {
                            skipped = true;
                        }
                        else if (child.Name.LocalName == "failure" || child.Name.LocalName == "error")
                        {
                            failed = true;
                            XAttribute messageAttr = child.Attribute("message");
                            string messageValue = messageAttr?.Value?.Trim();
                            string bodyValue = child.Value?.Trim();
                            bool isCollectionFailure = child.Name.LocalName == "error"
                                && !string.IsNullOrEmpty(messageValue)
                                && messageValue.IndexOf("collection failure", StringComparison.OrdinalIgnoreCase) >= 0;

                            string text;
                            if (isCollectionFailure)
                            {
                                text = !string.IsNullOrEmpty(bodyValue) ? bodyValue : messageValue;
                                if (statistics.CollectionError == null)
                                    statistics.CollectionError = Limit(name + ": " + text, CollectionErrorMaxChars);
                            }
                            else
                            {
                                text = !string.IsNullOrEmpty(messageValue) ? messageValue : bodyValue;
                            }

                            failureText = string.IsNullOrWhiteSpace(text) ? failureText : text;
                        }
                    }

                    if (skipped)
                    {
                        statistics.Skipped++;
                        continue;
                    }

                    if (!failed)
                    {
                        statistics.Passed++;
                        continue;
                    }

                    statistics.Failed++;
                    if (budget <= 0)
                        continue;

                    string block = string.IsNullOrEmpty(failureText) ? name : name + Environment.NewLine + failureText.Trim();
                    if (block.Length > budget)
                        block = block.Substring(0, budget);

                    details.Add(block);
                    budget -= block.Length + Environment.NewLine.Length;
                }

                statistics.HasStatistics = statistics.Total > 0;
                statistics.FailureDetails = details.Count == 0 ? null : string.Join(Environment.NewLine, details);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"PythonTestOutputParser: cannot read the JUnit report '{xmlPath}'", ex);
            }

            return statistics;
        }

        /// <summary>
        /// Statistics of pytest's console output, used when the JUnit report is missing; also recognizes the exit codes
        /// that mean "collection failed" rather than "tests failed".
        /// </summary>
        public static PythonTestStatistics ParsePytest(string output, int exitCode, int maxChars = TestOutputBudgets.SummaryMaxChars)
        {
            var statistics = new PythonTestStatistics();
            string text = output ?? string.Empty;

            string summaryLine = FindPytestSummaryLine(text) ?? string.Empty;

            int passed = CountOf(summaryLine, "passed");
            int failed = CountOf(summaryLine, "failed");
            int errors = CountOf(summaryLine, "errors?");
            int skipped = CountOf(summaryLine, "skipped");
            int xfailed = CountOf(summaryLine, "xfailed");
            int xpassed = CountOf(summaryLine, "xpassed");

            bool anyCount = passed + failed + errors + skipped + xfailed + xpassed > 0;
            statistics.Passed = passed + xpassed;
            statistics.Failed = failed + errors;
            statistics.Skipped = skipped + xfailed;
            statistics.Total = statistics.Passed + statistics.Failed + statistics.Skipped;
            statistics.HasStatistics = anyCount;

            statistics.CollectionError = ExtractCollectionError(text);
            if (statistics.CollectionError == null && exitCode == 2 && statistics.Total == 0)
                statistics.CollectionError = Limit(FirstMeaningfulLine(text), CollectionErrorMaxChars);

            statistics.FailureDetails = ExtractPytestFailures(text, maxChars);
            return statistics;
        }

        /// <summary>
        /// Statistics of unittest's console output, including the FAIL/ERROR blocks and the import failure that unittest
        /// reports as a test error of <c>unittest.loader._FailedTest</c>.
        /// </summary>
        public static PythonTestStatistics ParseUnittest(string output, int maxChars = TestOutputBudgets.SummaryMaxChars)
        {
            var statistics = new PythonTestStatistics();
            string text = output ?? string.Empty;

            Match ran = RanTests.Match(text);
            if (!ran.Success)
                return statistics;

            int total = ParseCount(ran.Groups["count"].Value);
            int failures = 0;
            int errors = 0;
            int unexpectedSuccesses = 0;
            int skipped = 0;
            int expectedFailures = 0;

            Match outcomeDetails = UnittestOutcomeDetails.Match(text);
            if (outcomeDetails.Success)
            {
                foreach (Match detail in DetailCount.Matches(outcomeDetails.Groups["details"].Value))
                {
                    int count = ParseCount(detail.Groups["count"].Value);
                    switch (detail.Groups["name"].Value)
                    {
                        case "failures": failures = count; break;
                        case "errors": errors = count; break;
                        case "unexpected successes": unexpectedSuccesses = count; break;
                        case "skipped": skipped = count; break;
                        case "expected failures": expectedFailures = count; break;
                    }
                }
            }

            List<string> blocks = ExtractUnittestBlocks(text);
            HashSet<string> failedBaseTests = ExtractUnittestBaseTestNames(blocks);

            int rawFailedAndErrors = failures + errors;
            int effectiveFailuresAndErrors = rawFailedAndErrors;
            if (rawFailedAndErrors > 0 && blocks.Count > 0)
            {
                int duplicateBlocks = Math.Max(0, blocks.Count - failedBaseTests.Count);
                effectiveFailuresAndErrors = Math.Max(1, rawFailedAndErrors - duplicateBlocks);
            }

            int failed = effectiveFailuresAndErrors + unexpectedSuccesses;
            if (total > 0 && failed > total)
                failed = total;

            int duplicateSkippedSubtests = skipped > 0 ? CountDuplicateSkippedSubtests(text, failedBaseTests) : 0;
            int effectiveSkipped = Math.Max(0, skipped - duplicateSkippedSubtests);
            int totalSkipped = effectiveSkipped + expectedFailures;
            if (total > 0 && failed + totalSkipped > total)
                totalSkipped = Math.Max(0, total - failed);

            statistics.Total = total;
            statistics.Failed = failed;
            statistics.Skipped = totalSkipped;
            statistics.Passed = Math.Max(0, total - failed - totalSkipped);
            statistics.HasStatistics = true;

            statistics.FailureDetails = FormatBlocks(blocks, maxChars);

            string importFailure = blocks.FirstOrDefault(block =>
                block.IndexOf("unittest.loader._FailedTest", StringComparison.Ordinal) >= 0);

            if (importFailure != null)
                statistics.CollectionError = Limit(importFailure, CollectionErrorMaxChars);

            return statistics;
        }

        /// <summary>
        /// Names of the executed tests, as the console lines of unittest report them; used only for diagnostics.
        /// </summary>
        internal static int CountUnittestResults(string output)
        {
            if (string.IsNullOrEmpty(output))
                return 0;

            int count = 0;
            foreach (string line in SplitLines(output))
            {
                if (UnittestResultLine.IsMatch(line))
                    count++;
            }

            return count;
        }

        private static string DescribeTestCase(XElement testCase)
        {
            string className = (string)testCase.Attribute("classname");
            string name = (string)testCase.Attribute("name") ?? "test";

            return string.IsNullOrEmpty(className) ? name : className + "::" + name;
        }

        /// <summary>Collection failure of a pytest run, with the framework's own wording; null when the tests were collected.</summary>
        private static string ExtractCollectionError(string text)
        {
            List<string> lines = SplitLines(text);
            for (int i = 0; i < lines.Count; i++)
            {
                if (!PytestCollectionLine.IsMatch(lines[i]))
                    continue;

                string header = lines[i].Trim().Trim('_').Trim();
                var details = new List<string> { header };
                for (int j = i + 1; j < lines.Count && details.Count < 8; j++)
                {
                    string next = lines[j].Trim();
                    if (next.Length == 0 || IsPytestSectionBoundary(next))
                        break;

                    details.Add(next);
                }

                return Limit(string.Join(Environment.NewLine, details), CollectionErrorMaxChars);
            }

            if (PytestCollectionSummary.IsMatch(text))
                return "Stopping after collection errors: the test modules could not be imported.";

            return null;
        }

        private static bool IsPytestSectionBoundary(string line)
        {
            if (line.Length < 4)
                return false;

            return (line[0] == '=' && line[line.Length - 1] == '=')
                || (line[0] == '_' && line[line.Length - 1] == '_');
        }

        /// <summary>
        /// Failed and error lines of pytest's short summary ("FAILED tests/test_app.py::test_x - AssertionError").
        /// </summary>
        private static string ExtractPytestFailures(string text, int maxChars)
        {
            var lines = new List<string>();
            foreach (string line in SplitLines(text))
            {
                if (PytestResultLine.IsMatch(line))
                    lines.Add(line.Trim());
            }

            if (lines.Count == 0)
                return null;

            return Limit(string.Join(Environment.NewLine, lines), maxChars);
        }

        /// <summary>
        /// FAIL/ERROR blocks of unittest, delimited by the lines of '=' and '-' it prints around them.
        /// </summary>
        private static List<string> ExtractUnittestBlocks(string text)
        {
            var blocks = new List<string>();
            List<string> lines = SplitLines(text);

            for (int i = 0; i < lines.Count; i++)
            {
                // The header of a block follows the line of '=' and is the only line that names the test.
                if (!IsSeparator(lines[i]) || lines[i][0] != '=' || i + 1 >= lines.Count)
                    continue;

                string header = lines[i + 1].TrimStart();
                if (!header.StartsWith("FAIL:", StringComparison.Ordinal) && !header.StartsWith("ERROR:", StringComparison.Ordinal))
                    continue;

                var block = new List<string> { lines[i + 1].TrimEnd() };
                for (int j = i + 2; j < lines.Count; j++)
                {
                    string line = lines[j];
                    if (IsSummaryStart(line))
                        break;

                    // The line of '-' after the header is part of the frame; '=' starts the next block and '-' before summary ends this one.
                    if (IsSeparator(line))
                    {
                        if (line[0] == '=')
                            break;

                        string next = j + 1 < lines.Count ? lines[j + 1] : string.Empty;
                        if (string.IsNullOrWhiteSpace(next) || IsSummaryStart(next))
                            break;

                        continue;
                    }

                    block.Add(line.TrimEnd());
                }

                blocks.Add(string.Join(Environment.NewLine, block).Trim());
            }

            return blocks;
        }

        private static HashSet<string> ExtractUnittestBaseTestNames(List<string> blocks)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (string block in blocks)
            {
                string header = FirstMeaningfulLine(block);
                if (string.IsNullOrEmpty(header))
                    continue;

                if (header.StartsWith("FAIL:", StringComparison.Ordinal))
                    header = header.Substring(5).Trim();
                else if (header.StartsWith("ERROR:", StringComparison.Ordinal))
                    header = header.Substring(6).Trim();

                Match match = UnittestBaseTestName.Match(header);
                names.Add(match.Success ? match.Groups["base"].Value : header);
            }

            return names;
        }

        private static int CountDuplicateSkippedSubtests(string text, HashSet<string> failedBaseTests)
        {
            List<string> lines = SplitLines(text);
            var countsByBaseTest = new Dictionary<string, int>(StringComparer.Ordinal);

            for (int i = 0; i < lines.Count; i++)
            {
                string line = lines[i];
                if (IsSeparator(line) || IsSummaryStart(line))
                    break;

                Match match = UnittestSubtestLinePrefix.Match(line);
                if (!match.Success)
                    continue;

                bool isSkipped = UnittestSkippedSuffix.IsMatch(line);
                if (!isSkipped && line.IndexOf(" ... ", StringComparison.Ordinal) < 0 && i + 1 < lines.Count)
                    isSkipped = UnittestSkippedSuffix.IsMatch(lines[i + 1]);

                if (!isSkipped)
                    continue;

                string baseName = match.Groups["base"].Value;
                int existing;
                countsByBaseTest[baseName] = countsByBaseTest.TryGetValue(baseName, out existing) ? existing + 1 : 1;
            }

            int duplicates = 0;
            foreach (KeyValuePair<string, int> entry in countsByBaseTest)
            {
                if (failedBaseTests.Contains(entry.Key))
                    duplicates += entry.Value;
                else if (entry.Value > 1)
                    duplicates += entry.Value - 1;
            }

            return duplicates;
        }

        /// <summary>
        /// Line that ends the block section of a unittest run: its summary.
        /// </summary>
        private static bool IsSummaryStart(string line)
        {
            if (string.IsNullOrEmpty(line))
                return false;

            string trimmed = line.TrimStart();
            return trimmed.StartsWith("Ran ", StringComparison.Ordinal)
                || trimmed.StartsWith("OK", StringComparison.Ordinal)
                || trimmed.StartsWith("FAILED (", StringComparison.Ordinal);
        }

        private static string FormatBlocks(List<string> blocks, int maxChars)
        {
            if (blocks == null || blocks.Count == 0)
                return null;

            string joined = string.Join(Environment.NewLine, blocks);
            return Limit(joined, maxChars);
        }

        private static bool IsSeparator(string line)
        {
            if (string.IsNullOrEmpty(line) || line.Length < 10)
                return false;

            char first = line[0];
            if (first != '=' && first != '-')
                return false;

            for (int i = 1; i < line.Length; i++)
            {
                if (line[i] != first)
                    return false;
            }

            return true;
        }

        /// <summary>Finds the last pytest summary line so arbitrary test output cannot pollute the counts.</summary>
        private static string FindPytestSummaryLine(string text)
        {
            List<string> lines = SplitLines(text);
            string fallback = null;
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                string line = lines[i].Trim();
                if (!PytestSummaryLine.IsMatch(line))
                    continue;

                if (Regex.IsMatch(line, @"\bin\s+\d+(?:\.\d+)?s\b", RegexOptions.CultureInvariant))
                    return line;

                if (fallback == null)
                    fallback = line;
            }

            return fallback;
        }

        /// <summary>Count of a pytest summary token ("3 failed", "1 error", "2 errors") within the summary line.</summary>
        private static int CountOf(string text, string wordPattern)
        {
            if (string.IsNullOrEmpty(text))
                return 0;

            MatchCollection matches = Regex.Matches(text, @"(?<count>\d+)\s+" + wordPattern + @"\b", RegexOptions.CultureInvariant);
            return matches.Count == 0 ? 0 : ParseCount(matches[matches.Count - 1].Groups["count"].Value);
        }

        private static int ParseCount(string value)
        {
            int count;
            return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out count) ? count : 0;
        }

        private static string FirstMeaningfulLine(string text)
        {
            foreach (string line in SplitLines(text))
            {
                string trimmed = line.Trim();
                if (trimmed.Length > 0)
                    return trimmed;
            }

            return null;
        }

        private static string Limit(string value, int maxChars)
        {
            if (string.IsNullOrEmpty(value) || maxChars <= 0 || value.Length <= maxChars)
                return value;

            return value.Substring(0, maxChars) + Environment.NewLine + $"[output truncated to {maxChars} chars]";
        }

        private static List<string> SplitLines(string text)
        {
            return (text ?? string.Empty)
                .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .ToList();
        }
    }
}
