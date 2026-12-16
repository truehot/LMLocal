using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Cpp;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing
{
    /// <summary>Outcome of a C++ test run in the shape the tool response needs.</summary>
    internal sealed class CppTestRunSummary
    {
        public bool Success { get; set; }

        public string Output { get; set; }

        public string ErrorText { get; set; }

        public int Total { get; set; }

        public int Passed { get; set; }

        public int Failed { get; set; }

        public int Skipped { get; set; }
    }

    /// <summary>Runs the built test binary of a C++ project through its framework or vstest.console.exe; it never builds.</summary>
    internal sealed class CppTestRunner
    {
        private const string XmlReportHeader = "===== TEST REPORT (from the JUnit XML written by the test binary) =====";

        private const string ConsoleReportHeader = "===== TEST RESULTS (from the console log) =====";

        private const string ConsoleOutputHeader = "===== CONSOLE OUTPUT =====";

        private readonly ICppToolchainLocator _locator;
        private readonly ICppProcessRunner _runner;
        private readonly ICppTestFrameworkDetector _detector;

        internal CppTestRunner(
            ICppToolchainLocator locator = null,
            ICppProcessRunner runner = null,
            ICppTestFrameworkDetector detector = null)
        {
            _runner = runner ?? new CppProcessRunner();
            _locator = locator ?? (runner == null ? CppToolchainLocator.Shared : new CppToolchainLocator(_runner));
            _detector = detector ?? new CppTestFrameworkDetector(_runner);
        }

        /// <summary>Runs the tests within one timeout shared by detection, the VSTest search and the run; cancellation throws.</summary>
        public async Task<CppTestRunSummary> RunAsync(
            CppTestTarget target,
            string normalizedFilter,
            bool includeFullOutput,
            TimeSpan timeout,
            CancellationToken cancellationToken,
            int reservedChars = 0)
        {
            if (target == null)
                throw new ArgumentNullException(nameof(target));

            var stopwatch = Stopwatch.StartNew();
            TimeSpan remaining;

            if (!TryGetRemaining(timeout, stopwatch, cancellationToken, out remaining))
                return TimedOut(timeout);

            CppTestFrameworkDetection detection = await _detector
                .DetectAsync(target, remaining, cancellationToken)
                .ConfigureAwait(false);
            if (!TryGetRemaining(timeout, stopwatch, cancellationToken, out remaining))
                return TimedOut(timeout);
            if (!detection.Success)
                return Failure(detection.Error);

            string filterError = CppTestArgumentsBuilder.ValidateFilter(detection.Kind, normalizedFilter);
            if (filterError != null)
                return Failure(filterError);

            string executablePath = target.TestBinaryPath;
            if (RequiresVsTest(detection.Kind))
            {
                CppToolchainLocateResult located = await _locator
                    .TryLocateVsTestAsync(remaining, cancellationToken)
                    .ConfigureAwait(false);
                if (!TryGetRemaining(timeout, stopwatch, cancellationToken, out remaining))
                    return TimedOut(timeout);
                if (!located.Success)
                    return Failure(located.Error);

                executablePath = located.Path;
            }

            if (!TryGetRemaining(timeout, stopwatch, cancellationToken, out remaining))
                return TimedOut(timeout);

            string junitXmlPath = WritesJunitReport(detection.Kind) ? CppTestArgumentsBuilder.CreateJunitXmlPath() : null;
            List<string> arguments = BuildArguments(detection.Kind, target, normalizedFilter, junitXmlPath);

            CppProcessResult run;
            CppTestRunStatistics statistics;
            try
            {
                run = await _runner
                    .RunAsync(executablePath, arguments, target.ProjectDirectory, remaining, cancellationToken)
                    .ConfigureAwait(false);

                statistics = CppTestOutputParser.Parse(
                    detection.Kind,
                    run,
                    junitXmlPath,
                    TestOutputBudgets.SummaryMaxChars,
                    includeFullOutput ? Math.Max(0, TestOutputBudgets.FullOutputMaxChars - reservedChars) : 0);
            }
            finally
            {
                DeleteReport(junitXmlPath);
            }

            if (run.TimedOut)
                return TimedOut(timeout);

            return Summarize(detection.Kind, target, run, statistics, normalizedFilter, includeFullOutput, reservedChars);
        }

        /// <summary>Arguments of the detected runner; a Native Unit Test goes through VSTest.</summary>
        internal static List<string> BuildArguments(
            CppTestFrameworkKind kind, CppTestTarget target, string normalizedFilter, string junitXmlPath)
        {
            switch (kind)
            {
                case CppTestFrameworkKind.VsTestNative:
                    return CppTestArgumentsBuilder.BuildVsTestArguments(target.TestBinaryPath, target.Platform, normalizedFilter);

                case CppTestFrameworkKind.GoogleTest:
                    return CppTestArgumentsBuilder.BuildGoogleTestArguments(normalizedFilter, junitXmlPath);

                case CppTestFrameworkKind.Catch2:
                    return CppTestArgumentsBuilder.BuildCatch2Arguments(normalizedFilter, junitXmlPath);

                case CppTestFrameworkKind.Doctest:
                    return CppTestArgumentsBuilder.BuildDoctestArguments(normalizedFilter, junitXmlPath);

                case CppTestFrameworkKind.BoostTest:
                    return CppTestArgumentsBuilder.BuildBoostTestArguments(normalizedFilter, junitXmlPath);

                default:
                    return new List<string>();
            }
        }

        internal static bool RequiresVsTest(CppTestFrameworkKind kind)
        {
            return kind == CppTestFrameworkKind.VsTestNative;
        }

        internal static bool WritesJunitReport(CppTestFrameworkKind kind)
        {
            return kind == CppTestFrameworkKind.GoogleTest
                || kind == CppTestFrameworkKind.Catch2
                || kind == CppTestFrameworkKind.Doctest
                || kind == CppTestFrameworkKind.BoostTest;
        }

        private static CppTestRunSummary Summarize(
            CppTestFrameworkKind kind,
            CppTestTarget target,
            CppProcessResult run,
            CppTestRunStatistics statistics,
            string normalizedFilter,
            bool includeFullOutput,
            int reservedChars)
        {
            bool success = run.ExitCode == 0 && statistics.Total > 0 && statistics.Failed == 0;

            return new CppTestRunSummary
            {
                Success = success,
                Output = BuildOutput(kind, target, run, statistics, includeFullOutput, reservedChars),
                ErrorText = BuildErrorText(target, run, statistics, normalizedFilter, success),
                Total = statistics.Total,
                Passed = statistics.Passed,
                Failed = statistics.Failed,
                Skipped = statistics.Skipped
            };
        }

        /// <summary>Error text of the run; an explicit cause wins over the generic one.</summary>
        private static string BuildErrorText(
            CppTestTarget target, CppProcessResult run, CppTestRunStatistics statistics, string normalizedFilter, bool success)
        {
            if (statistics.CrashDescription != null)
                return statistics.CrashDescription;

            if (statistics.Total == 0)
            {
                string filter = CppTestArgumentsBuilder.DescribeFilter(normalizedFilter);
                return filter != null
                    ? $"0 tests matched filter '{filter}'."
                    : $"No tests were found in '{target.DisplayPath}'.";
            }

            if (success)
                return null;

            if (statistics.Failed > 0)
                return $"Tests failed. Passed: {statistics.Passed}, Failed: {statistics.Failed}, Skipped: {statistics.Skipped}.";

            return $"The test binary exited with code {CppTestOutputParser.FormatExitCode(run.ExitCode)}.";
        }

        private static string BuildOutput(
            CppTestFrameworkKind kind,
            CppTestTarget target,
            CppProcessResult run,
            CppTestRunStatistics statistics,
            bool includeFullOutput,
            int reservedChars)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Runner: {DescribeRunner(kind)} ({Path.GetFileName(target.TestBinaryPath)})");

            if (statistics.Total == 0)
                sb.AppendLine("No tests were executed.");
            else
                sb.AppendLine($"Total: {statistics.Total}, Passed: {statistics.Passed}, Failed: {statistics.Failed}, Skipped: {statistics.Skipped}");

            if (!string.IsNullOrEmpty(statistics.FailureDetails))
            {
                sb.AppendLine();
                sb.AppendLine("Failed tests:");
                sb.AppendLine(statistics.FailureDetails);
            }
            else if (!statistics.HasStatistics)
            {
                string diagnostic = LimitText(run.Combined, TestOutputBudgets.SummaryMaxChars);
                if (!string.IsNullOrWhiteSpace(diagnostic))
                {
                    sb.AppendLine();
                    sb.AppendLine(diagnostic);
                }
            }

            string summary = sb.ToString();
            if (!includeFullOutput)
                return summary;

            if (statistics.Total > TestOutputBudgets.FullOutputMaxTests)
            {
                string note = $"[NOTE] include_full_output was ignored because {statistics.Total} tests ran (limit: {TestOutputBudgets.FullOutputMaxTests}); summary returned. To get the full log, narrow 'filter' to the tests you are diagnosing.";
                return note + Environment.NewLine + summary;
            }

            int budget = TestOutputBudgets.FullOutputMaxChars - reservedChars - summary.Length;
            if (budget <= 0)
                return summary;

            var details = new StringBuilder();
            int remaining = budget;

            if (!string.IsNullOrEmpty(statistics.DetailedReport))
            {
                AppendSection(details, ref remaining,
                    statistics.DetailedFromXml ? XmlReportHeader : ConsoleReportHeader,
                    statistics.DetailedReport);

                if (statistics.DetailedFromXml)
                    AppendSection(details, ref remaining, ConsoleOutputHeader, run.Combined);
            }
            else
            {
                AppendSection(details, ref remaining, ConsoleOutputHeader, run.Combined);
            }

            return summary + details.ToString();
        }

        /// <summary>Appends one section while the budget allows.</summary>
        private static void AppendSection(StringBuilder details, ref int remaining, string header, string body)
        {
            if (remaining <= 0 || string.IsNullOrWhiteSpace(body))
                return;

            string prefix = Environment.NewLine + header + Environment.NewLine;
            int bodyBudget = remaining - prefix.Length;
            if (bodyBudget <= 0)
                return;

            string limited = LimitText(body.TrimEnd(), bodyBudget);
            details.Append(prefix);
            details.Append(limited);
            remaining -= prefix.Length + limited.Length;
        }

        private static string DescribeRunner(CppTestFrameworkKind kind)
        {
            switch (kind)
            {
                case CppTestFrameworkKind.VsTestNative: return "vstest.console.exe (Native Unit Test)";
                case CppTestFrameworkKind.GoogleTest: return "GoogleTest";
                case CppTestFrameworkKind.Catch2: return "Catch2";
                case CppTestFrameworkKind.Doctest: return "doctest";
                case CppTestFrameworkKind.BoostTest: return "Boost.Test";
                default: return "test binary";
            }
        }

        private static string LimitText(string value, int maxChars)
        {
            if (string.IsNullOrEmpty(value) || maxChars <= 0 || value.Length <= maxChars)
                return value;

            return value.Substring(0, maxChars) + Environment.NewLine + $"[output truncated to {maxChars} chars]";
        }

        /// <summary>Budget left after a stage; a user cancellation wins over an exhausted budget, which wins over the stage's own error.</summary>
        private static bool TryGetRemaining(TimeSpan timeout, Stopwatch stopwatch, CancellationToken cancellationToken, out TimeSpan remaining)
        {
            cancellationToken.ThrowIfCancellationRequested();
            remaining = timeout - stopwatch.Elapsed;
            return remaining > TimeSpan.Zero;
        }

        /// <summary>Timeout failure that names the whole budget of the call, not the part left for the last stage.</summary>
        private static CppTestRunSummary TimedOut(TimeSpan timeout)
        {
            int seconds = Math.Max(1, (int)Math.Round(timeout.TotalSeconds, MidpointRounding.AwayFromZero));
            return Failure($"Test execution timed out after {seconds} s.");
        }

        private static CppTestRunSummary Failure(string errorText)
        {
            return new CppTestRunSummary { Success = false, Output = errorText, ErrorText = errorText };
        }

        private static void DeleteReport(string junitXmlPath)
        {
            if (string.IsNullOrEmpty(junitXmlPath))
                return;

            try
            {
                if (File.Exists(junitXmlPath))
                    File.Delete(junitXmlPath);
            }
            catch (Exception ex)
            {
                InternalLogger.Debug($"CppTestRunner: cannot delete the report '{junitXmlPath}': {ex.Message}");
            }
        }
    }
}
