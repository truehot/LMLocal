using EnvDTE;
using LMLocal.Core.Common;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.Abstractions;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Abstractions;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Parameters;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Cpp;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Projects;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Python;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing;
using LMLocal.Infrastructure.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Threading;
using Newtonsoft.Json;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations
{
    internal interface IRunTests : IBuiltInTool { }

    /// <summary>
    /// Runs tests for a single .NET project in the configuration the active solution configuration maps the project
    /// to - the same configuration <c>build_solution</c> builds.
    /// </summary>
    internal class RunTests : IRunTests, IBuiltInToolAppliedTimeout
    {
        private readonly IVsDependencies _vsDependencies;
        private readonly IWorkspaceContext _workspace;
        private readonly IPathResolver _pathResolver;
        private readonly IFileSystem _fileSystem;
        private readonly IToolPathResolver _toolPathResolver;
        private readonly IPythonExecutableLocator _pythonLocator;
        private readonly PythonTestRunner _pythonTestRunner;
        private readonly CppTestRunner _cppTestRunner;

        private static readonly TimeSpan TestRunTimeout = TimeSpan.FromMinutes(10);

        /// <summary>
        /// .NET project files that <c>dotnet test</c> / <c>dotnet vstest</c> run the same way regardless of language.
        /// </summary>
        private static readonly string[] SupportedProjectExtensions = { ".csproj", ".vbproj", ".fsproj" };

        private const string CppProjectExtension = ".vcxproj";

        private const int MaxSummaryOutputChars = TestOutputBudgets.SummaryMaxChars;
        private const int CompletionErrorMaxChars = 200;

        /// <summary>
        /// Detailed output is given for a run of at most this many tests; a larger run returns the summary with a note, so a
        /// filter matching thousands of tests cannot flood the conversation.
        /// </summary>
        private const int FullOutputMaxTests = TestOutputBudgets.FullOutputMaxTests;

        /// <summary>
        /// Hard limit of the whole detailed <c>test_run_output</c>: statistics, headers, notes and exit code included.
        /// </summary>
        private const int FullOutputMaxChars = TestOutputBudgets.FullOutputMaxChars;

        /// <summary>
        /// Part of <see cref="FullOutputMaxChars"/> kept for statistics, headers, the note and the exit code, so sampled
        /// results can never push the response over the limit.
        /// </summary>
        private const int FullOutputReservedChars = TestOutputBudgets.FullOutputReservedChars;

        /// <summary>
        /// Most of stderr a limited detailed output keeps, taken from its end; the rest of the budget goes to the results.
        /// </summary>
        private const int FullOutputStderrMaxChars = TestOutputBudgets.FullOutputStderrMaxChars;

        public string ToolName => "run_tests";
        public ToolAccessLevel AccessLevel => ToolAccessLevel.Execution;

        public WorkspaceSupport SupportedWorkspaces => WorkspaceSupport.SolutionOrFolder;

        /// <summary>
        /// Default run budget. A caller with less time (SubAgent) passes a smaller value through the budget-aware overload.
        /// </summary>
        public ToolExecutionLimits TimeoutLimits { get; } = new ToolExecutionLimits(TestRunTimeout);

        public RunTests(
            IVsDependencies vsDependencies,
            IWorkspaceContext workspace,
            IPathResolver pathResolver,
            IFileSystem fileSystem,
            IToolPathResolver toolPathResolver = null,
            IPythonExecutableLocator pythonLocator = null,
            IToolProcessRunner pythonRunner = null,
            IPythonTestRunnerDetector pythonTestRunnerDetector = null,
            ICppToolchainLocator cppToolchainLocator = null,
            ICppProcessRunner cppProcessRunner = null,
            ICppTestFrameworkDetector cppTestFrameworkDetector = null)
        {
            _vsDependencies = vsDependencies ?? throw new ArgumentNullException(nameof(vsDependencies));
            _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
            _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
            _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
            _toolPathResolver = toolPathResolver ?? new ToolPathResolver(pathResolver, fileSystem);

            IToolProcessRunner runner = pythonRunner ?? new ToolProcessRunner();
            _pythonLocator = pythonLocator ?? (pythonRunner == null ? PythonExecutableLocator.Shared : new PythonExecutableLocator(runner));
            IPythonTestRunnerDetector detector = pythonTestRunnerDetector ?? new PythonTestRunnerDetector(runner);
            _pythonTestRunner = new PythonTestRunner(_pythonLocator, runner, detector);
            _cppTestRunner = new CppTestRunner(cppToolchainLocator, cppProcessRunner, cppTestFrameworkDetector);
        }

        public Task<object> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken cancellationToken = default)
            => ExecuteAsync(parameters, TimeoutLimits.DefaultTimeout, cancellationToken);

        public async Task<object> ExecuteAsync(Dictionary<string, object> parameters, TimeSpan appliedTimeout, CancellationToken cancellationToken)
        {
            int appliedTimeoutSeconds = Math.Max(1, ToolTimeoutPolicy.ToWholeSeconds(appliedTimeout));
            TimeSpan customTimeout = TimeSpan.FromSeconds(appliedTimeoutSeconds);

            cancellationToken.ThrowIfCancellationRequested();
            await TaskScheduler.Default;

            var workspace = _workspace.Current;
            if (!workspace.IsOpen)
                return ErrorResponse(WorkspaceMessages.NothingOpen);

            if (parameters?.TryGetValue("project_path", out var pp) != true || !(pp is string projectPathParam) || string.IsNullOrEmpty(projectPathParam))
                return ErrorResponse("Parameter 'project_path' is required (path to a .csproj, .vbproj, .fsproj, .vcxproj, .pyproj, pyproject.toml, pytest.ini, Python test folder or .py test file).");

            bool requestedFullOutput = ToolParameter.ReadBool(parameters, "include_full_output", out bool fullOut) == ParameterStatus.Valid && fullOut;

            string rawFilter = null;
            if (parameters?.TryGetValue("filter", out var filterObj) == true && filterObj is string filterStr && !string.IsNullOrWhiteSpace(filterStr))
                rawFilter = filterStr.Trim();

            string solutionDir = workspace.RootDirectory;

            string requestedPath = projectPathParam.Trim().Trim('"');

            if (workspace.Kind == WorkspaceKind.Folder)
            {
                if (IsSupportedProjectFile(requestedPath) || IsCppProjectFile(requestedPath))
                    return ErrorResponse("Only Python tests can run in an open folder. Open the solution to run .NET or C++ tests.");

                PythonTestTarget folderTarget = ResolvePythonTarget(projectPathParam, solutionDir, out string folderTargetError);
                if (folderTargetError != null)
                    return ErrorResponse(folderTargetError);

                if (folderTarget == null)
                    return ErrorResponse("Only Python tests can run in an open folder, and the path is not a Python test target: " + projectPathParam + ". Use a .pyproj, pyproject.toml, pytest.ini, a folder or a .py file.");

                return await RunPythonTestsAsync(
                    folderTarget, rawFilter, requestedFullOutput, appliedTimeoutSeconds, customTimeout, cancellationToken).ConfigureAwait(false);
            }

            if (!IsSupportedProjectFile(requestedPath) && !IsCppProjectFile(requestedPath))
            {
                PythonTestTarget pythonTarget = ResolvePythonTarget(projectPathParam, solutionDir, out string pythonTargetError);
                if (pythonTarget != null)
                {
                    return await RunPythonTestsAsync(
                        pythonTarget, rawFilter, requestedFullOutput, appliedTimeoutSeconds, customTimeout, cancellationToken).ConfigureAwait(false);
                }

                if (pythonTargetError != null)
                    return ErrorResponse(pythonTargetError);
            }

            string filter = rawFilter != null ? TestArgumentsBuilder.NormalizeFilter(rawFilter) : null;
            bool fullOutputIgnored = requestedFullOutput && string.IsNullOrEmpty(filter);
            bool includeFullOutput = requestedFullOutput && !fullOutputIgnored;

            ToolPathResult resolved = await _toolPathResolver.ResolveAsync(
                projectPathParam, "project_path", ToolPathKind.Project, false, solutionDir, cancellationToken).ConfigureAwait(false);
            if (!resolved.Success)
                return ErrorResponse(resolved.Error);

            string absoluteProjectPath = resolved.AbsolutePath;

            bool isCppProject = IsCppProjectFile(absoluteProjectPath);
            if (!IsSupportedProjectFile(absoluteProjectPath) && !isCppProject)
                return ErrorResponse($"Specified file is not a project file (.csproj, .vbproj, .fsproj, .vcxproj) nor a Python test target: {absoluteProjectPath}");

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            if (!ReferenceEquals(workspace, _workspace.Current))
                return ErrorResponse(WorkspaceMessages.ChangedDuringCall);

            var dte = _vsDependencies.GetDTE();
            if (dte == null)
                return ErrorResponse("DTE service not available.");

            Project buildProject = null;
            try
            {
                buildProject = ProjectFinder.FindByPath(dte.Solution, absoluteProjectPath);
            }
            catch (Exception ex)
            {
                InternalLogger.Debug($"RunTests: cannot find project '{absoluteProjectPath}' in the solution: {ex.Message}");
            }

            var buildConfiguration = ProjectConfigurationReader.ReadActive(dte, buildProject);
            await TaskScheduler.Default;

            string configurationProblem = buildProject == null
                ? $"project '{absoluteProjectPath}' is not loaded in the open solution, so its configuration cannot be read"
                : buildConfiguration.ResolutionError;

            string configurationNote = buildConfiguration.IsProjectConfigurationResolved
                ? null
                : "[NOTE] The project configuration could not be determined (" + (configurationProblem ?? "reason unknown") +
                  "); the project's default configuration was used. Build and test the same solution configuration to test the binaries that were just built.\n";

            // The note is prepended after the run, so the detailed output leaves room for it within the overall limit.
            int fullOutputMaxChars = FullOutputMaxChars - (configurationNote?.Length ?? 0);

            if (isCppProject)
            {
                return await RunCppTestsAsync(
                    absoluteProjectPath,
                    solutionDir,
                    workspace.SolutionDirectory,
                    buildConfiguration,
                    configurationProblem,
                    configurationNote,
                    rawFilter,
                    requestedFullOutput,
                    appliedTimeoutSeconds,
                    customTimeout,
                    cancellationToken).ConfigureAwait(false);
            }

            bool isSdk = await SdkProjectDetector.IsSdkStyleAsync(_fileSystem, absoluteProjectPath, cancellationToken).ConfigureAwait(false);

            string testAssembly;
            string testAssemblyModified = null;
            TestRunSummary summary;

            if (isSdk)
            {
                testAssembly = absoluteProjectPath;
                summary = await RunSdkTestsAsync(absoluteProjectPath, solutionDir, filter, buildConfiguration.ProjectConfigurationName, buildConfiguration.ProjectPlatformName, includeFullOutput, fullOutputMaxChars, customTimeout, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var assemblyCandidates = TestAssemblyLocator.ResolveAssemblyCandidates(
                    Path.GetDirectoryName(absoluteProjectPath),
                    Path.GetFileName(absoluteProjectPath),
                    buildConfiguration.OutputPath,
                    buildConfiguration.ProjectConfigurationName);

                testAssembly = null;
                foreach (string candidate in assemblyCandidates)
                {
                    if (!_fileSystem.FileExists(candidate))
                        continue;

                    testAssembly = candidate;
                    break;
                }

                if (testAssembly == null)
                    return ErrorResponse(MissingAssemblyMessage(buildConfiguration, configurationProblem, assemblyCandidates), buildConfiguration);

                testAssemblyModified = GetAssemblyWriteTime(testAssembly);
                summary = await RunLegacyTestsAsync(testAssembly, solutionDir, filter, includeFullOutput, fullOutputMaxChars, customTimeout, cancellationToken).ConfigureAwait(false);
            }

            string output = summary.Output;
            if (configurationNote != null)
                output = configurationNote + output;

            if (fullOutputIgnored)
                output = "[NOTE] include_full_output was ignored because 'filter' is not set; summary returned. To get the full log, rerun with 'filter' matching the tests to diagnose.\n" + output;

            // An explicit error (own timeout) wins over the generic text: "No tests were executed" would hide the real cause.
            string errorMessage = summary.ErrorText;
            if (!summary.Success && errorMessage == null)
            {
                errorMessage = summary.Total == 0
                    ? "No tests were executed or dotnet failed."
                    : $"Tests failed. Passed: {summary.Passed}, Failed: {summary.Failed}, Skipped: {summary.Skipped}.";
            }

            return new RunProjectTestsResponse
            {
                Success = summary.Success,
                TestRunOutput = output,
                ErrorMessage = errorMessage,
                TimeoutSecondsApplied = appliedTimeoutSeconds,
                Filter = TestArgumentsBuilder.DescribeFilter(filter),
                Configuration = buildConfiguration.ProjectConfigurationName,
                Platform = buildConfiguration.ProjectPlatformName,
                TestAssembly = testAssembly,
                TestAssemblyModified = testAssemblyModified,
                TotalTests = summary.Total,
                PassedTests = summary.Passed,
                FailedTests = summary.Failed,
                SkippedTests = summary.Skipped
            };
        }

        /// <summary>Python target of the requested path, or null when the path is a .NET project and the existing branch applies.</summary>
        internal static PythonTestTarget ResolvePythonTarget(string requestedPath, string solutionDir, out string error)
        {
            error = null;

            string path = requestedPath.Trim().Trim('"');
            string absolute = TryGetAbsolutePath(path, solutionDir);
            if (absolute == null)
                return null;

            if (File.Exists(absolute))
            {
                if (!IsInsideDirectory(absolute, solutionDir))
                {
                    if (IsPythonLookingPath(path))
                        error = $"Path is outside the workspace root: {requestedPath}";

                    return null;
                }

                return CreatePythonFileTarget(absolute, solutionDir);
            }

            if (Directory.Exists(absolute))
            {
                if (!IsInsideDirectory(absolute, solutionDir))
                    return null;

                string root = PythonTestRunner.FindProjectRoot(absolute, solutionDir);
                if (!IsPythonTestDirectory(absolute, root))
                    return null;

                bool isSubdirectory = !string.Equals(
                    root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    absolute.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase);
                string relativeTarget = isSubdirectory ? ToDisplayPath(absolute, root) : null;

                return new PythonTestTarget(
                    solutionDir,
                    root,
                    ToDisplayPath(absolute, solutionDir),
                    targetArgument: relativeTarget,
                    startDirectory: relativeTarget ?? ".");
            }

            // A missing Python path gets its own message instead of "not a .NET project file".
            if (IsPythonLookingPath(path))
                error = $"File or folder not found: '{requestedPath}'.";

            return null;
        }

        private static PythonTestTarget CreatePythonFileTarget(string absolutePath, string solutionDir)
        {
            if (!IsInsideDirectory(absolutePath, solutionDir))
                return null;

            string directory = Path.GetDirectoryName(absolutePath) ?? solutionDir;
            string fileName = Path.GetFileName(absolutePath);
            string displayPath = ToDisplayPath(absolutePath, solutionDir);

            if (string.Equals(Path.GetExtension(absolutePath), ".pyproj", StringComparison.OrdinalIgnoreCase))
            {
                PythonTestRunnerDetector.ReadProjectUnittestSettings(absolutePath, out string unitTestRoot, out string unitTestPattern);
                return new PythonTestTarget(
                    solutionDir,
                    directory,
                    displayPath,
                    discoveryPattern: unitTestPattern,
                    pyProjectPath: absolutePath,
                    startDirectory: unitTestRoot);
            }

            if (string.Equals(Path.GetExtension(absolutePath), ".py", StringComparison.OrdinalIgnoreCase))
            {
                string root = PythonTestRunner.FindProjectRoot(directory, solutionDir);
                bool inRoot = string.Equals(
                    root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase);
                string targetArgument = inRoot ? fileName : ToDisplayPath(absolutePath, root);

                return new PythonTestTarget(
                    solutionDir,
                    root,
                    displayPath,
                    targetArgument: targetArgument,
                    unittestTargetFile: targetArgument);
            }

            if (IsPythonConfigurationFile(fileName))
            {
                return new PythonTestTarget(
                    solutionDir,
                    directory,
                    displayPath,
                    configurationFile: IsPytestConfigurationFile(fileName) ? absolutePath : null);
            }

            return null;
        }

        /// <summary>True when a directory contains Python files or belongs to a Python project (not a bare .NET project folder).</summary>
        private static bool IsPythonTestDirectory(string directory, string projectRoot)
        {
            if (HasDotNetProjectFile(directory) && !HasDirectPythonMarker(directory) && !ContainsAnyPythonFile(directory))
                return false;

            if (HasDirectPythonMarker(directory) || ContainsAnyPythonFile(directory))
                return true;

            return !string.IsNullOrEmpty(projectRoot)
                && !string.Equals(directory, projectRoot, StringComparison.OrdinalIgnoreCase)
                && HasDirectPythonMarker(projectRoot);
        }

        private static bool HasDotNetProjectFile(string directory)
        {
            try
            {
                foreach (string extension in SupportedProjectExtensions)
                {
                    if (Directory.GetFiles(directory, "*" + extension, SearchOption.TopDirectoryOnly).Length > 0)
                        return true;
                }
            }
            catch (Exception) { }

            return false;
        }

        private static bool HasDirectPythonMarker(string directory)
        {
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
                return false;

            foreach (string marker in PythonTestRunner.ProjectRootMarkerFileNames)
            {
                if (File.Exists(Path.Combine(directory, marker)))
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

        private static bool ContainsAnyPythonFile(string directory)
        {
            var pending = new Stack<string>();
            pending.Push(directory);
            int visitedDirs = 0;

            while (pending.Count > 0 && visitedDirs < 200)
            {
                string current = pending.Pop();
                visitedDirs++;

                try
                {
                    if (Directory.GetFiles(current, "*.py", SearchOption.TopDirectoryOnly).Length > 0)
                        return true;

                    foreach (string child in Directory.GetDirectories(current))
                    {
                        string relative = ToDisplayPath(child, directory);
                        if (!SourceFileFilter.ShouldExcludePath(relative) && !PythonBuildChecker.IsVirtualEnvironmentDirectory(child))
                            pending.Push(child);
                    }
                }
                catch (Exception) { }
            }

            return false;
        }

        /// <summary>
        /// Runs the tests of a Python target and maps the result onto the response the .NET branch returns.
        /// </summary>
        private async Task<object> RunPythonTestsAsync(
            PythonTestTarget target,
            string rawFilter,
            bool requestedFullOutput,
            int appliedTimeoutSeconds,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            string pythonFilter = rawFilter != null ? PythonTestArgumentsBuilder.NormalizeFilter(rawFilter) : null;
            bool fullOutputIgnored = requestedFullOutput && string.IsNullOrEmpty(pythonFilter);
            bool includeFullOutput = requestedFullOutput && !fullOutputIgnored;

            PythonTestRunSummary summary = await _pythonTestRunner
                .RunAsync(target, pythonFilter, includeFullOutput, timeout, cancellationToken)
                .ConfigureAwait(false);

            string output = summary.Output;
            if (fullOutputIgnored)
                output = "[NOTE] include_full_output was ignored because 'filter' is not set; summary returned. To get the full log, rerun with 'filter' matching the tests to diagnose.\n" + output;

            return new RunProjectTestsResponse
            {
                Success = summary.Success,
                TestRunOutput = output,
                ErrorMessage = summary.ErrorText,
                TimeoutSecondsApplied = appliedTimeoutSeconds,
                Filter = PythonTestArgumentsBuilder.DescribeFilter(pythonFilter),
                TestAssembly = target.DisplayPath,
                TotalTests = summary.Total,
                PassedTests = summary.Passed,
                FailedTests = summary.Failed,
                SkippedTests = summary.Skipped
            };
        }

        private static bool IsPythonConfigurationFile(string fileName)
        {
            foreach (string name in PythonTestRunner.ProjectConfigurationFileNames)
            {
                if (string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static bool IsPytestConfigurationFile(string fileName)
        {
            foreach (string name in PythonTestRunner.PytestConfigurationFileNames)
            {
                if (string.Equals(name, fileName, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static bool IsPythonLookingPath(string path)
        {
            string extension = Path.GetExtension(path);
            if (string.Equals(extension, ".pyproj", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(extension, ".py", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(extension, ".pyw", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(extension, ".pyi", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return IsPythonConfigurationFile(Path.GetFileName(path));
        }

        private static string TryGetAbsolutePath(string path, string solutionDirectory)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;

            try
            {
                if (Path.IsPathRooted(path))
                    return Path.GetFullPath(path);

                return string.IsNullOrEmpty(solutionDirectory) ? null : Path.GetFullPath(Path.Combine(solutionDirectory, path));
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool IsInsideDirectory(string path, string directory)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(directory))
                return false;

            try
            {
                string root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string candidate = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                return string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase)
                    || candidate.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string ToDisplayPath(string path, string baseDirectory)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(baseDirectory))
                return path;

            string root = baseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string candidate = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase))
                return ".";

            if (!candidate.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                return path;

            char next = candidate[root.Length];
            if (next != Path.DirectorySeparatorChar && next != Path.AltDirectorySeparatorChar)
                return path;

            return candidate.Substring(root.Length + 1).TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private async Task<TestRunSummary> RunSdkTestsAsync(
            string projectPath,
            string workingDirectory,
            string filter,
            string configuration,
            string platform,
            bool includeFullOutput,
            int fullOutputMaxChars,
            TimeSpan? timeout,
            CancellationToken cancellationToken)
        {
            string arguments = TestArgumentsBuilder.BuildSdkTestArguments(projectPath, filter, configuration, platform);
            return await RunAndSummarizeAsync(arguments, workingDirectory, includeFullOutput, fullOutputMaxChars, timeout, cancellationToken).ConfigureAwait(false);
        }

        private async Task<TestRunSummary> RunLegacyTestsAsync(
            string assemblyPath,
            string workingDirectory,
            string filter,
            bool includeFullOutput,
            int fullOutputMaxChars,
            TimeSpan? timeout,
            CancellationToken cancellationToken)
        {
            string arguments = TestArgumentsBuilder.BuildLegacyVstestArguments(assemblyPath, filter);
            return await RunAndSummarizeAsync(arguments, workingDirectory, includeFullOutput, fullOutputMaxChars, timeout, cancellationToken).ConfigureAwait(false);
        }

        private async Task<TestRunSummary> RunAndSummarizeAsync(
            string arguments,
            string workingDirectory,
            bool includeFullOutput,
            int fullOutputMaxChars,
            TimeSpan? timeout,
            CancellationToken cancellationToken)
        {
            TimeSpan effectiveTimeout = timeout ?? TestRunTimeout;
            var runResult = await DotnetProcessRunner.RunAsync(arguments, workingDirectory, effectiveTimeout, cancellationToken).ConfigureAwait(false);

            if (runResult.Cancelled)
            {
                throw new OperationCanceledException("Test execution was cancelled before completion.", cancellationToken);
            }

            return Summarize(runResult, includeFullOutput, effectiveTimeout, fullOutputMaxChars);
        }

        /// <param name="fullOutputMaxChars">Room for the detailed output: <see cref="FullOutputMaxChars"/> less the notes the
        /// caller prepends afterwards.</param>
        internal static TestRunSummary Summarize(DotnetProcessResult runResult, bool includeFullOutput, TimeSpan effectiveTimeout, int fullOutputMaxChars = FullOutputMaxChars)
        {
            if (runResult.TimedOut)
            {
                int seconds = (int)Math.Round(effectiveTimeout.TotalSeconds, MidpointRounding.AwayFromZero);
                string timeoutText = $"Test execution timed out after {seconds} s.";
                return TestRunSummary.FailureWithError(timeoutText, timeoutText);
            }

            string fullOutput = runResult.StdOut + (string.IsNullOrEmpty(runResult.StdErr) ? "" : "\n" + runResult.StdErr);
            var (total, passed, failed, skipped) = TestOutputParser.ParseStatisticsUniversal(fullOutput);
            bool success = (runResult.ExitCode == 0) && total > 0 && failed == 0;

            // Without this the generic "No tests were executed" would hide that the statistics were lost with the dropped output.
            bool statisticsLost = total == 0 && runResult.OutputTruncated;
            string errorText = statisticsLost
                ? "The test output exceeded the capture limit and was shortened; the run statistics were not found in what was kept. Narrow 'filter' to rerun fewer tests."
                : null;

            if (includeFullOutput)
            {
                string stderrText = StderrForLimitedLog(runResult.StdErr);
                int resultsBudget = fullOutputMaxChars - FullOutputReservedChars - (stderrText?.Length ?? 0);
                var sample = TestOutputParser.ExtractTestResults(fullOutput, FullOutputMaxTests, resultsBudget);

                // The run statistics are the count of record; result lines are counted only when the log has no statistics.
                int runCount = total > 0 ? total : sample.RecognizedResults;
                if (runCount <= FullOutputMaxTests)
                {
                    string detailed = BuildFullOutput(runResult, sample, stderrText, total, passed, failed, skipped, runCount, fullOutputMaxChars);
                    return new TestRunSummary(success, detailed, total, passed, failed, skipped, errorText);
                }

                string note = $"[NOTE] include_full_output was ignored because {runCount} tests ran (limit: {FullOutputMaxTests}); summary returned. To get the full log, narrow 'filter' to the tests you are diagnosing.\n";
                string summaryOutput = BuildSummaryOutput(runResult, fullOutput, success, total, passed, skipped, warnNoTests: false);
                return new TestRunSummary(success, note + summaryOutput, total, passed, failed, skipped, errorText);
            }

            string resultOutput = BuildSummaryOutput(runResult, fullOutput, success, total, passed, skipped, warnNoTests: total == 0 && !statisticsLost);
            return new TestRunSummary(success, resultOutput, total, passed, failed, skipped, errorText);
        }

        /// <summary>
        /// Short response: the pass count of a successful run, otherwise the failed-test blocks or the run's diagnostics.
        /// </summary>
        private static string BuildSummaryOutput(DotnetProcessResult runResult, string fullOutput, bool success, int total, int passed, int skipped, bool warnNoTests)
        {
            string resultOutput;
            if (success)
            {
                resultOutput = $"All {total} tests passed. Passed: {passed}, Skipped: {skipped}.";
            }
            else
            {
                resultOutput = TestOutputParser.ExtractFailedDetails(fullOutput, MaxSummaryOutputChars);
                if (string.IsNullOrWhiteSpace(resultOutput))
                {
                    resultOutput = TestOutputParser.ExtractDiagnosticSummary(runResult.StdErr)
                        ?? TestOutputParser.ExtractDiagnosticSummary(runResult.StdOut);

                    if (string.IsNullOrWhiteSpace(resultOutput))
                    {
                        resultOutput = !string.IsNullOrWhiteSpace(runResult.StdErr)
                            ? runResult.StdErr
                            : runResult.StdOut;
                    }

                    if (string.IsNullOrWhiteSpace(resultOutput))
                        resultOutput = "No detailed failure information captured. Check test logs.";
                }

                resultOutput = LimitOutput(resultOutput, MaxSummaryOutputChars);
            }

            if (warnNoTests)
                resultOutput += "\n[WARNING] No tests were executed. Check test adapter and project references.";

            return resultOutput;
        }

        /// <summary>
        /// Detailed branch of the response for a run of at most <see cref="FullOutputMaxTests"/> tests: the whole log when it
        /// fits, otherwise the statistics of the whole run, the sampled results (failed tests first) and a note.
        /// </summary>
        private static string BuildFullOutput(DotnetProcessResult runResult, TestResultSample sample, string stderrText, int total, int passed, int failed, int skipped, int runCount, int maxChars)
        {
            string log = ComposeLog(runResult);
            if (log.Length <= maxChars)
                return log;

            return ComposeLimitedLog(runResult, sample, stderrText, total, passed, failed, skipped, runCount, maxChars);
        }

        /// <summary>
        /// Stderr as a limited log shows it: whole when short, otherwise its end, where dotnet reports an aborted run or a
        /// crashed test host; null when stderr is empty.
        /// </summary>
        private static string StderrForLimitedLog(string stderr)
        {
            if (string.IsNullOrWhiteSpace(stderr))
                return null;

            string text = stderr.Trim();
            if (text.Length <= FullOutputStderrMaxChars)
                return text;

            string end = text.Substring(text.Length - FullOutputStderrMaxChars);
            int lineStart = end.IndexOf('\n');
            if (lineStart >= 0 && lineStart < end.Length - 1)
                end = end.Substring(lineStart + 1);
            return $"[stderr shortened to its last {end.Length} chars]" + Environment.NewLine + end;
        }

        /// <summary>
        /// Whole console log with the headers and the exit code, as returned for a run of at most
        /// <see cref="FullOutputMaxTests"/> tests.
        /// </summary>
        private static string ComposeLog(DotnetProcessResult runResult)
        {
            var sb = new StringBuilder();
            sb.AppendLine("===== STDOUT =====");
            sb.AppendLine(runResult.StdOut);
            if (!string.IsNullOrEmpty(runResult.StdErr))
            {
                sb.AppendLine("===== STDERR =====");
                sb.AppendLine(runResult.StdErr);
            }
            sb.AppendLine($"===== Exit code: {runResult.ExitCode} =====");
            return sb.ToString();
        }

        /// <summary>
        /// Response for a run whose log is too large to return: statistics of the whole run, sampled results or the stdout
        /// diagnostics, stderr, the exit code and a note; the statistics always describe every executed test.
        /// </summary>
        private static string ComposeLimitedLog(DotnetProcessResult runResult, TestResultSample sample, string stderrText, int total, int passed, int failed, int skipped, int runCount, int maxChars)
        {
            var sb = new StringBuilder();
            sb.AppendLine("===== TEST RUN SUMMARY =====");
            sb.AppendLine(total > 0
                ? $"Total: {total}, Passed: {passed}, Failed: {failed}, Skipped: {skipped}"
                : "Test statistics were not recognized in the output.");

            if (sample.Text.Length > 0)
            {
                sb.AppendLine("===== TEST RESULTS =====");
                sb.AppendLine(sample.Text);
            }
            else
            {
                int diagnosticsBudget = maxChars - FullOutputReservedChars - sb.Length - (stderrText?.Length ?? 0);
                string diagnostics = diagnosticsBudget > 0
                    ? TestOutputParser.ExtractDiagnosticSummary(runResult.StdOut, diagnosticsBudget)
                    : null;

                if (!string.IsNullOrWhiteSpace(diagnostics))
                {
                    sb.AppendLine("===== DIAGNOSTICS =====");
                    sb.AppendLine(diagnostics);
                }
            }

            // Stderr is kept even next to the results: a crashed test host or an aborted run is reported only there.
            if (stderrText != null)
            {
                sb.AppendLine("===== STDERR =====");
                sb.AppendLine(stderrText);
            }

            sb.AppendLine($"===== Exit code: {runResult.ExitCode} =====");
            sb.AppendLine(BuildLimitNote(runCount, sample));

            return sb.ToString();
        }

        /// <summary>
        /// One line that says what the response limited to <see cref="FullOutputMaxChars"/> characters left out.
        /// </summary>
        private static string BuildLimitNote(int runCount, TestResultSample sample)
        {
            if (sample.ShownResults == 0)
            {
                return runCount > 0
                    ? $"[NOTE] Full output was limited to {FullOutputMaxChars} characters: {runCount} tests ran, but the log has no readable per-test result line. Narrow the filter to see the output of the tests you are diagnosing."
                    : $"[NOTE] Full output was limited to {FullOutputMaxChars} characters: the log has no test statistics and no per-test result line, so only the run diagnostics are shown.";
            }

            int hidden = Math.Max(0, runCount - sample.ShownResults);
            return hidden > 0
                ? $"[NOTE] Full output was limited to {FullOutputMaxChars} characters: {runCount} tests ran, {sample.ShownResults} test results shown, {hidden} more not shown. Narrow the filter to isolate the test producing excessive output."
                : $"[NOTE] Full output was limited to {FullOutputMaxChars} characters. Narrow the filter to isolate the test producing excessive output.";
        }

        private static string LimitOutput(string value, int maxChars)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= maxChars)
                return value;

            return value.Substring(0, maxChars) + Environment.NewLine + $"[output truncated to {maxChars} chars]";
        }

        private static string Shorten(string value, int maxChars)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= maxChars)
                return value;

            return value.Substring(0, maxChars) + "...";
        }

        /// <summary>Runs the built test binary of a C++ project; a missing binary lists the paths checked by the given solution folder, while the response keeps paths relative to the workspace root.</summary>
        private async Task<object> RunCppTestsAsync(
            string projectPath,
            string rootDirectory,
            string solutionDirectory,
            ProjectBuildConfiguration buildConfiguration,
            string configurationProblem,
            string configurationNote,
            string rawFilter,
            bool requestedFullOutput,
            int appliedTimeoutSeconds,
            TimeSpan timeout,
            CancellationToken cancellationToken)
        {
            string filter = rawFilter != null ? CppTestArgumentsBuilder.NormalizeFilter(rawFilter) : null;
            if (rawFilter != null && filter == null)
                return ErrorResponse(UnusableCppFilterMessage(rawFilter), buildConfiguration);

            bool fullOutputIgnored = requestedFullOutput && string.IsNullOrEmpty(filter);
            bool includeFullOutput = requestedFullOutput && !fullOutputIgnored;

            VcxprojMetadata metadata = VcxprojMetadataReader.Read(
                projectPath, solutionDirectory, buildConfiguration.ProjectConfigurationName, buildConfiguration.ProjectPlatformName);

            List<string> candidates = VcxprojMetadataReader.ResolveBinaryCandidates(metadata, projectPath, solutionDirectory);
            string testBinary = null;
            foreach (string candidate in candidates)
            {
                if (!_fileSystem.FileExists(candidate))
                    continue;

                testBinary = candidate;
                break;
            }

            if (testBinary == null)
                return ErrorResponse(MissingCppBinaryMessage(buildConfiguration, configurationProblem, candidates), buildConfiguration);

            var target = new CppTestTarget(
                projectPath,
                ToDisplayPath(projectPath, rootDirectory),
                rootDirectory,
                metadata.Configuration,
                metadata.Platform,
                metadata,
                testBinary);

            CppTestRunSummary summary = await _cppTestRunner
                .RunAsync(target, filter, includeFullOutput, timeout, cancellationToken, configurationNote?.Length ?? 0)
                .ConfigureAwait(false);

            string output = summary.Output;
            if (configurationNote != null)
                output = configurationNote + output;

            if (fullOutputIgnored)
                output = "[NOTE] include_full_output was ignored because 'filter' is not set; summary returned. To get the full log, rerun with 'filter' matching the tests to diagnose.\n" + output;

            string errorMessage = summary.ErrorText;
            if (!summary.Success && errorMessage == null)
            {
                errorMessage = summary.Total == 0
                    ? "No tests were executed."
                    : $"Tests failed. Passed: {summary.Passed}, Failed: {summary.Failed}, Skipped: {summary.Skipped}.";
            }

            return new RunProjectTestsResponse
            {
                Success = summary.Success,
                TestRunOutput = output,
                ErrorMessage = errorMessage,
                TimeoutSecondsApplied = appliedTimeoutSeconds,
                Filter = CppTestArgumentsBuilder.DescribeFilter(filter),
                Configuration = metadata.Configuration,
                Platform = metadata.Platform,
                TestAssembly = testBinary,
                TestAssemblyModified = GetAssemblyWriteTime(testBinary),
                TotalTests = summary.Total,
                PassedTests = summary.Passed,
                FailedTests = summary.Failed,
                SkippedTests = summary.Skipped
            };
        }

        /// <summary>
        /// True for a C#, VB or F# project file.
        /// </summary>
        internal static bool IsSupportedProjectFile(string path)
        {
            if (string.IsNullOrEmpty(path))
                return false;

            foreach (string extension in SupportedProjectExtensions)
            {
                if (path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        /// <summary>True for a C++ project file.</summary>
        internal static bool IsCppProjectFile(string path)
        {
            return !string.IsNullOrEmpty(path) && path.EndsWith(CppProjectExtension, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Failure detail for a filter with no usable character, so the whole project is not run by mistake.</summary>
        internal static string UnusableCppFilterMessage(string rawFilter)
        {
            return $"Filter '{rawFilter}' has no usable characters; no tests were run. " +
                   "Use test name substrings of letters, digits and . _ : - /, separated by spaces.";
        }

        /// <summary>Failure detail for a missing C++ test binary: the expected configuration and every path checked.</summary>
        private static string MissingCppBinaryMessage(ProjectBuildConfiguration configuration, string configurationProblem, List<string> candidates)
        {
            var sb = new StringBuilder();
            sb.Append("Test binary not found. run_tests does not build: run build_solution first.");

            if (!string.IsNullOrEmpty(configuration.ProjectConfigurationName))
            {
                sb.Append($" Expected project configuration: {configuration.ProjectConfigurationName}");
                if (!string.IsNullOrEmpty(configuration.ProjectPlatformName))
                    sb.Append($", platform: {configuration.ProjectPlatformName}");
                sb.Append('.');
            }

            if (candidates != null && candidates.Count > 0)
                sb.Append("\nLooked for: " + string.Join(", ", candidates));
            else
                sb.Append("\nBuild output directory is unknown: " +
                          (configurationProblem ?? "the project file has no OutDir for this configuration") + ".");

            return sb.ToString();
        }

        /// <summary>
        /// Failure detail for a missing build output: names the configuration that was expected and every path that was
        /// checked, so the model runs build_solution instead of testing binaries that do not exist.
        /// </summary>
        private static string MissingAssemblyMessage(ProjectBuildConfiguration configuration, string configurationProblem, List<string> candidates)
        {
            var sb = new StringBuilder();
            sb.Append("Test assembly not found. run_tests does not build: run build_solution first.");

            if (!string.IsNullOrEmpty(configuration.ProjectConfigurationName))
            {
                sb.Append($" Expected project configuration: {configuration.ProjectConfigurationName}");
                if (!string.IsNullOrEmpty(configuration.ProjectPlatformName))
                    sb.Append($", platform: {configuration.ProjectPlatformName}");
                sb.Append('.');
            }

            if (candidates != null && candidates.Count > 0)
                sb.Append("\nLooked for: " + string.Join(", ", candidates));
            else
                sb.Append("\nBuild output directory is unknown: " +
                          (configurationProblem ?? "the project configuration has no 'OutputPath' property") + ".");

            return sb.ToString();
        }

        /// <summary>
        /// Write time of the assembly that is about to be run: a stale build is visible in the response instead of being
        /// silently re-tested.
        /// </summary>
        private string GetAssemblyWriteTime(string assemblyPath)
        {
            try
            {
                var (Length, LastWriteTimeUtc) = _fileSystem.GetFileInfo(assemblyPath);
                return LastWriteTimeUtc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC";
            }
            catch (Exception ex)
            {
                InternalLogger.Debug($"RunTests: cannot read the write time of '{assemblyPath}': {ex.Message}");
                return null;
            }
        }

        private static RunProjectTestsResponse ErrorResponse(string message, ProjectBuildConfiguration configuration = null)
        {
            return new RunProjectTestsResponse
            {
                Success = false,
                ErrorMessage = message,
                Configuration = configuration?.ProjectConfigurationName,
                Platform = configuration?.ProjectPlatformName
            };
        }

        public string GetProcessingMessage(Dictionary<string, object> parameters)
        {
            var proj = parameters?.TryGetValue("project_path", out var p) == true ? p?.ToString() : "project";
            bool fullOutput = ToolParameter.ReadBool(parameters, "include_full_output", out bool full) == ParameterStatus.Valid && full;
            var filter = parameters?.TryGetValue("filter", out var f) == true ? f?.ToString() : null;

            var msg = $"Running tests for '{proj}'";
            if (fullOutput && !string.IsNullOrWhiteSpace(filter))
                msg += " (full output enabled)";
            if (!string.IsNullOrWhiteSpace(filter))
                msg += $", filter: '{filter}'";
            return msg + "... ";
        }

        public string GetCompletionMessage(object result)
        {
            if (result is RunProjectTestsResponse resp)
            {
                var parts = new List<string>();
                if (resp.TotalTests > 0)
                    parts.Add($"Total: {resp.TotalTests}");
                if (resp.PassedTests > 0)
                    parts.Add($"Passed: {resp.PassedTests}");
                if (resp.FailedTests > 0)
                    parts.Add($"Failed: {resp.FailedTests}");
                if (resp.SkippedTests > 0)
                    parts.Add($"Skipped: {resp.SkippedTests}");

                string stats;
                if (parts.Count > 0)
                    stats = string.Join(", ", parts);
                else if (resp.Success)
                    stats = "no tests executed";
                else
                    stats = string.IsNullOrWhiteSpace(resp.ErrorMessage)
                        ? "no test statistics available"
                        : Shorten(resp.ErrorMessage, CompletionErrorMaxChars);

                if (!string.IsNullOrEmpty(resp.Filter))
                    stats += $" (filter: '{resp.Filter}')";

                return (resp.Success ? "Tests passed." : "Tests failed.") + " " + stats;
            }
            return "Test passed.";
        }

        public ToolDefinition GetToolInfo()
        {
            return new ToolDefinition
            {
                Name = ToolName,
                Description = "Runs the pre-built tests of a .NET or C++ project in the configuration the active solution configuration maps the project to - the same configuration build_solution builds - and returns summary statistics plus failure details (not the full log). It does not build the project; run build_solution first when you change code, otherwise the existing build is tested. A C++ project (.vcxproj) runs its built test binary: a Native Unit Test through Visual Studio's vstest.console.exe, or a GoogleTest, Catch2, doctest or Boost.Test executable through its own runner; a project without test framework metadata is refused and nothing is started. A Python target (.pyproj, pyproject.toml, pytest.ini or a folder/file with Python tests) runs pytest, or unittest when pytest is not installed, and needs no build_solution. In an open folder only Python targets can run: .NET and C++ test projects need an open solution. Use 'filter' to run only tests whose name matches; together with 'filter', 'include_full_output': true returns the console log. The response's 'filter' is the filter that was applied; when it is absent, the whole project ran.",
                Parameters = new ToolParameters
                {
                    Type = "object",
                    Properties = new Dictionary<string, ToolDetails>
                    {
                        ["project_path"] = new ToolDetails
                        {
                            Type = "string",
                            Description = "Relative or absolute path to the test target: a .NET project file (.csproj, .vbproj, .fsproj), a C++ project file (.vcxproj), a Python project file (.pyproj), pyproject.toml, pytest.ini, or a folder or .py file with Python tests."
                        },
                        ["filter"] = new ToolDetails
                        {
                            Type = "string",
                            Description = "Optional plain substring matched against the test's fully qualified name, such as 'ClearChat' or 'PersistenceOrderingProbeTests'. Several substrings separated by spaces run the tests matching any of them: 'ClearChatTests RegenerateTests'. Do not use VSTest filter syntax such as Category=, AND, or wildcards inside a name."
                        },
                        ["include_full_output"] = new ToolDetails
                        {
                            Type = "boolean",
                            Description = "Defaults to false. Works only together with 'filter': if true, returns the console log of the filtered run instead of just summary/failures. Without 'filter' it is ignored and the summary is returned. The log is returned only when the filter selects at most 100 tests; otherwise the summary is returned with a note. For a C++ project the detailed report comes from the JUnit XML the test binary writes and from the console output it printed, and it is labelled as such."
                        }
                    },
                    Required = new List<string> { "project_path" }
                }
            };
        }
    }

    public class RunProjectTestsResponse
    {
        [JsonProperty("success")]
        public bool Success { get; set; }

        [JsonProperty("test_run_output")]
        public string TestRunOutput { get; set; }

        [JsonProperty("error_message", NullValueHandling = NullValueHandling.Ignore)]
        public string ErrorMessage { get; set; }

        [JsonProperty("timeout_seconds_applied", NullValueHandling = NullValueHandling.Ignore)]
        public int? TimeoutSecondsApplied { get; set; }

        /// <summary>
        /// Filter the run actually used (names separated by spaces); absent for a full unfiltered run, so a filtered
        /// total is never mistaken for the whole project.
        /// </summary>
        [JsonProperty("filter", NullValueHandling = NullValueHandling.Ignore)]
        public string Filter { get; set; }

        /// <summary>
        /// Project configuration the run used (<c>Debug</c>, <c>Release</c>) - the one the active solution configuration
        /// maps the project to.
        /// </summary>
        [JsonProperty("configuration", NullValueHandling = NullValueHandling.Ignore)]
        public string Configuration { get; set; }

        /// <summary>
        /// Platform of the project configuration (<c>Any CPU</c>, <c>x64</c>).
        /// </summary>
        [JsonProperty("platform", NullValueHandling = NullValueHandling.Ignore)]
        public string Platform { get; set; }

        /// <summary>
        /// What was actually run: the assembly for a legacy project, the project file for an SDK one.
        /// </summary>
        [JsonProperty("test_assembly", NullValueHandling = NullValueHandling.Ignore)]
        public string TestAssembly { get; set; }

        /// <summary>
        /// Write time (UTC) of the assembly that was run, so a stale build is visible instead of silently re-tested.
        /// </summary>
        [JsonProperty("test_assembly_modified", NullValueHandling = NullValueHandling.Ignore)]
        public string TestAssemblyModified { get; set; }

        [JsonProperty("total_tests")]
        public int TotalTests { get; set; }

        [JsonProperty("passed_tests")]
        public int PassedTests { get; set; }

        [JsonProperty("failed_tests")]
        public int FailedTests { get; set; }

        [JsonProperty("skipped_tests")]
        public int SkippedTests { get; set; }
    }
}
