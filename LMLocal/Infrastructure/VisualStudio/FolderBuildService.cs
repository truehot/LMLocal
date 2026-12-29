using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using EnvDTE;
using EnvDTE80;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Cpp;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Threading;
using Microsoft.VisualStudio.Workspace;
using Microsoft.VisualStudio.Workspace.Build;
using Microsoft.VisualStudio.Workspace.VSIntegration.Contracts;
using VsBuildMessage = Microsoft.VisualStudio.Workspace.Build.BuildMessage;

namespace LMLocal.Infrastructure.VisualStudio
{
    /// <summary>One compiler diagnostic of a folder build, free of Visual Studio types.</summary>
    internal sealed class FolderBuildIssue
    {
        /// <summary>Tool error code (<c>C2065</c>, <c>LNK2019</c>); null when the tool gave none.</summary>
        public string Code { get; set; }

        /// <summary>Path of the file, as the build reported it; null when the diagnostic has no file.</summary>
        public string File { get; set; }

        public int Line { get; set; }

        public int Column { get; set; }

        public string Message { get; set; }
    }

    /// <summary>Outcome of a folder build through the Visual Studio build action, free of Visual Studio types.</summary>
    internal sealed class FolderBuildResult
    {
        /// <summary>The action reported the build as successful.</summary>
        public bool Success { get; set; }

        /// <summary>Why the build did not run or could not be followed; null when it ran.</summary>
        public string ErrorMessage { get; set; }

        /// <summary>True when Visual Studio offers no build action for the CMakeLists.txt, so the error tells about the configuration.</summary>
        public bool NoBuildAction { get; set; }

        /// <summary>Configuration the build ran in (<c>Debug</c>, <c>Release</c>); null when Visual Studio gave none.</summary>
        public string Configuration { get; set; }

        /// <summary>Compiler diagnostics received with the progress of the build.</summary>
        public List<FolderBuildIssue> Issues { get; } = new List<FolderBuildIssue>();

        /// <summary>Text lines of the build output in the order they arrived, with their indentation; CMake errors are parsed from them.</summary>
        public List<string> OutputLines { get; } = new List<string>();

        /// <summary>Failure that did not let the build start.</summary>
        public static FolderBuildResult Failure(string errorMessage)
        {
            return new FolderBuildResult { ErrorMessage = errorMessage };
        }
    }

    /// <summary>Builds a CMake project of an open folder through the Visual Studio action that Build All uses.</summary>
    internal interface IFolderBuildService
    {
        /// <summary>
        /// Builds the CMake project whose <paramref name="cmakeListsPath"/> is the file inside the open <paramref name="workspace"/>; the call throws
        /// <see cref="OperationCanceledException"/> when <paramref name="cancellationToken"/> stops it.
        /// </summary>
        Task<FolderBuildResult> BuildCMakeProjectAsync(WorkspaceInfo workspace, string cmakeListsPath, CancellationToken cancellationToken);
    }

    /// <summary>
    /// The only place that uses the folder workspace API: takes the Build All action of a CMakeLists.txt, saves the changed documents of the folder,
    /// runs the action and collects its output. Generator, preset, configuration and build folder belong to the Visual Studio toolbar.
    /// </summary>
    internal sealed class FolderBuildService : IFolderBuildService
    {
        /// <summary>How long the Build All action may take to appear: Visual Studio offers it only after the CMake project finished configuring.</summary>
        private static readonly TimeSpan ActionWaitTimeout = TimeSpan.FromSeconds(30);

        /// <summary>Interval between looks for the Build All action.</summary>
        private static readonly TimeSpan ActionPollDelay = TimeSpan.FromMilliseconds(250);

        /// <summary>GUID of the CMake output pane, where Visual Studio writes configuration errors.</summary>
        private const string CMakeOutputPaneGuid = "{A8CF0B12-9008-4A67-B032-320728452B5F}";

        /// <summary>How many trailing lines of the CMake output pane are read.</summary>
        private const int MaxCMakePaneLines = 500;

        /// <summary>Max number of CMake configuration errors listed when there is no build action.</summary>
        private const int MaxCMakePaneErrors = 25;

        private readonly IVsDependencies _vsDependencies;
        private readonly IWorkspaceContext _workspaceContext;
        private int _buildClaimed;

