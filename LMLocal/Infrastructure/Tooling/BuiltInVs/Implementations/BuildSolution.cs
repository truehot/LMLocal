using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using EnvDTE;
using EnvDTE80;
using LMLocal.Core.Common;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.Abstractions;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Abstractions;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Cpp;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Projects;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Python;
using LMLocal.Infrastructure.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Threading;
using Newtonsoft.Json;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations
{
    internal interface IBuildSolution : IBuiltInTool { }

    internal class BuildSolution : IBuildSolution, IBuiltInToolAppliedTimeout
    {
        private readonly IVsDependencies _vsDependencies;
        private readonly IWorkspaceContext _workspace;
        private readonly IPythonExecutableLocator _pythonLocator;
        private readonly IToolProcessRunner _pythonRunner;
        private readonly IFolderBuildService _folderBuild;
        public ToolAccessLevel AccessLevel => ToolAccessLevel.Execution;

        public WorkspaceSupport SupportedWorkspaces => WorkspaceSupport.SolutionOrFolder;

        public string ToolName => "build_solution";

        public ToolExecutionLimits TimeoutLimits { get; } = new ToolExecutionLimits(
            TimeSpan.FromSeconds(DefaultBuildTimeoutSeconds));

        /// <summary>
        /// Default wait (seconds) for a build result.
        /// </summary>
        private const int DefaultBuildTimeoutSeconds = 600;

        /// <summary>
        /// Initial wait (ms) before the first build-output stabilization poll.
        /// </summary>
        private const int BuildOutputInitialDelayMs = 200;

        /// <summary>
        /// Interval (ms) between build-output stabilization polls.
        /// </summary>
        private const int BuildOutputPollDelayMs = 500;

        /// <summary>
        /// Max stabilization polls before giving up and reading what we have.
        /// </summary>
        private const int BuildOutputMaxPollAttempts = 6;

        /// <summary>
        /// How many trailing output lines to show in the fallback error detail.
        /// </summary>
        private const int ErrorDetailTailLineCount = 10;

        /// <summary>
        /// How many trailing lines of the build pane to read (single bounded COM read).
        /// </summary>
        private const int BuildOutputTailLines = 300;

        /// <summary>
        /// Max number of error messages reported.
        /// </summary>
        private const int MaxReportedErrors = 25;

        /// <summary>
        /// GUID of the built-in Build pane.
        /// </summary>
        private const string BuildOutputPaneGuid = "{1BD8A850-02D1-11D1-BEE7-00A0C913D1F8}";

        public BuildSolution(
            IVsDependencies vsDependencies,
            IWorkspaceContext workspace,
            IPythonExecutableLocator pythonLocator = null,
            IToolProcessRunner pythonRunner = null,
            IFolderBuildService folderBuild = null)
        {
            _vsDependencies = vsDependencies ?? throw new ArgumentNullException(nameof(vsDependencies));
            _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
            _pythonLocator = pythonLocator ?? PythonExecutableLocator.Shared;
            _pythonRunner = pythonRunner ?? new ToolProcessRunner();
            _folderBuild = folderBuild;
        }

        public Task<object> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken cancellationToken = default)
            => ExecuteAsync(parameters, TimeoutLimits.DefaultTimeout, cancellationToken);

        public async Task<object> ExecuteAsync(Dictionary<string, object> parameters, TimeSpan appliedTimeout, CancellationToken cancellationToken)
        {
            // A sub-second budget still waits one second: a zero delay would drop the wait entirely.
            int timeoutSeconds = Math.Max(1, ToolTimeoutPolicy.ToWholeSeconds(appliedTimeout));

            var workspace = _workspace.Current;
            if (!workspace.IsOpen)
                return ErrorResponse(WorkspaceMessages.NothingOpen);

            string solutionDirectory = workspace.RootDirectory;

            string projectName = null;
            if (parameters != null && parameters.TryGetValue("project_name", out var v) && v != null)
                projectName = Convert.ToString(v);

            string trimmedProjectName = string.IsNullOrWhiteSpace(projectName) ? null : projectName.Trim().Trim('"');

            if (workspace.Kind == WorkspaceKind.Folder)
                return await BuildFolderAsync(trimmedProjectName, workspace, timeoutSeconds, appliedTimeout, cancellationToken).ConfigureAwait(false);

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            if (!ReferenceEquals(workspace, _workspace.Current))
                return ErrorResponse(WorkspaceMessages.ChangedDuringCall);

            var dte = _vsDependencies.GetDTE();
            if (dte == null)
                return ErrorResponse("DTE service not available.");

            string solutionPath = dte.Solution.FullName;
            string solutionName = Path.GetFileNameWithoutExtension(solutionPath);

            bool maybePython = ShouldCheckPythonTargets(dte, trimmedProjectName, solutionDirectory, solutionPath, out List<SolutionProjectSnapshot> matchedProjects, out List<SolutionProjectSnapshot> solutionProjects);
            if (maybePython)
            {
                await TaskScheduler.Default;

                PythonTargetResolution pythonTargets = ResolvePythonTargetsFromSnapshot(
                    trimmedProjectName, solutionDirectory, solutionPath, matchedProjects, solutionProjects);
                if (pythonTargets.Error != null)
                    return ErrorResponse(pythonTargets.Error, solutionName, solutionPath);

                if (pythonTargets.Targets.Count > 0)
                {
                    try
                    {
                        return await RunPythonCheckAsync(
                            pythonTargets.Targets, solutionName, solutionPath, solutionDirectory, timeoutSeconds, appliedTimeout, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return ErrorResponse("Build was cancelled.", solutionName, solutionPath);
                    }
                    catch (Exception ex)
                    {
                        InternalLogger.Error("BuildSolution: Python check failed unexpectedly", ex);
                        return ErrorResponse($"Python check failed: {ex.Message}", solutionName, solutionPath);
                    }
                }

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            }

            if (dte.Solution.SolutionBuild.BuildState == vsBuildState.vsBuildStateInProgress)
                return ErrorResponse("Build is already in progress.");

            Project selectedProject = null;
            string projectUniqueName = null;
            string selectedProjectName = null;
            if (!string.IsNullOrWhiteSpace(projectName))
            {
                var matches = ProjectFinder.FindByNameOrPath(dte.Solution, projectName, workspace.RootDirectory);
                if (matches.Count == 0)
                    return ErrorResponse($"Project '{projectName}' not found in the open solution.", solutionName, solutionPath);
                if (matches.Count > 1)
                {
                    var names = string.Join(", ", matches.Select(p => ProjectFinder.SafeName(p, ProjectField.Name)));
                    return ErrorResponse($"Project name '{projectName}' is ambiguous. Matches: {names}", solutionName, solutionPath);
                }

                selectedProject = matches[0];
                projectUniqueName = ProjectFinder.SafeName(selectedProject, ProjectField.UniqueName);
                selectedProjectName = ProjectFinder.SafeName(selectedProject, ProjectField.Name);
                if (string.IsNullOrEmpty(projectUniqueName))
                    return ErrorResponse($"Project '{projectName}' has no buildable UniqueName.", solutionName, solutionPath);
            }

            var buildConfiguration = ProjectConfigurationReader.ReadActive(dte, selectedProject);

            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            BuildEvents buildEvents = dte.Events.BuildEvents;

            var failedProjectsSeen = new List<string>();
            var failedProjectsLock = new object();

            void projectDoneHandler(string project, string projectConfig, string platform, string solutionConfig, bool success)
            {
                if (success || string.IsNullOrEmpty(project))
                    return;

                lock (failedProjectsLock)
                {
                    if (!failedProjectsSeen.Contains(project))
                        failedProjectsSeen.Add(project);
                }
            }

            void buildDoneHandler(vsBuildScope scope, vsBuildAction action)
            {
                if (action != vsBuildAction.vsBuildActionBuild)
                    return;

                buildEvents.OnBuildDone -= buildDoneHandler;
                tcs.TrySetResult(true);
            }

            bool buildSucceeded;
            string tailOutput = null;

            buildEvents.OnBuildDone += buildDoneHandler;
            buildEvents.OnBuildProjConfigDone += projectDoneHandler;

            try
            {
                using (cancellationToken.Register(() => tcs.TrySetCanceled()))
                {
                    if (cancellationToken.IsCancellationRequested)
                        return ErrorResponse("Build was cancelled.", solutionName, solutionPath);

                    if (projectUniqueName == null)
                    {
                        dte.Solution.SolutionBuild.Build(false);
                    }
                    else
                    {
                        if (string.IsNullOrEmpty(buildConfiguration.SolutionConfigurationKey))
                            return ErrorResponse("No active solution configuration is available.", solutionName, solutionPath);

                        dte.Solution.SolutionBuild.BuildProject(buildConfiguration.SolutionConfigurationKey, projectUniqueName, false);
                    }

                    Task<bool> buildTask = tcs.Task;

                    if (timeoutSeconds > 0)
                    {
                        using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                        {
                            var timeout = Task.Delay(TimeSpan.FromSeconds(timeoutSeconds), timeoutCts.Token);
                            var completed = await Task.WhenAny(buildTask, timeout);
                            timeoutCts.Cancel();

                            if (completed != buildTask && !buildTask.IsCompleted)
                            {
                                if (cancellationToken.IsCancellationRequested)
                                    return ErrorResponse("Build was cancelled.", solutionName, solutionPath);

                                return ErrorResponse(
                                    $"Build timed out after {timeoutSeconds} second(s). It may still be running in Visual Studio.",
                                    solutionName, solutionPath);
                            }
                        }
                    }

                    await buildTask;
                    if (cancellationToken.IsCancellationRequested)
                        return ErrorResponse("Build was cancelled.", solutionName, solutionPath);

                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

                    buildSucceeded = dte.Solution.SolutionBuild.LastBuildInfo == 0;
                    if (!buildSucceeded)
                        tailOutput = await StabilizeBuildOutputAsync(dte, cancellationToken);
                }
            }
            catch (OperationCanceledException)
            {
                return ErrorResponse("Build was cancelled.", solutionName, solutionPath);
            }
            catch (Exception ex)
            {
                return ErrorResponse($"Build failed: {ex.Message}", solutionName, solutionPath);
            }
            finally
            {
                buildEvents.OnBuildDone -= buildDoneHandler;
                buildEvents.OnBuildProjConfigDone -= projectDoneHandler;
            }

            await TaskScheduler.Default;

            var messages = new List<BuildMessage>();
            string errorDetail = null;
            if (!buildSucceeded)
            {
                if (cancellationToken.IsCancellationRequested)
                    return ErrorResponse("Build was cancelled.", solutionName, solutionPath);

                List<string> failedProjects;
                lock (failedProjectsLock)
                    failedProjects = failedProjectsSeen.ToList();

                try
                {
                    messages = DescribeFailure(tailOutput, failedProjects, workspace.SolutionDirectory, out errorDetail);
                }
                catch (Exception ex)
                {
                    return ErrorResponse($"Build failed: {ex.Message}", solutionName, solutionPath);
                }
            }

            return new BuildSolutionResponse
            {
                Success = buildSucceeded,
                SolutionName = solutionName,
                SolutionPath = solutionPath,
                ProjectName = selectedProjectName,
                ProjectUniqueName = projectUniqueName,
                Configuration = buildConfiguration.SolutionConfigurationKey,
                ProjectConfiguration = buildConfiguration.ProjectConfigurationName,
                TimeoutSecondsApplied = timeoutSeconds,
                Messages = messages,
                ErrorMessage = errorDetail
            };
        }

        /// <summary>Errors of a failed build, limited to <see cref="MaxReportedErrors"/>, and the summary text; the last output lines replace the errors when none was recognized.</summary>
        internal static List<BuildMessage> DescribeFailure(string tailOutput, List<string> failedProjects, string solutionDirectory, out string errorDetail)
        {
            var messages = new List<BuildMessage>();
            int totalErrors = 0;

            if (!string.IsNullOrEmpty(tailOutput))
            {
                messages = OrderByFailedProjects(ParseBuildOutput(tailOutput), failedProjects, solutionDirectory);
                totalErrors = messages.Count;
                if (messages.Count > MaxReportedErrors)
                    messages.RemoveRange(MaxReportedErrors, messages.Count - MaxReportedErrors);
            }

            errorDetail = FailureSummary(failedProjects, messages.Count, totalErrors);
            if (messages.Count > 0)
            {
                errorDetail += " See messages for details.";
            }
            else if (string.IsNullOrEmpty(tailOutput))
            {
                errorDetail += " No build output available.";
            }
            else
            {
                var lines = tailOutput.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                int start = Math.Max(0, lines.Length - ErrorDetailTailLineCount);
                errorDetail += " Last output lines:\n" + string.Join(Environment.NewLine, lines, start, lines.Length - start);
            }

            return messages;
        }

        /// <summary>Snapshot of a DTE project collected on the UI thread so routing can run on a background thread.</summary>
        internal sealed class SolutionProjectSnapshot
        {
            public SolutionProjectSnapshot(string name, string uniqueName, string fullName)
            {
                Name = name;
                UniqueName = uniqueName;
                FullName = fullName;
            }

            public string Name { get; }
            public string UniqueName { get; }
            public string FullName { get; }
        }

        /// <summary>Outcome of the Python routing: explicit Python targets, an error to return, or neither (MSBuild builds).</summary>
        internal sealed class PythonTargetResolution
        {
            public List<PythonBuildTarget> Targets { get; } = new List<PythonBuildTarget>();
            public string Error { get; set; }
        }

        /// <summary>Project files that MSBuild builds; a solution with one of them keeps the whole-solution build.</summary>
        private static readonly string[] MSBuildProjectExtensions = { ".csproj", ".vbproj", ".fsproj", ".vcxproj" };

        private static readonly string[] SolutionFileExtensions = { ".sln", ".slnx" };

        /// <summary>Files that mark a folder as a Python project.</summary>
        private static readonly string[] PythonProjectMarkerFiles =
        {
            "pyproject.toml", "setup.py", "setup.cfg", "requirements.txt", "pytest.ini", "tox.ini"
        };

        /// <summary>Name of the CMake project file of a folder.</summary>
        private const string CMakeListsFileName = "CMakeLists.txt";

        /// <summary>Collects only COM/DTE metadata on the UI thread and skips background routing for obvious MSBuild calls.</summary>
        private static bool ShouldCheckPythonTargets(
            DTE2 dte,
            string trimmedProjectName,
            string solutionDirectory,
            string solutionPath,
            out List<SolutionProjectSnapshot> matchedProjects,
            out List<SolutionProjectSnapshot> solutionProjects)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            matchedProjects = null;
            solutionProjects = null;

            if (!string.IsNullOrEmpty(trimmedProjectName))
            {
                if (IsMSBuildProjectFile(trimmedProjectName))
                    return false;

                matchedProjects = SnapshotProjects(ProjectFinder.FindByNameOrPath(dte.Solution, trimmedProjectName, solutionDirectory));
                return true;
            }

            if (IsSolutionFile(solutionPath))
            {
                solutionProjects = CollectProjectSnapshots(dte);
                if (solutionProjects.Any(p => IsMSBuildProjectFile(p.FullName)))
                    return false;

                return true;
            }

            return true;
        }

        /// <summary>Pure filesystem/snapshot routing for Python targets, safe to run on a background thread.</summary>
        internal static PythonTargetResolution ResolvePythonTargetsFromSnapshot(
            string trimmedProjectName,
            string solutionDirectory,
            string solutionPath,
            IReadOnlyList<SolutionProjectSnapshot> matchedProjects,
            IReadOnlyList<SolutionProjectSnapshot> solutionProjects)
        {
            if (!string.IsNullOrEmpty(trimmedProjectName))
                return ResolvePythonTargetsForProject(trimmedProjectName, solutionDirectory, matchedProjects);

            if (IsSolutionFile(solutionPath))
                return ResolvePythonTargetsOfSolution(solutionProjects);

            return ResolvePythonTargetsOfOpenedFolder(solutionDirectory);
        }

        private static PythonTargetResolution ResolvePythonTargetsForProject(
            string projectName, string solutionDirectory, IReadOnlyList<SolutionProjectSnapshot> matchedProjects)
        {
            var resolution = new PythonTargetResolution();

            if (IsMSBuildProjectFile(projectName))
                return resolution;

            // A loaded C#/VB/F#/C++ project of that name builds with MSBuild even when its folder holds .py files.
            if (matchedProjects != null && matchedProjects.Any(p => IsMSBuildProjectFile(p.FullName)))
                return resolution;

            string absolutePath = TryGetAbsolutePath(projectName, solutionDirectory);

            if (IsPythonProjectFile(projectName) || IsPythonProjectFile(absolutePath))
            {
                if (absolutePath != null && File.Exists(absolutePath) && IsInsideSolution(absolutePath, solutionDirectory))
                {
                    resolution.Targets.Add(CreatePythonTarget(absolutePath));
                    return resolution;
                }

                if (matchedProjects != null)
                {
                    foreach (SolutionProjectSnapshot project in matchedProjects)
                    {
                        if (!IsPythonProjectFile(project.FullName) || string.IsNullOrEmpty(project.FullName) || !File.Exists(project.FullName))
                            continue;

                        resolution.Targets.Add(new PythonBuildTarget(
                            Path.GetDirectoryName(project.FullName),
                            project.FullName,
                            project.Name,
                            project.UniqueName));
                        return resolution;
                    }
                }

                resolution.Error = $"Project '{projectName}' not found in the open solution.";
                return resolution;
            }

            if (absolutePath != null && File.Exists(absolutePath) && IsPythonProjectMarkerFile(Path.GetFileName(absolutePath)))
            {
                string markerDirectory = Path.GetDirectoryName(absolutePath);
                if (!string.IsNullOrEmpty(markerDirectory) && IsInsideSolution(markerDirectory, solutionDirectory))
                {
                    resolution.Targets.Add(new PythonBuildTarget(markerDirectory, null, Path.GetFileName(markerDirectory)));
                    return resolution;
                }
            }

            // A .pyproj loaded in the solution is matched by its project name, not only by its file path.
            if (matchedProjects != null)
            {
                foreach (SolutionProjectSnapshot project in matchedProjects)
                {
                    if (!IsPythonProjectFile(project.FullName) || string.IsNullOrEmpty(project.FullName) || !File.Exists(project.FullName))
                        continue;

                    resolution.Targets.Add(new PythonBuildTarget(
                        Path.GetDirectoryName(project.FullName),
                        project.FullName,
                        project.Name,
                        project.UniqueName));
                    return resolution;
                }
            }

            if (absolutePath != null && Directory.Exists(absolutePath) && IsInsideSolution(absolutePath, solutionDirectory) &&
                (HasPythonProjectMarkers(absolutePath) || HasPythonSourceFiles(absolutePath)))
            {
                string label = DirectoryPath.GetName(absolutePath);
                resolution.Targets.Add(new PythonBuildTarget(absolutePath, null, label));
            }

            return resolution;
        }

        /// <summary>A solution with only .pyproj projects is checked folder by folder; a mixed solution keeps the MSBuild build.</summary>
        private static PythonTargetResolution ResolvePythonTargetsOfSolution(IReadOnlyList<SolutionProjectSnapshot> solutionProjects)
        {
            var resolution = new PythonTargetResolution();
            if (solutionProjects == null || solutionProjects.Count == 0)
                return resolution;

            if (solutionProjects.Any(p => IsMSBuildProjectFile(p.FullName)))
                return resolution;

            var directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (SolutionProjectSnapshot project in solutionProjects)
            {
                string fullName = project.FullName;
                if (!IsPythonProjectFile(fullName) || string.IsNullOrEmpty(fullName) || !File.Exists(fullName))
                    continue;

                string directory = Path.GetDirectoryName(fullName);
                if (string.IsNullOrEmpty(directory) || !directories.Add(directory))
                    continue;

                resolution.Targets.Add(new PythonBuildTarget(directory, fullName, project.Name ?? Path.GetFileNameWithoutExtension(fullName), project.UniqueName));
            }

            return resolution;
        }

        private static List<SolutionProjectSnapshot> SnapshotProjects(IEnumerable<Project> projects)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var snapshots = new List<SolutionProjectSnapshot>();
            if (projects == null)
                return snapshots;

            foreach (Project project in projects)
            {
                string fullName = ProjectFinder.SafeName(project, ProjectField.FullName);
                snapshots.Add(new SolutionProjectSnapshot(
                    ProjectFinder.SafeName(project, ProjectField.Name),
                    ProjectFinder.SafeName(project, ProjectField.UniqueName),
                    fullName));
            }

            return snapshots;
        }

        private static List<SolutionProjectSnapshot> CollectProjectSnapshots(DTE2 dte)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var snapshots = new List<SolutionProjectSnapshot>();
            foreach (Project project in dte.Solution.Projects)
                CollectProjectSnapshotsRecursive(project, snapshots);
            return snapshots;
        }

        private static void CollectProjectSnapshotsRecursive(Project project, List<SolutionProjectSnapshot> snapshots)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (project == null)
                return;

            if (ProjectFinder.IsSolutionFolder(project))
            {
                try
                {
                    foreach (ProjectItem item in project.ProjectItems)
                    {
                        if (item?.SubProject != null)
                            CollectProjectSnapshotsRecursive(item.SubProject, snapshots);
                    }
                }
                catch (Exception ex)
                {
                    InternalLogger.Debug($"BuildSolution: cannot enumerate a solution folder: {ex.Message}");
                }

                return;
            }

            string fullName = ProjectFinder.SafeName(project, ProjectField.FullName);
            if (!string.IsNullOrEmpty(fullName))
            {
                snapshots.Add(new SolutionProjectSnapshot(
                    ProjectFinder.SafeName(project, ProjectField.Name),
                    ProjectFinder.SafeName(project, ProjectField.UniqueName),
                    fullName));
            }
        }

        /// <summary>
        /// VS Open Folder: no .sln, so the opened folder is checked when it holds a Python project or .py files.
        /// </summary>
        private static PythonTargetResolution ResolvePythonTargetsOfOpenedFolder(string solutionDirectory)
        {
            var resolution = new PythonTargetResolution();
            if (string.IsNullOrEmpty(solutionDirectory) || !Directory.Exists(solutionDirectory))
                return resolution;

            if (HasPythonProjectMarkers(solutionDirectory) || HasPythonSourceFiles(solutionDirectory))
            {
                string label = DirectoryPath.GetName(solutionDirectory);
                resolution.Targets.Add(new PythonBuildTarget(solutionDirectory, null, label));
            }

            return resolution;
        }

        /// <summary>Build of an open folder: a CMake project is built by Visual Studio, a Python project is checked, .NET builds need an open solution.</summary>
        private async Task<object> BuildFolderAsync(
            string trimmedProjectName,
            WorkspaceInfo workspace,
            int timeoutSeconds,
            TimeSpan appliedTimeout,
            CancellationToken cancellationToken)
        {
            string folderDirectory = workspace.RootDirectory;
            string folderName = DirectoryPath.GetName(folderDirectory);

            await TaskScheduler.Default;

            string cmakeListsPath = ResolveFolderCmakeTarget(trimmedProjectName, folderDirectory);
            if (cmakeListsPath != null)
                return await BuildCmakeFolderAsync(workspace, cmakeListsPath, folderName, folderDirectory, timeoutSeconds, cancellationToken).ConfigureAwait(false);

            PythonTargetResolution resolution = string.IsNullOrEmpty(trimmedProjectName)
                ? ResolvePythonTargetsOfOpenedFolder(folderDirectory)
                : ResolvePythonTargetsForProject(trimmedProjectName, folderDirectory, null);

            if (resolution.Error != null || resolution.Targets.Count == 0)
                return ErrorResponse(DescribeMissingFolderTarget(trimmedProjectName), folderName, folderDirectory);

            try
            {
                return await RunPythonCheckAsync(
                    resolution.Targets, folderName, folderDirectory, folderDirectory, timeoutSeconds, appliedTimeout, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return ErrorResponse("Build was cancelled.", folderName, folderDirectory);
            }
            catch (Exception ex)
            {
                InternalLogger.Error("BuildSolution: Python check failed unexpectedly", ex);
                return ErrorResponse($"Python check failed: {ex.Message}", folderName, folderDirectory);
            }
        }

        /// <summary>Path of the CMakeLists.txt to build in an open folder: the root one, or the file or folder named by project_name; null when Python is checked instead.</summary>
        internal static string ResolveFolderCmakeTarget(string projectName, string folderDirectory)
        {
            if (string.IsNullOrEmpty(folderDirectory))
                return null;

            if (string.IsNullOrEmpty(projectName))
            {
                string rootLists = Path.Combine(folderDirectory, CMakeListsFileName);
                return File.Exists(rootLists) ? TryGetAbsolutePath(rootLists, folderDirectory) : null;
            }

            string absolutePath = TryGetAbsolutePath(projectName, folderDirectory);
            if (absolutePath == null || !IsInsideSolution(absolutePath, folderDirectory))
                return null;

            // A Python project file names Python even in a folder that also holds CMakeLists.txt.
            if (IsPythonProjectFile(absolutePath) || IsPythonProjectMarkerFile(Path.GetFileName(absolutePath)))
                return null;

            if (File.Exists(absolutePath) && string.Equals(Path.GetFileName(absolutePath), CMakeListsFileName, StringComparison.OrdinalIgnoreCase))
                return absolutePath;

            if (Directory.Exists(absolutePath))
            {
                // A folder that holds both CMakeLists.txt and Python is built with CMake, like Build All in the open folder.
                string nestedLists = Path.Combine(absolutePath, CMakeListsFileName);
                if (File.Exists(nestedLists))
                    return TryGetAbsolutePath(nestedLists, folderDirectory);
            }

            return null;
        }

        /// <summary>Builds a CMake project through the folder build service and turns its output into the response.</summary>
        private async Task<object> BuildCmakeFolderAsync(
            WorkspaceInfo workspace,
            string cmakeListsPath,
            string folderName,
            string folderDirectory,
            int timeoutSeconds,
            CancellationToken cancellationToken)
        {
            if (_folderBuild == null)
                return ErrorResponse("Folder builds are not available in this Visual Studio window.", folderName, folderDirectory);

            FolderBuildResult result;
            using (var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                if (timeoutSeconds > 0)
                    timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

                try
                {
                    result = await _folderBuild.BuildCMakeProjectAsync(workspace, cmakeListsPath, timeoutCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return cancellationToken.IsCancellationRequested
                        ? ErrorResponse("Build was cancelled.", folderName, folderDirectory)
                        : ErrorResponse($"Build timed out after {timeoutSeconds} second(s). It may still be running in Visual Studio.", folderName, folderDirectory);
                }
                catch (Exception ex)
                {
                    InternalLogger.Error("BuildSolution: CMake folder build failed unexpectedly", ex);
                    return ErrorResponse($"Build failed: {ex.Message}", folderName, folderDirectory);
                }
            }

            if (result == null)
                return ErrorResponse("Build failed: no result from the folder build.", folderName, folderDirectory);

            if (!result.Success && !string.IsNullOrEmpty(result.ErrorMessage))
            {
                string message = result.ErrorMessage;
                if (result.NoBuildAction)
                    message += DescribePythonAlternative(cmakeListsPath, folderDirectory);

                return ErrorResponse(message, folderName, folderDirectory);
            }

            string errorDetail = null;
            var messages = new List<BuildMessage>();
            if (!result.Success)
                messages = DescribeCmakeFailure(result, folderDirectory, Path.GetDirectoryName(cmakeListsPath), out errorDetail);

            return new BuildSolutionResponse
            {
                Success = result.Success,
                SolutionName = folderName,
                SolutionPath = folderDirectory,
                ProjectName = MakeRelativeToFolder(cmakeListsPath, folderDirectory),
                Configuration = result.Configuration,
                TimeoutSecondsApplied = timeoutSeconds,
                Messages = messages,
                ErrorMessage = errorDetail
            };
        }

        /// <summary>Errors of a failed CMake build: CMake script errors, then compiler diagnostics, capped, and the summary text; the last output lines replace the errors when none was recognized.</summary>
        internal static List<BuildMessage> DescribeCmakeFailure(FolderBuildResult result, string folderDirectory, string projectDirectory, out string errorDetail)
        {
            var messages = new List<BuildMessage>();

            foreach (CMakeDiagnostic diagnostic in CMakeDiagnosticParser.Parse(result.OutputLines, folderDirectory, projectDirectory))
            {
                messages.Add(new BuildMessage
                {
                    Code = CMakeDiagnosticParser.ErrorCode,
                    File = diagnostic.File,
                    Line = diagnostic.Line,
                    Message = diagnostic.Message
                });
            }

            foreach (FolderBuildIssue issue in result.Issues)
            {
                messages.Add(new BuildMessage
                {
                    Code = string.IsNullOrEmpty(issue.Code) ? null : issue.Code,
                    File = issue.File,
                    Line = issue.Line,
                    Column = issue.Column,
                    Message = issue.Message
                });
            }

            messages = DeduplicateDiagnostics(messages);

            // Ninja reports a failed self-regeneration with a file that does not exist; it only repeats the CMake error already reported.
            if (messages.Any(m => !IsNinjaRegenerationError(m)))
                messages.RemoveAll(IsNinjaRegenerationError);

            int totalErrors = messages.Count;
            if (messages.Count > MaxReportedErrors)
                messages.RemoveRange(MaxReportedErrors, messages.Count - MaxReportedErrors);

            errorDetail = FailureSummary(null, messages.Count, totalErrors);
            if (messages.Count > 0)
                errorDetail += " See messages for details.";
            else if (result.OutputLines.Count == 0)
                errorDetail += " No build output available.";
            else
            {
                int start = Math.Max(0, result.OutputLines.Count - ErrorDetailTailLineCount);
                errorDetail += " Last output lines:\n" + string.Join(Environment.NewLine, result.OutputLines.Skip(start).Select(l => l.Trim()).Where(l => l.Length > 0));
            }

            return messages;
        }

        /// <summary>True for the error Ninja gives when its own regeneration of build.ninja fails: a file that does not exist and the regeneration text.</summary>
        private static bool IsNinjaRegenerationError(BuildMessage message)
        {
            string text = message.Message ?? string.Empty;
            if (text.IndexOf("build.ninja", StringComparison.OrdinalIgnoreCase) < 0 ||
                text.IndexOf("rebuilding", StringComparison.OrdinalIgnoreCase) < 0)
                return false;

            string file = message.File ?? string.Empty;
            if (file.Length == 0)
                return true;

            if (!file.EndsWith("ninja", StringComparison.OrdinalIgnoreCase))
                return false;

            try
            {
                return !File.Exists(file);
            }
            catch (Exception)
            {
                return true;
            }
        }

        /// <summary>Hint of the Python project file next to the CMakeLists.txt, the only way to check Python in a folder that also holds CMakeLists.txt.</summary>
        internal static string DescribePythonAlternative(string cmakeListsPath, string folderDirectory)
        {
            string directory = string.IsNullOrEmpty(cmakeListsPath) ? null : Path.GetDirectoryName(cmakeListsPath);
            if (string.IsNullOrEmpty(directory))
                return string.Empty;

            string pythonFile = FindPythonProjectFile(directory);
            if (string.IsNullOrEmpty(pythonFile))
                return string.Empty;

            string relative = MakeRelativeToFolder(Path.Combine(directory, pythonFile), folderDirectory);
            return $" A Python project file '{relative}' is in the same folder: pass it in 'project_name' to check Python instead.";
        }

        /// <summary>Python project file of a folder: one of the files that name a Python project, never a bare .py script.</summary>
        private static string FindPythonProjectFile(string directory)
        {
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
                return null;

            try
            {
                foreach (string marker in PythonProjectMarkerFiles)
                {
                    if (File.Exists(Path.Combine(directory, marker)))
                        return marker;
                }

                string[] projects = Directory.GetFiles(directory, "*.pyproj", SearchOption.TopDirectoryOnly);
                if (projects.Length > 0)
                    return Path.GetFileName(projects[0]);
            }
            catch (Exception ex)
            {
                InternalLogger.Debug($"BuildSolution: cannot look for a Python project file in '{directory}': {ex.Message}");
            }

            return null;
        }

        /// <summary>Path of a file inside the open folder as it is shown to the model; a path outside it stays absolute.</summary>
        internal static string MakeRelativeToFolder(string path, string folderDirectory)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(folderDirectory))
                return path;

            try
            {
                string folder = Path.GetFullPath(folderDirectory).TrimEnd('\\');
                string full = Path.GetFullPath(path);

                return full.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase)
                    ? full.Substring(folder.Length + 1)
                    : full;
            }
            catch (Exception)
            {
                return path;
            }
        }

        /// <summary>Why nothing was built in an open folder: only the folder itself is checked by default, so a nested project must be named by its path.</summary>
        internal static string DescribeMissingFolderTarget(string projectName)
        {
            string reason = string.IsNullOrEmpty(projectName)
                ? "No CMake or Python project was found in the root of the open folder; subfolders were not checked."
                : $"'{projectName}' is not a CMake or Python project of the open folder.";

            return reason + " In an open folder a CMake project (CMakeLists.txt) or a Python project can be built: pass the path of a CMakeLists.txt or of a Python project folder or project file, relative to the open folder, in 'project_name'. A CMake target cannot be built on its own. Open the solution to build .NET or C++ projects.";
        }

        private async Task<object> RunPythonCheckAsync(
            List<PythonBuildTarget> targets,
            string solutionName,
            string solutionPath,
            string solutionDirectory,
            int timeoutSeconds,
            TimeSpan appliedTimeout,
            CancellationToken cancellationToken)
        {
            var checker = new PythonBuildChecker(_pythonLocator, _pythonRunner);
            var stopwatch = Stopwatch.StartNew();
            var messages = new List<BuildMessage>();

            int totalMessages = 0;
            string configuration = null;
            string toolError = null;
            string note = null;
            bool success = true;

            foreach (PythonBuildTarget target in targets)
            {
                TimeSpan remaining = appliedTimeout - stopwatch.Elapsed;
                if (remaining <= TimeSpan.Zero)
                {
                    success = false;
                    if (toolError == null)
                        toolError = $"Python check timed out after {timeoutSeconds} second(s).";
                    break;
                }

                PythonCheckResult result = await checker
                    .CheckAsync(target, solutionDirectory, remaining, cancellationToken)
                    .ConfigureAwait(false);

                if (configuration == null)
                    configuration = result.Configuration;

                if (note == null)
                    note = result.Note;

                totalMessages += result.TotalMessages;
                foreach (PythonCheckIssue issue in result.Messages)
                {
                    messages.Add(new BuildMessage
                    {
                        Code = issue.Code,
                        Project = target.ProjectLabel,
                        File = issue.File,
                        Line = issue.Line,
                        Column = issue.Column,
                        Message = issue.Message
                    });
                }

                if (result.Success)
                    continue;

                success = false;
                if (toolError == null && !string.IsNullOrEmpty(result.ErrorMessage))
                    toolError = result.ErrorMessage;
            }

            if (messages.Count > MaxReportedErrors)
                messages.RemoveRange(MaxReportedErrors, messages.Count - MaxReportedErrors);

            string errorMessage = null;
            if (!success)
            {
                if (totalMessages > 0 && !string.IsNullOrEmpty(toolError))
                    errorMessage = $"Python check failed with {totalMessages} error(s). {toolError}";
                else if (totalMessages > 0)
                    errorMessage = $"Python check failed with {totalMessages} error(s).";
                else
                    errorMessage = toolError ?? "Python check failed.";
            }

            PythonBuildTarget singleTarget = targets.Count == 1 ? targets[0] : null;

            return new BuildSolutionResponse
            {
                Success = success,
                SolutionName = solutionName,
                SolutionPath = solutionPath,
                ProjectName = singleTarget?.ProjectLabel,
                ProjectUniqueName = singleTarget?.ProjectUniqueName,
                Configuration = configuration,
                TimeoutSecondsApplied = timeoutSeconds,
                Messages = messages,
                ErrorMessage = errorMessage,
                Note = note
            };
        }

        private static PythonBuildTarget CreatePythonTarget(string pyProjectPath)
        {
            return new PythonBuildTarget(
                Path.GetDirectoryName(pyProjectPath),
                pyProjectPath,
                Path.GetFileNameWithoutExtension(pyProjectPath));
        }

        private static bool HasProjectExtension(string path, string[] extensions)
        {
            if (string.IsNullOrEmpty(path))
                return false;

            foreach (string extension in extensions)
            {
                if (path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static bool IsMSBuildProjectFile(string path) => HasProjectExtension(path, MSBuildProjectExtensions);

        internal static bool IsSolutionFile(string path) => HasProjectExtension(path, SolutionFileExtensions);

        private static bool IsPythonProjectFile(string path)
            => !string.IsNullOrEmpty(path) && path.EndsWith(".pyproj", StringComparison.OrdinalIgnoreCase);

        private static bool IsPythonProjectMarkerFile(string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
                return false;

            foreach (string marker in PythonProjectMarkerFiles)
            {
                if (string.Equals(fileName, marker, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static bool HasPythonProjectMarkers(string directory)
        {
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
                return false;

            try
            {
                foreach (string marker in PythonProjectMarkerFiles)
                {
                    if (File.Exists(Path.Combine(directory, marker)))
                        return true;
                }
            }
            catch (Exception ex)
            {
                InternalLogger.Debug($"BuildSolution: cannot look for Python project files in '{directory}': {ex.Message}");
            }

            return false;
        }

        private static bool HasPythonSourceFiles(string directory)
        {
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
                return false;

            try
            {
                return Directory.GetFiles(directory, "*.py", SearchOption.TopDirectoryOnly).Length > 0;
            }
            catch (Exception ex)
            {
                InternalLogger.Debug($"BuildSolution: cannot list the .py files of '{directory}': {ex.Message}");
                return false;
            }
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

        private static bool IsInsideSolution(string path, string solutionDirectory)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(solutionDirectory))
                return false;

            try
            {
                // Plain TrimEnd: the prefix check below adds the separator back, for a drive root too.
                string solution = Path.GetFullPath(solutionDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string candidate = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

                return string.Equals(candidate, solution, StringComparison.OrdinalIgnoreCase)
                    || candidate.StartsWith(solution + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static readonly Regex _buildErrorRegex = new Regex(
            @"^(?:\d+>)?" +
            @"(?:(?<file>.+?)(?:\((?<line>\d+)(?:,(?<col>\d+)(?:,\d+,\d+)?)?\))?\s*:\s*)?" +
            @"(?:(?:fatal\s+)?(?<kind>error|warning)\s+)" +
            @"(?:(?<code>[A-Za-z]+\d+)\s*:\s*|:)" +
            @"(?<message>.*)$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>Markers that follow the <c>file:line[:column]</c> location of a GCC/Clang diagnostic.</summary>
        private static readonly string[] _compilerDiagnosticMarkers = { ": error: ", ": fatal error: ", ": warning: ", ": note: " };

        /// <summary>Errors of the build log, each with the project MSBuild reported it for.</summary>
        internal static List<BuildMessage> ParseBuildOutput(string output)
        {
            var messages = new List<BuildMessage>();
            if (string.IsNullOrEmpty(output)) return messages;

            foreach (var line in output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string project = TakeProjectSuffix(line.TrimEnd(), out string text);
                var m = _buildErrorRegex.Match(text);
                if (m.Success)
                {
                    if (!string.Equals(m.Groups["kind"].Value, "error", StringComparison.OrdinalIgnoreCase))
                        continue;

                    string message = StripProjectSuffix(m.Groups["message"].Value.Trim());
                    if (message.Length == 0) continue;

                    string code = m.Groups["code"].Value.Trim();

                    messages.Add(new BuildMessage
                    {
                        Code = code.Length == 0 ? null : code,
                        File = m.Groups["file"].Value.Trim(),
                        Line = int.TryParse(m.Groups["line"].Value, out int l) ? l : 0,
                        Column = int.TryParse(m.Groups["col"].Value, out int c) ? c : 0,
                        Message = message,
                        SourceProject = project
                    });
                    continue;
                }

                if (TryParseCompilerDiagnostic(text, out BuildMessage compilerMessage))
                {
                    compilerMessage.SourceProject = project;
                    messages.Add(compilerMessage);
                }
            }

            return DeduplicateDiagnostics(messages);
        }

        /// <summary>Parses the GCC/Clang form <c>file:line[:column]: error: message</c>; a tool error without location keeps the tool name in the message.</summary>
        private static bool TryParseCompilerDiagnostic(string line, out BuildMessage message)
        {
            message = null;

            string text = StripProjectPrefix(line);
            if (text.Length == 0)
                return false;

            if (TryParseBareCompilerError(text, out message))
                return true;

            int markerIndex = -1;
            int markerLength = 0;
            bool isError = false;
            foreach (string marker in _compilerDiagnosticMarkers)
            {
                int index = text.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                if (index < 0 || (markerIndex >= 0 && index >= markerIndex))
                    continue;

                markerIndex = index;
                markerLength = marker.Length;
                isError = marker.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0;
            }

            if (markerIndex <= 0 || !isError)
                return false;

            string location = text.Substring(0, markerIndex).Trim();
            string rest = StripProjectSuffix(text.Substring(markerIndex + markerLength).Trim());
            if (location.Length == 0 || rest.Length == 0)
                return false;

            if (TrySplitLocation(location, out string file, out int lineNumber, out int column))
            {
                message = new BuildMessage
                {
                    File = file,
                    Line = lineNumber,
                    Column = column,
                    Message = rest
                };
                return true;
            }

            message = LooksLikePath(location)
                ? new BuildMessage { File = location, Message = rest }
                : new BuildMessage { File = string.Empty, Message = location + ": " + rest };
            return true;
        }

        /// <summary>Compiler error without any location (<c>error: unknown argument: '-foo'</c>).</summary>
        private static bool TryParseBareCompilerError(string text, out BuildMessage message)
        {
            message = null;

            const string ErrorPrefix = "error: ";
            const string FatalErrorPrefix = "fatal error: ";
            string prefix = text.StartsWith(FatalErrorPrefix, StringComparison.OrdinalIgnoreCase)
                ? FatalErrorPrefix
                : text.StartsWith(ErrorPrefix, StringComparison.OrdinalIgnoreCase) ? ErrorPrefix : null;
            if (prefix == null)
                return false;

            string rest = StripProjectSuffix(text.Substring(prefix.Length).Trim());
            if (rest.Length == 0)
                return false;

            message = new BuildMessage { File = string.Empty, Message = rest };
            return true;
        }

        /// <summary>True when a location without coordinates names a source file rather than a build tool such as <c>collect2</c>.</summary>
        private static bool LooksLikePath(string location)
        {
            return location.IndexOf('\\') >= 0 || location.IndexOf('/') >= 0 || Path.HasExtension(location);
        }

        /// <summary>Removes the <c>1&gt;</c> prefix MSBuild puts in front of a project's output line.</summary>
        private static string StripProjectPrefix(string line)
        {
            string text = line.TrimStart();
            int index = 0;
            while (index < text.Length && char.IsDigit(text[index]))
                index++;

            if (index > 0 && index < text.Length && text[index] == '>')
                return text.Substring(index + 1);

            return text;
        }

        /// <summary>Splits <c>path:line[:column]</c> from the right, so a drive letter does not shift the coordinates.</summary>
        private static bool TrySplitLocation(string location, out string file, out int lineNumber, out int column)
        {
            file = null;
            lineNumber = 0;
            column = 0;

            string text = location.Trim();
            if (text.Length == 0)
                return false;

            int lastSeparator = text.LastIndexOf(':');
            if (lastSeparator <= 0)
                return false;

            if (!int.TryParse(text.Substring(lastSeparator + 1), out int last))
                return false;

            string head = text.Substring(0, lastSeparator);
            int previousSeparator = head.LastIndexOf(':');
            if (previousSeparator > 0 && int.TryParse(head.Substring(previousSeparator + 1), out int previous))
            {
                file = head.Substring(0, previousSeparator);
                lineNumber = previous;
                column = last;
            }
            else
            {
                file = head;
                lineNumber = last;
            }

            return !string.IsNullOrWhiteSpace(file);
        }

        /// <summary>Drops repeated diagnostics in output order; a relative or missing path is compared together with its project.</summary>
        internal static List<BuildMessage> DeduplicateDiagnostics(List<BuildMessage> messages)
        {
            if (messages == null || messages.Count < 2)
                return messages;

            var seen = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<BuildMessage>(messages.Count);
            foreach (BuildMessage message in messages)
            {
                if (seen.Add(DeduplicationKey(message)))
                    result.Add(message);
            }

            return result;
        }

        /// <summary>Identity of a diagnostic; the project is part of it when the path is relative or missing.</summary>
        private static string DeduplicationKey(BuildMessage message)
        {
            string file = message.File == null ? string.Empty : message.File.Replace('/', '\\').Trim();
            string key = file.ToLowerInvariant() + "|" + message.Line + "|" + message.Column + "|" +
                         (message.Code ?? string.Empty) + "|" + (message.Message ?? string.Empty);

            bool identifiedByPath = !string.IsNullOrEmpty(file) && IsRootedFile(file);
            if (identifiedByPath || string.IsNullOrEmpty(message.SourceProject))
                return key;

            return key + "|" + message.SourceProject.Replace('/', '\\').Trim().ToLowerInvariant();
        }

        private static bool IsRootedFile(string file)
        {
            try
            {
                return Path.IsPathRooted(file);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>
        /// Removes the trailing project suffix MSBuild appends to a message (<c>... [C:\src\App\App.csproj]</c>).
        /// </summary>
        internal static string StripProjectSuffix(string message)
        {
            if (string.IsNullOrEmpty(message) || message[message.Length - 1] != ']')
                return message;

            int bracket = message.LastIndexOf(" [", StringComparison.Ordinal);
            if (bracket < 0)
                return message;

            if (!message.EndsWith("proj]", StringComparison.OrdinalIgnoreCase))
                return message;

            return message.Substring(0, bracket).Trim();
        }

        /// <summary>Splits the trailing project suffix off a line and returns the project it names.</summary>
        private static string TakeProjectSuffix(string line, out string text)
        {
            text = line;

            string stripped = StripProjectSuffix(line);
            if (string.Equals(stripped, line, StringComparison.Ordinal))
                return null;

            int bracket = line.LastIndexOf(" [", StringComparison.Ordinal);
            if (bracket < 0)
                return null;

            text = stripped;
            return line.Substring(bracket + 2, line.Length - bracket - 3).Trim();
        }

        /// <summary>
        /// Fills each message's Project from the failed projects and returns the messages of projects that failed earlier first, keeping the output order inside one project.
        /// </summary>
        internal static List<BuildMessage> OrderByFailedProjects(
            List<BuildMessage> messages, IList<string> failedProjects, string solutionDirectory)
        {
            if (messages == null || messages.Count == 0)
                return messages;
            if (failedProjects == null || failedProjects.Count == 0)
                return messages;

            var projectDirectories = new List<string>(failedProjects.Count);
            foreach (var project in failedProjects)
                projectDirectories.Add(TryGetProjectDirectory(solutionDirectory, project));

            bool singleProject = failedProjects.Count == 1 && projectDirectories[0] != null;

            int RankOf(BuildMessage message)
            {
                if (message.File == null)
                    return singleProject ? 0 : -1;

                int best = -1;
                for (int i = 0; i < projectDirectories.Count; i++)
                {
                    string directory = projectDirectories[i];
                    if (directory == null || !message.File.StartsWith(directory, StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (best < 0 || directory.Length > projectDirectories[best].Length)
                        best = i;
                }

                return best >= 0 ? best : (singleProject ? 0 : -1);
            }

            var ranked = messages.Select(m => new { Message = m, Rank = RankOf(m) }).ToList();
            foreach (var item in ranked)
                item.Message.Project = item.Rank >= 0 ? failedProjects[item.Rank] : null;

            return ranked
                .OrderBy(x => x.Rank < 0 ? int.MaxValue : x.Rank)
                .Select(x => x.Message)
                .ToList();
        }

        /// <summary>
        /// Directory of a project given its unique name, with a trailing separator so that a prefix match cannot hit a sibling directory with the same name start.
        /// </summary>
        private static string TryGetProjectDirectory(string solutionDirectory, string projectUniqueName)
        {
            if (string.IsNullOrEmpty(solutionDirectory) || string.IsNullOrEmpty(projectUniqueName))
                return null;

            try
            {
                string directory = Path.GetDirectoryName(Path.GetFullPath(Path.Combine(solutionDirectory, projectUniqueName)));
                if (string.IsNullOrEmpty(directory))
                    return null;

                return directory + Path.DirectorySeparatorChar;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"BuildSolution: cannot resolve the directory of project '{projectUniqueName}'", ex);
                return null;
            }
        }

        /// <summary>
        /// First line of the failure detail: which projects failed and whether the error list was cut.
        /// </summary>
        internal static string FailureSummary(IList<string> failedProjects, int shown, int total)
        {
            string summary = failedProjects?.Count > 0
                ? "Failed projects: " + string.Join(", ", failedProjects) + "."
                : "Build failed.";

            if (total > shown)
                summary += $" Showing {shown} of {total} errors.";

            return summary;
        }

        private static readonly string[] BuildPaneContentMarkers = { "Build started", "==========", "Build FAILED", "Build succeeded" };

        private static readonly string[] BuildActivePaneMarkers = { "==========", "Build FAILED", "Build succeeded", "error" };

        private readonly struct BuildPaneEnd
        {
            public readonly bool Found;
            public readonly int Line;
            public readonly int LineLength;

            public BuildPaneEnd(bool found, int line, int lineLength)
            {
                Found = found;
                Line = line;
                LineLength = lineLength;
            }
        }

        private static OutputWindowPane LocateBuildPaneByGuid(DTE2 dte)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (dte?.ToolWindows?.OutputWindow == null) return null;

            try
            {
                foreach (OutputWindowPane pane in dte.ToolWindows.OutputWindow.OutputWindowPanes)
                {
                    string guid = pane?.Guid;
                    if (!string.IsNullOrEmpty(guid) &&
                        string.Equals(guid.Trim(), BuildOutputPaneGuid, StringComparison.OrdinalIgnoreCase))
                    {
                        return pane;
                    }
                }
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("BuildSolution: LocateBuildPaneByGuid failed", ex);
            }
            return null;
        }

        /// <summary>
        /// Fallback for a host where the built-in pane is missing or is not the one that carries the build output.
        /// </summary>
        private static OutputWindowPane LocateBuildPaneByName(DTE2 dte)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (dte?.ToolWindows?.OutputWindow == null) return null;

            try
            {
                foreach (OutputWindowPane pane in dte.ToolWindows.OutputWindow.OutputWindowPanes)
                {
                    string name = pane?.Name;
                    if (string.IsNullOrEmpty(name)) continue;

                    if (name.IndexOf("build", StringComparison.OrdinalIgnoreCase) >= 0)
                        return pane;
                }
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("BuildSolution: LocateBuildPaneByName failed", ex);
            }
            return null;
        }

        private static OutputWindowPane LocateBuildPane(DTE2 dte)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (dte?.ToolWindows?.OutputWindow == null) return null;

            try
            {
                var byGuid = LocateBuildPaneByGuid(dte);
                if (byGuid != null) return byGuid;

                var byName = LocateBuildPaneByName(dte);
                if (byName != null) return byName;

                foreach (OutputWindowPane pane in dte.ToolWindows.OutputWindow.OutputWindowPanes)
                {
                    if (pane?.TextDocument == null) continue;
                    string text = ReadPaneTail(pane, BuildOutputTailLines);
                    if (text != null && BuildPaneContentMarkers.Any(text.Contains))
                        return pane;
                }

                var active = dte.ToolWindows.OutputWindow.ActivePane;
                string probe = active?.TextDocument != null ? ReadPaneTail(active, BuildOutputTailLines) : null;
                if (probe != null && BuildActivePaneMarkers.Any(probe.Contains))
                    return active;

                return null;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("BuildSolution: LocateBuildPane failed", ex);
                return null;
            }
        }

        private static BuildPaneEnd GetPaneEnd(OutputWindowPane pane)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var end = pane?.TextDocument?.EndPoint;
            return end == null
                ? new BuildPaneEnd(false, 0, 0)
                : new BuildPaneEnd(true, end.Line, end.LineLength);
        }

        /// <summary>
        /// Reads at most the last <paramref name="maxLines"/> lines of the pane in a single COM call.
        /// </summary>
        private static string ReadPaneTail(OutputWindowPane pane, int maxLines)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var doc = pane?.TextDocument;
            if (doc == null) return null;
            try
            {
                var end = doc.EndPoint.CreateEditPoint();
                var start = doc.EndPoint.CreateEditPoint();
                start.StartOfLine();
                start.LineUp(maxLines);
                return start.GetText(end);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("BuildSolution: ReadPaneTail failed", ex);
                return null;
            }
        }

        private async Task<string> StabilizeBuildOutputAsync(DTE2 dte, CancellationToken ct)
        {
            await Task.Delay(BuildOutputInitialDelayMs, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(ct);

            var pane = LocateBuildPane(dte);
            if (pane?.TextDocument == null) return null;

            var previous = GetPaneEnd(pane);
            if (!previous.Found) return null;

            for (int attempt = 0; attempt < BuildOutputMaxPollAttempts; attempt++)
            {
                await Task.Delay(BuildOutputPollDelayMs, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(ct);

                var current = GetPaneEnd(pane);
                if (!current.Found) continue;
                if (current.Line == previous.Line && current.LineLength == previous.LineLength)
                    return ReadPaneTail(pane, BuildOutputTailLines);
                previous = current;
            }
            return ReadPaneTail(pane, BuildOutputTailLines);
        }

        private static BuildSolutionResponse ErrorResponse(string message, string solutionName = null, string solutionPath = null)
        {
            return new BuildSolutionResponse
            {
                Success = false,
                ErrorMessage = message,
                SolutionName = solutionName,
                SolutionPath = solutionPath
            };
        }

        public string GetProcessingMessage(Dictionary<string, object> parameters)
        {
            string projectName = null;
            if (parameters != null && parameters.TryGetValue("project_name", out var v) && v != null)
                projectName = Convert.ToString(v);
            return string.IsNullOrWhiteSpace(projectName)
                ? "Building solution... "
                : $"Building project '{projectName}'... ";
        }

        public string GetCompletionMessage(object result)
        {
            if (result is BuildSolutionResponse resp)
            {
                if (resp.Success)
                    return "Build completed.";

                string firstLine = FirstLineOf(resp.ErrorMessage);
                return string.IsNullOrWhiteSpace(firstLine)
                    ? "Build failed."
                    : $"Build failed. {firstLine}";
            }
            return "Build completed.";
        }

        private static string FirstLineOf(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;
            int index = text.IndexOfAny(new[] { '\r', '\n' });
            return index < 0 ? text : text.Substring(0, index);
        }

        public ToolDefinition GetToolInfo()
        {
            return new ToolDefinition
            {
                Name = ToolName,
                Description = "Builds the currently opened VS solution in the active solution configuration, or a single project when 'project_name' is specified. Use after making code changes to verify they compile. A C/C++ project (.vcxproj) is built by MSBuild like a .NET one, and the compiler and linker diagnostics (MSVC, Clang, GCC, lld-link) are reported with file/line/column details. For a Python project (.pyproj, pyproject.toml or a folder of .py files) it compiles the sources instead of running MSBuild, and also runs ruff when that linter is installed. In an open folder a CMake project (CMakeLists.txt) is built by Visual Studio like Build All, with the generator, preset and configuration chosen in the toolbar, and CMake errors are reported with file and line details; a Python project is checked instead when the folder has no CMakeLists.txt. A nested project is named by its path in 'project_name': a CMakeLists.txt or its folder for CMake, a project folder or project file for Python. Fails if nothing is open in Visual Studio, or a build is already in progress. Returns build status, the configuration that was built, and any compilation errors with file/line/column details.",
                Parameters = new ToolParameters
                {
                    Type = "object",
                    Properties = new Dictionary<string, ToolDetails>
                    {
                        ["project_name"] = new ToolDetails
                        {
                            Type = "string",
                            Description = "Project to build instead of the whole solution. Accepts the project name, unique name, project file name, or the path to its project file (.csproj, .vbproj, .fsproj, .vcxproj, .pyproj), a Python folder, or a CMakeLists.txt or its folder (relative to the workspace (solution) root or absolute). Omit it to build the whole solution; in an open folder the root CMakeLists.txt is built, otherwise a Python project is checked. A CMake target cannot be built on its own."
                        }
                    },
                    Required = new List<string>()
                }
            };
        }
    }

    public class BuildSolutionResponse
    {
        [JsonProperty("success")]
        public bool Success { get; set; }

        [JsonProperty("solution_name")]
        public string SolutionName { get; set; }

        [JsonProperty("solution_path")]
        public string SolutionPath { get; set; }

        [JsonProperty("project_name")]
        public string ProjectName { get; set; }

        [JsonProperty("project_unique_name")]
        public string ProjectUniqueName { get; set; }

        /// <summary>
        /// Active solution configuration the build ran in (<c>Release|Any CPU</c>).
        /// </summary>
        [JsonProperty("configuration", NullValueHandling = NullValueHandling.Ignore)]
        public string Configuration { get; set; }

        /// <summary>
        /// Project configuration the solution configuration mapped the built project to (<c>Release</c>); set only when
        /// a single project was built.
        /// </summary>
        [JsonProperty("project_configuration", NullValueHandling = NullValueHandling.Ignore)]
        public string ProjectConfiguration { get; set; }

        [JsonProperty("timeout_seconds_applied", NullValueHandling = NullValueHandling.Ignore)]
        public int? TimeoutSecondsApplied { get; set; }

        [JsonProperty("error_message", NullValueHandling = NullValueHandling.Ignore)]
        public string ErrorMessage { get; set; }

        /// <summary>Limit notice of a Python check that is incomplete but not failed.</summary>
        [JsonProperty("note", NullValueHandling = NullValueHandling.Ignore)]
        public string Note { get; set; }

        [JsonProperty("build_messages")]
        public List<BuildMessage> Messages { get; set; } = new List<BuildMessage>();
    }

    public class BuildMessage
    {
        /// <summary>
        /// Compiler or tool error code (<c>CS0103</c>, <c>MSB3027</c>).
        /// </summary>
        [JsonProperty("code", NullValueHandling = NullValueHandling.Ignore)]
        public string Code { get; set; }

        [JsonProperty("project")]
        public string Project { get; set; }

        /// <summary>Project from the suffix of the diagnostic line; read only by the deduplication.</summary>
        internal string SourceProject { get; set; }

        [JsonProperty("file")]
        public string File { get; set; }

        [JsonProperty("line")]
        public int Line { get; set; }

        [JsonProperty("column")]
        public int Column { get; set; }

        [JsonProperty("message")]
        public string Message { get; set; }
    }
}
