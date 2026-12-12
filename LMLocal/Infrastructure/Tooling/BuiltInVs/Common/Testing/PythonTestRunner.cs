using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Python;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing
{
    /// <summary>
    /// One Python test run target: how the folder is derived from the requested path and how the runner is pointed at it.
    /// </summary>
    internal sealed class PythonTestTarget
    {
        public PythonTestTarget(
            string solutionDirectory,
            string workingDirectory,
            string displayPath,
            string targetArgument = null,
            string discoveryPattern = null,
            string configurationFile = null,
            string pyProjectPath = null,
            string startDirectory = null,
            string unittestTargetFile = null)
        {
            SolutionDirectory = solutionDirectory;
            WorkingDirectory = workingDirectory;
            DisplayPath = displayPath;
            TargetArgument = targetArgument;
            DiscoveryPattern = discoveryPattern;
            ConfigurationFile = configurationFile;
            PyProjectPath = pyProjectPath;
            StartDirectory = string.IsNullOrWhiteSpace(startDirectory) ? "." : startDirectory;
            UnittestTargetFile = unittestTargetFile;
        }

        /// <summary>Solution folder, used to find a virtual environment and to shorten message paths.</summary>
        public string SolutionDirectory { get; }

        /// <summary>Folder the runner is started in.</summary>
        public string WorkingDirectory { get; }

        /// <summary>Path shown in the response and in the "no tests" message.</summary>
        public string DisplayPath { get; }

        /// <summary>Positional target of pytest (a file or a folder); null to run everything below the working directory.</summary>
        public string TargetArgument { get; }

        /// <summary>Pattern of <c>unittest discover -p</c>, e.g. from <c>.pyproj</c> <c>UnitTestPattern</c>.</summary>
        public string DiscoveryPattern { get; }

        /// <summary>Configuration file passed with <c>pytest -c</c>; null when the project has none.</summary>
        public string ConfigurationFile { get; }

        /// <summary>Project file whose interpreter and test framework settings are honoured.</summary>
        public string PyProjectPath { get; }

        /// <summary>Start directory passed to <c>unittest discover -s</c>.</summary>
        public string StartDirectory { get; }

        /// <summary>Single <c>.py</c> file path relative to the working directory for direct <c>python -m unittest</c> execution.</summary>
        public string UnittestTargetFile { get; }
    }

    /// <summary>
    /// Outcome of a Python test run in the shape the tool response needs.
    /// </summary>
    internal sealed class PythonTestRunSummary
    {
        public bool Success { get; set; }
        public string Output { get; set; }
        public string ErrorText { get; set; }
        public int Total { get; set; }
        public int Passed { get; set; }
        public int Failed { get; set; }
        public int Skipped { get; set; }
    }

    /// <summary>
    /// Runs a Python project's tests with pytest or unittest, parses the result and builds the response text within the
    /// shared output budgets.
    /// </summary>
    internal sealed class PythonTestRunner
    {
        private const int FailureDetailsMaxChars = TestOutputBudgets.SummaryMaxChars;

        private readonly IPythonExecutableLocator _locator;
        private readonly IPythonProcessRunner _runner;
        private readonly IPythonTestRunnerDetector _detector;

        internal PythonTestRunner(
            IPythonExecutableLocator locator = null,
            IPythonProcessRunner runner = null,
            IPythonTestRunnerDetector detector = null)
        {
            _runner = runner ?? new PythonProcessRunner();
            _locator = locator ?? (runner == null ? PythonExecutableLocator.Shared : new PythonExecutableLocator(_runner));
            _detector = detector ?? new PythonTestRunnerDetector(_runner);
        }

        /// <summary>
        /// Runs the tests of the target; a user cancellation throws, a timeout becomes a failure with its own message.
        /// </summary>
        public async Task<PythonTestRunSummary> RunAsync(
            PythonTestTarget target,
            string normalizedFilter,
            bool includeFullOutput,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            PythonExecutable python;
            string locateError;
            if (!_locator.TryLocate(target.WorkingDirectory, target.SolutionDirectory, target.PyProjectPath, out python, out locateError))
                return Failure(locateError ?? PythonExecutableLocator.MissingPythonError);

            PythonTestRunnerKind kind = await _detector
                .DetectAsync(python, target.WorkingDirectory, target.PyProjectPath, cancellationToken)
                .ConfigureAwait(false);

            string junitXmlPath = kind == PythonTestRunnerKind.Pytest ? PythonTestArgumentsBuilder.CreateJunitXmlPath() : null;
            List<string> arguments;
            if (kind == PythonTestRunnerKind.Pytest)
            {
                arguments = PythonTestArgumentsBuilder.BuildPytestArguments(
                    normalizedFilter,
                    target.ConfigurationFile,
                    target.TargetArgument,
                    junitXmlPath);
            }
            else if (!string.IsNullOrEmpty(target.UnittestTargetFile))
            {
                arguments = PythonTestArgumentsBuilder.BuildUnittestFileArguments(
                    normalizedFilter,
                    target.UnittestTargetFile);
            }
            else
            {
                string topLevelDirectory = ResolveUnittestTopLevelDirectory(target.WorkingDirectory, target.StartDirectory);
                arguments = PythonTestArgumentsBuilder.BuildUnittestArguments(
                    normalizedFilter,
                    target.DiscoveryPattern,
                    target.StartDirectory,
                    topLevelDirectory);
            }

            PythonProcessResult run;
            PythonTestStatistics statistics;
            try
            {
                run = await _runner
                    .RunAsync(python, arguments, target.WorkingDirectory, timeout, cancellationToken)
                    .ConfigureAwait(false);

                if (run.Cancelled)
                    throw new OperationCanceledException("Test execution was cancelled before completion.", cancellationToken);

                statistics = Parse(kind, run, junitXmlPath);
            }
            finally
            {
                DeleteReport(junitXmlPath);
            }

            if (run.TimedOut)
            {
                int seconds = Math.Max(1, (int)Math.Round(timeout.TotalSeconds, MidpointRounding.AwayFromZero));
                string timeoutText = $"Test execution timed out after {seconds} s.";
                return Failure(timeoutText);
            }

            return Summarize(target, python, kind, run, statistics, normalizedFilter, includeFullOutput);
        }

        private static PythonTestStatistics Parse(PythonTestRunnerKind kind, PythonProcessResult run, string junitXmlPath)
        {
            PythonTestStatistics statistics = null;
            if (kind == PythonTestRunnerKind.Pytest && junitXmlPath != null)
                statistics = PythonTestOutputParser.ParseJunitXml(junitXmlPath, FailureDetailsMaxChars);

            if (statistics != null && statistics.HasStatistics)
                return statistics;

            return kind == PythonTestRunnerKind.Pytest
                ? PythonTestOutputParser.ParsePytest(run.Combined, run.ExitCode, FailureDetailsMaxChars)
                : PythonTestOutputParser.ParseUnittest(run.Combined, FailureDetailsMaxChars);
        }

        private static PythonTestRunSummary Summarize(
            PythonTestTarget target,
            PythonExecutable python,
            PythonTestRunnerKind kind,
            PythonProcessResult run,
            PythonTestStatistics statistics,
            string normalizedFilter,
            bool includeFullOutput)
        {
            string runnerName = kind == PythonTestRunnerKind.Pytest ? "pytest" : "unittest";
            bool success = run.ExitCode == 0 && statistics.Total > 0 && statistics.Failed == 0 && statistics.CollectionError == null;

            string errorText = BuildErrorText(target, kind, run, statistics, normalizedFilter, success, runnerName);
            string output = BuildOutput(python, kind, runnerName, run, statistics, includeFullOutput);

            return new PythonTestRunSummary
            {
                Success = success,
                Output = output,
                ErrorText = errorText,
                Total = statistics.Total,
                Passed = statistics.Passed,
                Failed = statistics.Failed,
                Skipped = statistics.Skipped
            };
        }

        /// <summary>
        /// An explicit cause always wins over the generic message: a collection error or a "no tests" note explains far
        /// more than "tests failed".
        /// </summary>
        private static string BuildErrorText(
            PythonTestTarget target,
            PythonTestRunnerKind kind,
            PythonProcessResult run,
            PythonTestStatistics statistics,
            string normalizedFilter,
            bool success,
            string runnerName)
        {
            if (statistics.CollectionError != null)
                return "Test collection failed: " + statistics.CollectionError;

            if (statistics.Total == 0 && IsNoTestsExit(kind, run, statistics))
            {
                string filter = PythonTestArgumentsBuilder.DescribeFilter(normalizedFilter);
                return filter != null
                    ? $"0 tests matched filter '{filter}'."
                    : $"No tests were found in '{target.DisplayPath}'.";
            }

            if (success)
                return null;

            if (statistics.Failed > 0)
                return $"Tests failed. Passed: {statistics.Passed}, Failed: {statistics.Failed}, Skipped: {statistics.Skipped}.";

            string tail = LastLine(run.StdErr) ?? LastLine(run.StdOut);
            string exit = $"{runnerName} exited with code {run.ExitCode}.";
            return tail == null ? exit : exit + " " + tail;
        }

        private static bool IsNoTestsExit(PythonTestRunnerKind kind, PythonProcessResult run, PythonTestStatistics statistics)
        {
            if (kind == PythonTestRunnerKind.Pytest)
                return run.ExitCode == 0 || run.ExitCode == 5;

            return (run.ExitCode == 0 || run.ExitCode == 5) && statistics.HasStatistics;
        }

        /// <summary>Returns <c>"."</c> for <c>unittest discover -t</c> only when every directory segment under the working dir is a Python package (<c>__init__.py</c>).</summary>
        internal static string ResolveUnittestTopLevelDirectory(string workingDirectory, string startDirectory)
        {
            if (string.IsNullOrWhiteSpace(workingDirectory) || string.IsNullOrWhiteSpace(startDirectory))
                return null;

            string trimmed = startDirectory.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (trimmed.Length == 0 || trimmed == ".")
                return null;

            string[] segments = trimmed.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
                return null;

            string current = workingDirectory;
            foreach (string segment in segments)
            {
                if (segment == "." || segment == "..")
                    return null;

                current = Path.Combine(current, segment);
                if (!File.Exists(Path.Combine(current, "__init__.py")))
                    return null;
            }

            return ".";
        }

        private static string BuildOutput(
            PythonExecutable python,
            PythonTestRunnerKind kind,
            string runnerName,
            PythonProcessResult run,
            PythonTestStatistics statistics,
            bool includeFullOutput)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"Runner: {runnerName} ({python.Description})");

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
            else if (statistics.Total == 0 && !IsNoTestsExit(kind, run, statistics))
            {
                string diagnostic = (run.Combined ?? string.Empty).Trim();
                if (diagnostic.Length > FailureDetailsMaxChars)
                    diagnostic = diagnostic.Substring(0, FailureDetailsMaxChars) + Environment.NewLine + $"[output truncated to {FailureDetailsMaxChars} chars]";
                if (diagnostic.Length > 0)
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

            string header = Environment.NewLine + "===== CONSOLE OUTPUT =====" + Environment.NewLine;
            int budget = TestOutputBudgets.FullOutputMaxChars - summary.Length - header.Length;
            if (budget <= 0)
                return summary;

            string log = run.Combined ?? string.Empty;
            if (log.Length > budget)
            {
                string markerTemplate = Environment.NewLine + "[output truncated to 00000 chars]";
                int kept = Math.Max(0, budget - markerTemplate.Length);
                log = log.Substring(0, kept) + Environment.NewLine + $"[output truncated to {kept} chars]";
            }

            return summary + header + log;
        }

        private static string LastLine(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
                return null;

            string[] lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = lines.Length - 1; i >= 0; i--)
            {
                string trimmed = lines[i].Trim();
                if (trimmed.Length > 0)
                    return trimmed.Length > 200 ? trimmed.Substring(0, 200) + "..." : trimmed;
            }

            return null;
        }

        private static PythonTestRunSummary Failure(string errorText)
        {
            return new PythonTestRunSummary { Success = false, Output = errorText, ErrorText = errorText };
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
                InternalLogger.Debug($"PythonTestRunner: cannot delete the report '{junitXmlPath}': {ex.Message}");
            }
        }

        /// <summary>Nearest ancestor with Python project markers up to the solution folder; falls back to the solution folder when inside it.</summary>
        internal static string FindProjectRoot(string startDirectory, string solutionDirectory)
        {
            if (string.IsNullOrEmpty(startDirectory) || !Directory.Exists(startDirectory))
                return startDirectory;

            string current = Path.GetFullPath(startDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string solutionRoot = string.IsNullOrEmpty(solutionDirectory)
                ? null
                : Path.GetFullPath(solutionDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            bool reachedSolutionRoot = false;

            while (!string.IsNullOrEmpty(current))
            {
                if (HasProjectRootMarker(current))
                    return current;

                if (solutionRoot != null && string.Equals(current, solutionRoot, StringComparison.OrdinalIgnoreCase))
                {
                    reachedSolutionRoot = true;
                    break;
                }

                string parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                    break;

                current = parent;
            }

            return reachedSolutionRoot && Directory.Exists(solutionRoot) ? solutionRoot : startDirectory;
        }

        private static bool HasProjectRootMarker(string directory)
        {
            foreach (string fileName in ProjectRootMarkerFileNames)
            {
                if (File.Exists(Path.Combine(directory, fileName)))
                    return true;
            }

            try
            {
                return Directory.GetFiles(directory, "*.pyproj", SearchOption.TopDirectoryOnly).Length > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static readonly string[] ProjectConfigurationFileNames =
        {
            "pyproject.toml", "pytest.ini", "setup.cfg", "tox.ini"
        };

        internal static readonly string[] ProjectRootMarkerFileNames =
        {
            "pyproject.toml", "pytest.ini", "setup.cfg", "tox.ini", "setup.py", "requirements.txt"
        };

        internal static readonly string[] PytestConfigurationFileNames =
        {
            "pytest.ini", "pyproject.toml", "setup.cfg", "tox.ini"
        };
    }
}