        public FolderBuildService(IVsDependencies vsDependencies, IWorkspaceContext workspaceContext)
        {
            _vsDependencies = vsDependencies ?? throw new ArgumentNullException(nameof(vsDependencies));
            _workspaceContext = workspaceContext ?? throw new ArgumentNullException(nameof(workspaceContext));
        }

        public async Task<FolderBuildResult> BuildCMakeProjectAsync(WorkspaceInfo workspace, string cmakeListsPath, CancellationToken cancellationToken)
        {
            if (Interlocked.CompareExchange(ref _buildClaimed, 1, 0) != 0)
                return FolderBuildResult.Failure("Build is already in progress.");

            try
            {
                string folderDirectory = workspace?.RootDirectory;
                if (string.IsNullOrEmpty(folderDirectory) || string.IsNullOrEmpty(cmakeListsPath))
                    return FolderBuildResult.Failure(WorkspaceMessages.ChangedDuringCall);

                string notReady = await GetNotReadyErrorAsync(workspace, folderDirectory, cancellationToken).ConfigureAwait(false);
                if (notReady != null)
                    return FolderBuildResult.Failure(notReady);

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
                string saveError = SaveModifiedDocuments(folderDirectory, cancellationToken);
                if (saveError != null)
                    return FolderBuildResult.Failure(saveError);

                IWorkspace folderWorkspace = GetFolderWorkspace();
                await TaskScheduler.Default;

                IFileContextAction action = await WaitForBuildActionAsync(folderWorkspace, folderDirectory, cmakeListsPath, cancellationToken).ConfigureAwait(false);

                notReady = await GetNotReadyErrorAsync(workspace, folderDirectory, cancellationToken).ConfigureAwait(false);
                if (notReady != null)
                    return FolderBuildResult.Failure(notReady);

                if (action == null)
                    return await DescribeMissingBuildActionAsync(cmakeListsPath, folderDirectory, cancellationToken).ConfigureAwait(false);

                string configuration = ReadConfiguration(action);
                var progress = new FolderBuildProgress();

                IFileContextActionResult actionResult;
                try
                {
                    actionResult = await action.ExecuteAsync(progress, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    InternalLogger.Warn($"FolderBuildService: the build of '{cmakeListsPath}' failed in Visual Studio", ex);
                    return FolderBuildResult.Failure($"Build failed: {ex.Message}");
                }

                FolderBuildResult result = progress.ToResult();
                result.Success = actionResult?.IsSuccess == true;
                result.Configuration = configuration;
                return result;
            }
            finally
            {
                Interlocked.Exchange(ref _buildClaimed, 0);
            }
        }

        /// <summary>Error that keeps the build from starting: the open workspace must still be the same folder and Visual Studio must not be building.</summary>
        private async Task<string> GetNotReadyErrorAsync(WorkspaceInfo workspace, string folderDirectory, CancellationToken cancellationToken)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

            if (!ReferenceEquals(workspace, _workspaceContext.Current) || _workspaceContext.Current.Kind != WorkspaceKind.Folder)
                return WorkspaceMessages.ChangedDuringCall;

            IWorkspace current = GetFolderWorkspace();
            if (current == null || !string.Equals(TrimSeparators(current.Location), TrimSeparators(folderDirectory), StringComparison.OrdinalIgnoreCase))
                return WorkspaceMessages.ChangedDuringCall;

            if (KnownUIContexts.SolutionBuildingContext.IsActive)
                return "Build is already in progress.";

            return null;
        }

        /// <summary>The open folder; its service is a MEF export and is not available through the service provider.</summary>
        private static IWorkspace GetFolderWorkspace()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var componentModel = ServiceProvider.GlobalProvider.GetService(typeof(SComponentModel)) as IComponentModel;
            return componentModel?.GetService<IVsFolderWorkspaceService>()?.CurrentWorkspace;
        }

        /// <summary>Saves the changed documents that belong to the folder; the build action itself builds what is on disk, so an editor buffer would be lost.</summary>
        private string SaveModifiedDocuments(string folderDirectory, CancellationToken cancellationToken)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            DTE2 dte = _vsDependencies.GetDTE();
            Documents documents = dte?.Documents;
            if (documents == null)
                return null;

