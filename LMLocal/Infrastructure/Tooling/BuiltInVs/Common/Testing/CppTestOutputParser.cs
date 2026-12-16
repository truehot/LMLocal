using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Cpp;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing
{
    /// <summary>Result of one C++ test run in the shape the response needs.</summary>
    internal sealed class CppTestRunStatistics
    {
        public int Total { get; set; }

        public int Passed { get; set; }

        public int Failed { get; set; }

        public int Skipped { get; set; }

        /// <summary>True when the run reported statistics.</summary>
        public bool HasStatistics { get; set; }

        /// <summary>Blocks of failed tests, already limited to the summary budget; null when nothing failed.</summary>
        public string FailureDetails { get; set; }

        /// <summary>Per-test report of the whole run; null when it was not requested or the run produced none.</summary>
        public string DetailedReport { get; set; }

        /// <summary>True when <see cref="DetailedReport"/> comes from the JUnit file rather than from the console log.</summary>
        public bool DetailedFromXml { get; set; }

        /// <summary>Why the run produced no statistics (a crash); null when it reported results.</summary>
        public string CrashDescription { get; set; }
    }

    /// <summary>Parses a C++ test run: the JUnit report, the GoogleTest console fallback and the VSTest console.</summary>
    internal static class CppTestOutputParser
    {
        /// <summary>GoogleTest summary line: "[  PASSED  ] 12 tests." and its FAILED and SKIPPED siblings.</summary>
        private static readonly Regex GoogleTestCountLine = new Regex(
            @"^\[\s*(?<kind>PASSED|FAILED|SKIPPED)\s*\]\s+(?<count>\d+)\s+tests?\b",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>One failed GoogleTest test: "[  FAILED  ] Suite.Test".</summary>
        private static readonly Regex GoogleTestFailedTestLine = new Regex(
            @"^\[\s*FAILED\s*\]\s+(?<name>\S.*?)\s*$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Statistics of one run; the JUnit report wins over the console text.</summary>
        /// <param name="maxChars">Budget of the failure details.</param>
        /// <param name="detailedMaxChars">Budget of the detailed report; 0 skips building it.</param>
        public static CppTestRunStatistics Parse(
            CppTestFrameworkKind kind, CppProcessResult run, string junitXmlPath, int maxChars, int detailedMaxChars)
        {
            var statistics = new CppTestRunStatistics();

            JunitXmlTestStatistics fromXml = JunitXmlTestParser.Parse(junitXmlPath, maxChars, detailedMaxChars, TestNameFormatter(kind));
            if (fromXml.HasStatistics)
            {
                statistics.Total = fromXml.Total;
                statistics.Passed = fromXml.Passed;
                statistics.Failed = fromXml.Failed;
                statistics.Skipped = fromXml.Skipped;
                statistics.HasStatistics = true;
                statistics.FailureDetails = fromXml.FailureDetails;
                statistics.DetailedReport = fromXml.DetailedReport;
                statistics.DetailedFromXml = true;
                return statistics;
            }

            if (kind == CppTestFrameworkKind.VsTestNative)
                return ParseVsTestConsole(run, maxChars, detailedMaxChars);

            if (kind == CppTestFrameworkKind.GoogleTest)
                return ParseGoogleTestConsole(run, maxChars);

            if (run.ExitCode != 0)
                statistics.CrashDescription = DescribeExit(run);

            return statistics;
        }

        /// <summary>GoogleTest console summary, used when the process died before writing its report.</summary>
        internal static CppTestRunStatistics ParseGoogleTestConsole(CppProcessResult run, int maxChars)
        {
            var statistics = new CppTestRunStatistics();
            string output = run.Combined ?? string.Empty;

            int passed = 0;
            int failed = 0;
            int skipped = 0;
            bool hasSummary = false;

            var failedNames = new List<string>();
            foreach (string rawLine in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.TrimEnd();

                Match summary = GoogleTestCountLine.Match(line);
                if (summary.Success)
                {
                    hasSummary = true;
                    int count = ParseCount(summary.Groups["count"].Value);
                    string kind = summary.Groups["kind"].Value;
                    if (string.Equals(kind, "PASSED", StringComparison.OrdinalIgnoreCase))
                    {
                        passed = Math.Max(passed, count);
                    }
                    else if (string.Equals(kind, "FAILED", StringComparison.OrdinalIgnoreCase))
                    {
                        failed = Math.Max(failed, count);
                    }
                    else
                    {
                        skipped = Math.Max(skipped, count);
                    }

                    continue;
                }

                Match failedTest = GoogleTestFailedTestLine.Match(line);
                if (!failedTest.Success)
                    continue;

                string name = failedTest.Groups["name"].Value.Trim();
                if (name.Length > 0 && !failedNames.Contains(name))
                    failedNames.Add(name);
            }

            statistics.Passed = passed;
            statistics.Failed = failed;
            statistics.Skipped = skipped;
            statistics.Total = passed + failed + skipped;
            statistics.HasStatistics = hasSummary && statistics.Total > 0;
            statistics.FailureDetails = FormatFailedNames(failedNames, maxChars);

            if (!statistics.HasStatistics && run.ExitCode != 0)
                statistics.CrashDescription = DescribeExit(run);

            return statistics;
        }

        /// <summary>VSTest console output of a Native Unit Test run, parsed like the .NET legacy branch.</summary>
        internal static CppTestRunStatistics ParseVsTestConsole(CppProcessResult run, int maxChars, int detailedMaxChars)
        {
            var statistics = new CppTestRunStatistics();
            string output = run.Combined ?? string.Empty;

            var counts = TestOutputParser.ParseStatisticsUniversal(output);
            statistics.Total = counts.Total;
            statistics.Passed = counts.Passed;
            statistics.Failed = counts.Failed;
            statistics.Skipped = counts.Skipped;
            statistics.HasStatistics = counts.Total > 0;
            statistics.FailureDetails = TestOutputParser.ExtractFailedDetails(output, maxChars);

            if (detailedMaxChars > 0)
            {
                TestResultSample sample = TestOutputParser.ExtractTestResults(
                    output, TestOutputBudgets.FullOutputMaxTests, detailedMaxChars);
                statistics.DetailedReport = sample.Text;
            }

            if (!statistics.HasStatistics && run.ExitCode != 0)
                statistics.CrashDescription = DescribeExit(run);

            return statistics;
        }

        /// <summary>Why a run left no statistics, with the exit code in its NTSTATUS form.</summary>
        internal static string DescribeExit(CppProcessResult run)
        {
            string exitCode = FormatExitCode(run.ExitCode);
            string tail = LastOutputLine(run.StdErr) ?? LastOutputLine(run.StdOut);

            string text = $"The test binary exited with code {exitCode} before it reported a test result; a crash or an access violation looks like this.";
            return tail == null ? text : text + " Last output: " + tail;
        }

        /// <summary>Test name in the form the framework's own filter accepts, so a reported name can be passed back as 'filter'.</summary>
        internal static Func<string, string, string> TestNameFormatter(CppTestFrameworkKind kind)
        {
            switch (kind)
            {
                case CppTestFrameworkKind.GoogleTest:
                    return (className, name) => string.IsNullOrEmpty(className) ? name : className + "." + name;

                case CppTestFrameworkKind.BoostTest:
                    return (className, name) => string.IsNullOrEmpty(className) ? name : className.Replace('.', '/') + "/" + name;

                default:
                    return (className, name) => name;
            }
        }

        /// <summary>Exit code as Windows prints it: hexadecimal for an NTSTATUS value, decimal otherwise.</summary>
        internal static string FormatExitCode(int exitCode)
        {
            return exitCode < 0
                ? "0x" + unchecked((uint)exitCode).ToString("X8", CultureInfo.InvariantCulture)
                : exitCode.ToString(CultureInfo.InvariantCulture);
        }

        private static string FormatFailedNames(List<string> failedNames, int maxChars)
        {
            if (failedNames.Count == 0)
                return null;

            var details = new StringBuilder();
            foreach (string name in failedNames)
            {
                if (details.Length > 0)
                    details.AppendLine();
                details.Append(name);

                if (maxChars > 0 && details.Length >= maxChars)
                    break;
            }

            return Limit(details.ToString(), maxChars);
        }

        private static string LastOutputLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;

            string[] lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                string line = lines[i].Trim();
                if (line.Length > 0)
                    return line.Length > 200 ? line.Substring(0, 200) + "..." : line;
            }

            return null;
        }

        private static int ParseCount(string value)
        {
            int count;
            return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out count) ? count : 0;
        }

        private static string Limit(string value, int maxChars)
        {
            if (string.IsNullOrEmpty(value) || maxChars <= 0 || value.Length <= maxChars)
                return value;

            return value.Substring(0, maxChars) + Environment.NewLine + $"[output truncated to {maxChars} chars]";
        }
    }
}
