using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using LMLocal.Core.Common;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing
{
    /// <summary>Counts and failure text of a JUnit XML report.</summary>
    internal sealed class JunitXmlTestStatistics
    {
        public int Total { get; set; }

        public int Passed { get; set; }

        public int Failed { get; set; }

        public int Skipped { get; set; }

        /// <summary>True when the report contained test cases.</summary>
        public bool HasStatistics { get; set; }

        /// <summary>Blocks of failed tests, already limited to the summary budget; null when nothing failed.</summary>
        public string FailureDetails { get; set; }

        /// <summary>Collection or import failure of the run; null when the tests were collected.</summary>
        public string CollectionError { get; set; }

        /// <summary>Per-test report of every result, passed and skipped included; null when it was not requested.</summary>
        public string DetailedReport { get; set; }
    }

    /// <summary>Parses a JUnit XML report with DTD processing prohibited.</summary>
    internal static class JunitXmlTestParser
    {
        private const int CollectionErrorMaxChars = 2000;

        /// <summary>Marker of a detailed report that hit its budget.</summary>
        private const string DetailedTruncationMarker = "[details truncated]";

        /// <summary>Statistics of the report; empty when the file is missing or broken.</summary>
        /// <param name="maxChars">Budget of <see cref="JunitXmlTestStatistics.FailureDetails"/>.</param>
        /// <param name="detailedMaxChars">Budget of <see cref="JunitXmlTestStatistics.DetailedReport"/>; 0 skips building it.</param>
        /// <param name="describeTestCase">Test name from <c>classname</c> and <c>name</c>; <c>classname::name</c> by default.</param>
        public static JunitXmlTestStatistics Parse(
            string xmlPath,
            int maxChars = TestOutputBudgets.SummaryMaxChars,
            int detailedMaxChars = 0,
            Func<string, string, string> describeTestCase = null)
        {
            if (describeTestCase == null)
                describeTestCase = DescribeAsPath;

            var statistics = new JunitXmlTestStatistics();
            if (string.IsNullOrEmpty(xmlPath) || !File.Exists(xmlPath))
                return statistics;

            try
            {
                XDocument document = Load(xmlPath);

                var failureBlocks = new List<string>();
                int failureBudget = Math.Max(0, maxChars);
                var detailed = detailedMaxChars > 0 ? new StringBuilder() : null;
                int detailedBudget = detailedMaxChars;

                foreach (XElement testCase in document.Descendants().Where(e => e.Name.LocalName == "testcase"))
                {
                    statistics.Total++;

                    string name = describeTestCase((string)testCase.Attribute("classname"), (string)testCase.Attribute("name") ?? "test");
                    string skipMessage;
                    bool skipped = IsSkipped(testCase, out skipMessage);
                    bool failed = false;
                    string failureText = null;
                    string failureDetailText = null;

                    foreach (XElement child in testCase.Elements())
                    {
                        if (child.Name.LocalName != "failure" && child.Name.LocalName != "error")
                            continue;

                        failed = true;
                        string messageValue = ((string)child.Attribute("message"))?.Trim();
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

                        if (!string.IsNullOrWhiteSpace(text))
                            failureText = string.IsNullOrEmpty(failureText) ? text : failureText + Environment.NewLine + text;

                        string detail = CombineFailureText(messageValue, bodyValue);
                        if (!string.IsNullOrWhiteSpace(detail))
                            failureDetailText = string.IsNullOrEmpty(failureDetailText) ? detail : failureDetailText + Environment.NewLine + detail;
                    }

                    if (skipped)
                    {
                        statistics.Skipped++;
                        AppendDetailed(detailed, ref detailedBudget, "SKIPPED " + name + (string.IsNullOrEmpty(skipMessage) ? string.Empty : ": " + skipMessage));
                        continue;
                    }

                    if (!failed)
                    {
                        statistics.Passed++;
                        AppendDetailed(detailed, ref detailedBudget, "PASSED  " + name);
                        continue;
                    }

                    statistics.Failed++;
                    if (failureBudget > 0)
                    {
                        string block = string.IsNullOrEmpty(failureText) ? name : name + Environment.NewLine + failureText.Trim();
                        if (block.Length > failureBudget)
                            block = block.Substring(0, failureBudget);

                        failureBlocks.Add(block);
                        failureBudget -= block.Length + Environment.NewLine.Length;
                    }

                    AppendDetailed(detailed, ref detailedBudget, "FAILED  " + name +
                        (string.IsNullOrWhiteSpace(failureDetailText) ? string.Empty : Environment.NewLine + failureDetailText.Trim()));
                }

                statistics.HasStatistics = statistics.Total > 0;
                statistics.FailureDetails = failureBlocks.Count == 0 ? null : string.Join(Environment.NewLine, failureBlocks);
                statistics.DetailedReport = detailed == null ? null : AppendSuiteOutput(document, detailed, detailedBudget);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"JunitXmlTestParser: cannot read the JUnit report '{xmlPath}'", ex);
            }

            return statistics;
        }

        private static XDocument Load(string path)
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                IgnoreWhitespace = true,
                MaxCharactersInDocument = 20L * 1024 * 1024
            };

            using (var reader = XmlReader.Create(path, settings))
                return XDocument.Load(reader);
        }

        private static string DescribeAsPath(string className, string name)
        {
            return string.IsNullOrEmpty(className) ? name : className + "::" + name;
        }

        /// <summary>A skipped test: a <c>skipped</c> element or the GoogleTest <c>status="notrun"</c> of a disabled test.</summary>
        private static bool IsSkipped(XElement testCase, out string message)
        {
            message = null;

            foreach (XElement child in testCase.Elements())
            {
                if (child.Name.LocalName != "skipped")
                    continue;

                message = ((string)child.Attribute("message"))?.Trim();
                if (string.IsNullOrEmpty(message))
                    message = child.Value?.Trim();

                return true;
            }

            if (string.Equals((string)testCase.Attribute("status"), "notrun", StringComparison.OrdinalIgnoreCase))
                return true;

            return string.Equals((string)testCase.Attribute("result"), "skipped", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Message and body of a failure without repeating one inside the other.</summary>
        private static string CombineFailureText(string message, string body)
        {
            if (string.IsNullOrEmpty(message))
                return body;

            if (string.IsNullOrEmpty(body))
                return message;

            if (body.IndexOf(message, StringComparison.Ordinal) >= 0)
                return body;

            if (message.IndexOf(body, StringComparison.Ordinal) >= 0)
                return message;

            return message + Environment.NewLine + body;
        }

        /// <summary>Appends each distinct <c>system-out</c> and <c>system-err</c> block once.</summary>
        private static string AppendSuiteOutput(XDocument document, StringBuilder detailed, int remainingBudget)
        {
            if (remainingBudget <= 0)
                return detailed.ToString();

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (XElement element in document.Descendants())
            {
                if (element.Name.LocalName != "system-out" && element.Name.LocalName != "system-err")
                    continue;

                string text = element.Value?.Trim();
                if (string.IsNullOrEmpty(text) || !seen.Add(text))
                    continue;

                string block = "===== " + element.Name.LocalName.ToUpperInvariant() + " =====" + Environment.NewLine + text;
                AppendDetailed(detailed, ref remainingBudget, block);
                if (remainingBudget <= 0)
                    break;
            }

            return detailed.ToString();
        }

        private static void AppendDetailed(StringBuilder detailed, ref int remainingBudget, string block)
        {
            if (detailed == null || remainingBudget <= 0)
                return;

            if (detailed.Length > 0)
            {
                detailed.AppendLine();
                remainingBudget -= Environment.NewLine.Length;
            }

            if (block.Length > remainingBudget)
            {
                int keep = Math.Max(0, remainingBudget - DetailedTruncationMarker.Length - Environment.NewLine.Length);
                detailed.AppendLine(block.Substring(0, Math.Min(keep, block.Length)).TrimEnd());
                detailed.Append(DetailedTruncationMarker);
                remainingBudget = 0;
                return;
            }

            detailed.Append(block);
            remainingBudget -= block.Length;
        }

        private static string Limit(string value, int maxChars)
        {
            if (string.IsNullOrEmpty(value) || maxChars <= 0 || value.Length <= maxChars)
                return value;

            return value.Substring(0, maxChars) + Environment.NewLine + $"[output truncated to {maxChars} chars]";
        }
    }
}