            foreach (Document document in documents)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string path;
                bool saved;
                try
                {
                    path = document?.FullName;
                    if (string.IsNullOrEmpty(path) || !IsInsideFolder(path, folderDirectory))
                        continue;

                    saved = document.Saved;
                }
                catch (Exception ex)
                {
                    InternalLogger.Debug($"FolderBuildService: cannot read an open document: {ex.Message}");
                    continue;
                }

                if (saved)
                    continue;

                try
                {
                    if (document.Save() != vsSaveStatus.vsSaveSucceeded)
                        return $"Could not save '{path}' before the build.";
                }
                catch (Exception ex)
                {
                    InternalLogger.Warn($"FolderBuildService: cannot save '{path}' before the build", ex);
                    return $"Could not save '{path}' before the build: {ex.Message}";
                }
            }

            return null;
        }

        /// <summary>Waits for the Build All action of the CMakeLists.txt, which appears once Visual Studio finished configuring the project; null when configuring failed or took too long.</summary>
        private async Task<IFileContextAction> WaitForBuildActionAsync(IWorkspace workspace, string folderDirectory, string cmakeListsPath, CancellationToken cancellationToken)
        {
            var failureWatch = new CMakeConfigureFailureWatch(folderDirectory, Path.GetDirectoryName(cmakeListsPath));
            var stopwatch = Stopwatch.StartNew();
            while (true)
            {
                IFileContextAction action = await FindBuildActionAsync(workspace, cmakeListsPath, cancellationToken).ConfigureAwait(false);
                if (action != null)
                    return action;

                if (stopwatch.Elapsed >= ActionWaitTimeout)
                    return null;

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
                string paneText = ReadCMakePaneText();
                await TaskScheduler.Default;

                if (failureWatch.IsSettled(paneText, stopwatch.Elapsed))
                    return null;

                await Task.Delay(ActionPollDelay, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>The action Visual Studio runs for Build All of a CMakeLists.txt; null while there is none.</summary>
        private static async Task<IFileContextAction> FindBuildActionAsync(IWorkspace workspace, string cmakeListsPath, CancellationToken cancellationToken)
        {
            if (workspace == null)
                return null;

            try
            {
                var groups = await workspace
                    .GetFileContextActionsAsync(cmakeListsPath, new[] { BuildContextTypes.BuildAllContextTypeGuid }, cancellationToken)
                    .ConfigureAwait(false);

                if (groups == null)
                    return null;

                foreach (var group in groups)
                {
                    if (group == null)
                        continue;

                    foreach (IFileContextAction action in group)
                    {
                        if (action != null)
                            return action;
                    }
                }

                return null;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                InternalLogger.Debug($"FolderBuildService: cannot get the build action of '{cmakeListsPath}': {ex.Message}");
                return null;
            }
        }

        /// <summary>Why Visual Studio has no build for the CMakeLists.txt, together with the configuration errors of the CMake pane.</summary>
        private async Task<FolderBuildResult> DescribeMissingBuildActionAsync(string cmakeListsPath, string folderDirectory, CancellationToken cancellationToken)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
            string paneText = ReadCMakePaneText();
            await TaskScheduler.Default;

            var message = new StringBuilder();
            message.Append($"Visual Studio has no build for '{cmakeListsPath}': the CMake project is still being configured, its configuration failed, it is not a source directory of the folder's CMake settings, or the CMake tools are not installed.");

            List<CMakeDiagnostic> errors = ParseCMakePaneErrors(paneText, folderDirectory, Path.GetDirectoryName(cmakeListsPath));
            if (errors.Count > 0)
            {
                message.Append(errors.Count > MaxCMakePaneErrors
                    ? $"\nCMake errors (showing {MaxCMakePaneErrors} of {errors.Count}):"
                    : "\nCMake errors:");
                foreach (CMakeDiagnostic error in errors.Take(MaxCMakePaneErrors))
                    message.Append("\n").Append(error.ToString());
            }

            return new FolderBuildResult { NoBuildAction = true, ErrorMessage = message.ToString() };
        }

        /// <summary>CMake errors of the CMake output pane; Visual Studio clears the pane before every configure, so the text belongs to the last one.</summary>
        private static List<CMakeDiagnostic> ParseCMakePaneErrors(string paneText, string folderDirectory, string projectDirectory)
        {
            if (string.IsNullOrEmpty(paneText))
                return new List<CMakeDiagnostic>();

            return CMakeDiagnosticParser.Parse(paneText.Split(new[] { '\r', '\n' }), folderDirectory, projectDirectory);
        }

        private string ReadCMakePaneText()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            DTE2 dte = _vsDependencies.GetDTE();
            var panes = dte?.ToolWindows?.OutputWindow?.OutputWindowPanes;
            if (panes == null)
                return null;

            try
            {
                foreach (OutputWindowPane pane in panes)
                {
                    string guid = pane?.Guid;
                    if (string.IsNullOrEmpty(guid) || !string.Equals(guid.Trim(), CMakeOutputPaneGuid, StringComparison.OrdinalIgnoreCase))
                        continue;

                    TextDocument document = pane.TextDocument;
                    if (document == null)
                        return null;

                    EditPoint end = document.EndPoint.CreateEditPoint();
                    EditPoint start = end.CreateEditPoint();
                    start.StartOfLine();
                    start.LineUp(MaxCMakePaneLines);
                    return start.GetText(end);
                }
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("FolderBuildService: cannot read the CMake output pane", ex);
            }

            return null;
        }

        /// <summary>Configuration the action builds, from the build configuration context of the folder workspace.</summary>
        private static string ReadConfiguration(IFileContextAction action)
        {
            object context = action?.Source?.Context;
            if (context is IBuildConfigurationContext configuration)
                return configuration.BuildConfiguration;

            if (context is BuildListRequest request)
                return request.BuildConfigurationContext?.BuildConfiguration;

            return null;
        }

        private static string TrimSeparators(string path)
        {
            return path == null ? null : path.TrimEnd('\\', '/');
        }

        private static bool IsInsideFolder(string path, string folderDirectory)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(folderDirectory))
                return false;

            try
            {
                string folder = Path.GetFullPath(folderDirectory).TrimEnd('\\');
                string candidate = Path.GetFullPath(path);

                return candidate.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Collects the output lines and the errors of the build. Visual Studio reports them only to a progress object that also implements <c>IProgress&lt;BuildMessage&gt;</c>.</summary>
        private sealed class FolderBuildProgress : IProgress<IFileContextActionProgressUpdate>, IProgress<VsBuildMessage>
        {
            /// <summary>How many trailing output lines are kept; an older line is dropped once the cap is reached.</summary>
            private const int MaxOutputLines = 4000;

            private readonly object _lock = new object();
            private readonly List<FolderBuildIssue> _issues = new List<FolderBuildIssue>();
            private readonly Queue<string> _lines = new Queue<string>();

            /// <summary>Does nothing: these updates carry no build output.</summary>
            public void Report(IFileContextActionProgressUpdate value)
            {
            }

            public void Report(VsBuildMessage value)
            {
                if (value == null)
                    return;

                lock (_lock)
                {
                    AddLine(value.LogMessage);

                    if (value.Type == VsBuildMessage.TaskType.Error)
                        AddIssue(value);
                }
            }

            public FolderBuildResult ToResult()
            {
                lock (_lock)
                {
                    var result = new FolderBuildResult();
                    result.Issues.AddRange(_issues);
                    result.OutputLines.AddRange(_lines);
                    return result;
                }
            }

            private void AddLine(string line)
            {
                if (string.IsNullOrWhiteSpace(line))
                    return;

                if (_lines.Count >= MaxOutputLines)
                    _lines.Dequeue();

                _lines.Enqueue(line.TrimEnd());
            }

            private void AddIssue(VsBuildMessage message)
            {
                string text = string.IsNullOrWhiteSpace(message.TaskText) ? message.LogMessage : message.TaskText;
                if (string.IsNullOrWhiteSpace(text))
                    text = message.Code;

                if (string.IsNullOrWhiteSpace(text))
                    return;

                _issues.Add(new FolderBuildIssue
                {
                    Code = message.Code,
                    File = message.File,
                    Line = message.LineNumber,
                    Column = message.ColumnNumber,
                    Message = text.Trim()
                });
            }
        }
    }
}
