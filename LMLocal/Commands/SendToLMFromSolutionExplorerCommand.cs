using System;
using System.Collections.Generic;
using System.ComponentModel.Design;
using System.IO;
using System.Linq;
using System.Text;
using EnvDTE;
using EnvDTE80;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.ChatSession;
using LMLocal.Core.Common;
using Microsoft.VisualStudio.Shell;
using Task = System.Threading.Tasks.Task;

namespace LMLocal.Commands
{
    /// <summary>
    /// Command handler for "Send to LM Local" context menu items in the Solution Explorer.
    /// </summary>
    internal sealed class SendToLMFromSolutionExplorerCommand
    {
        public const int CommandIdItem = 0x0208;
        public const int CommandIdFolder = 0x0209;
        public const int CommandIdProject = 0x020A;
        public const int CommandIdSolution = 0x020B;
        public static readonly Guid CommandSet = new Guid("c29700c4-7786-468f-bf99-0ecb9d69343f");

        // Shared with every other "send many files" entry point; see PromptContentLimits.
        private const int MaxFilesWithContent = PromptContentLimits.MaxFilesWithContent;
        private const int MaxTotalContentBytes = PromptContentLimits.MaxTotalContentBytes;
        private const int MaxFolderFlatFiles = 20;

        private static readonly string SolutionFolderKind = "{66A26720-8FB5-11D2-AA7E-00C04F688DDE}";

        private readonly AsyncPackage _package;
        private readonly ISessionManager _sessionManager;
        private readonly IWorkspaceContext _workspace;

        private SendToLMFromSolutionExplorerCommand(
            AsyncPackage package,
            OleMenuCommandService commandService,
            ISessionManager sessionManager,
            IWorkspaceContext workspace)
        {
            _package = package ?? throw new ArgumentNullException(nameof(package));
            _sessionManager = sessionManager;
            _workspace = workspace;

            RegisterCommand(commandService, CommandIdItem, Execute);
            RegisterCommand(commandService, CommandIdFolder, Execute);
            RegisterCommand(commandService, CommandIdProject, Execute);
            RegisterCommand(commandService, CommandIdSolution, Execute);
        }

        private void RegisterCommand(OleMenuCommandService commandService, int commandId, EventHandler executeHandler)
        {
            var menuCommandID = new CommandID(CommandSet, commandId);
            var menuItem = new OleMenuCommand(executeHandler, menuCommandID);
            menuItem.BeforeQueryStatus += OnBeforeQueryStatus;
            commandService.AddCommand(menuItem);
        }

        public static async Task InitializeAsync(AsyncPackage package, ISessionManager sessionManager, IWorkspaceContext workspace)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(package.DisposalToken);

            if (await package.GetServiceAsync(typeof(IMenuCommandService)) is OleMenuCommandService commandService)
            {
                new SendToLMFromSolutionExplorerCommand(package, commandService, sessionManager, workspace);
            }
        }

        private void OnBeforeQueryStatus(object sender, EventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (sender is OleMenuCommand menuCommand)
            {
                bool isBusy = _sessionManager?.IsSessionRunning ?? false;
                menuCommand.Enabled = !isBusy;

                if (menuCommand.CommandID.ID == CommandIdItem || menuCommand.CommandID.ID == CommandIdFolder)
                {
                    menuCommand.Visible = IsSelectionMatchCommand(menuCommand.CommandID.ID);
                }
                else
                {
                    menuCommand.Visible = true;
                }
            }
        }

        private static bool IsSelectionMatchCommand(int commandId)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var dte = Package.GetGlobalService(typeof(DTE)) as DTE2;
            if (!(dte?.ToolWindows?.SolutionExplorer?.SelectedItems is object[] rawItems) || rawItems.Length == 0)
                return false;

            var items = rawItems.Cast<UIHierarchyItem>().ToArray();

            bool hasFile = false;
            bool hasFolder = false;

            foreach (var item in items)
            {
                switch (item.Object)
                {
                    case ProjectItem pi:
                        bool isFolder = pi.FileCount == 0 || (pi.ProjectItems?.Count > 0);
                        if (isFolder)
                            hasFolder = true;
                        else
                            hasFile = true;
                        break;

                    case Project proj when string.Equals(proj.Kind, SolutionFolderKind, StringComparison.OrdinalIgnoreCase):
                        hasFolder = true;
                        break;

                    default:
                        hasFile = true;
                        break;
                }
            }

            return commandId == CommandIdItem
                ? hasFile && !hasFolder   // only files, no folders
                : hasFolder;              // at least one folder
        }

        private void Execute(object sender, EventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var menuCommand = (OleMenuCommand)sender;
            int commandId = menuCommand.CommandID.ID;

            var dte = Package.GetGlobalService(typeof(DTE)) as DTE2;
            if (!(dte?.ToolWindows?.SolutionExplorer?.SelectedItems is object[] rawItems) || rawItems.Length == 0)
            {
                InternalLogger.Warn("SendToLMFromSE: no items selected in Solution Explorer.");
                return;
            }

            var uiItems = rawItems.Cast<UIHierarchyItem>().ToArray();
            var entries = CollectEntries(uiItems, commandId);

            if (entries.Count == 0)
            {
                InternalLogger.Warn("SendToLMFromSE: no file entries collected.");
                return;
            }

            string markdown = BuildMultiFileMarkdown(entries);

            if (string.IsNullOrWhiteSpace(markdown))
                return;

            _ = _package.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    await ChatInjectionService.Instance.InjectPromptAsync(markdown);
                }
                catch (Exception ex)
                {
                    InternalLogger.Error("SendToLMFromSE: injection failed", ex);
                }
            });
        }

        internal class FileEntry
        {
            public string Path { get; set; }
            public string Content { get; set; }
            public bool IsTruncated { get; set; }
            public bool IsTree { get; set; }
            public string TreeText { get; set; }
        }

        private List<FileEntry> CollectEntries(UIHierarchyItem[] items, int commandId)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var result = new List<FileEntry>();
            int totalBytes = 0;
            string rootDirectory = _workspace?.Current.RootDirectory;

            foreach (var item in items)
            {
                if (result.Count >= MaxFilesWithContent)
                    break;

                switch (item.Object)
                {
                    case ProjectItem pi:
                        bool isFolder = pi.FileCount == 0 || (pi.ProjectItems?.Count > 0);
                        if (commandId == CommandIdFolder && isFolder)
                            CollectFromProjectItem(pi, rootDirectory, result, ref totalBytes);
                        else if (commandId == CommandIdItem && !isFolder)
                            CollectFromProjectItem(pi, rootDirectory, result, ref totalBytes);
                        break;

                    case Project proj:
                        bool isSolutionFolder = string.Equals(proj.Kind, SolutionFolderKind, StringComparison.OrdinalIgnoreCase);
                        if (commandId == CommandIdFolder && isSolutionFolder)
                            CollectFromSolutionFolder(proj, rootDirectory, result, ref totalBytes);
                        else if (commandId == CommandIdProject && !isSolutionFolder)
                            result.Add(BuildProjectTree(proj));
                        break;

                    case Solution solution:
                        if (commandId == CommandIdSolution)
                            result.Add(BuildSolutionTree(solution));
                        break;

                    default:
                        InternalLogger.Warn($"SendToLMFromSE: unexpected item type: {item.Object?.GetType().Name}");
                        break;
                }
            }

            return result;
        }

        private void CollectFromProjectItem(ProjectItem pi, string rootDirectory, List<FileEntry> result, ref int totalBytes)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                bool isFolder = pi.FileCount == 0 || (pi.ProjectItems?.Count > 0);

                if (isFolder)
                {
                    CollectFolderEntries(pi, rootDirectory, result, ref totalBytes);
                }
                else
                {
                    string fullPath = GetProjectItemFullPath(pi);
                    if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath))
                        return;

                    if (ShouldExclude(fullPath, rootDirectory))
                        return;

                    AddFileEntry(fullPath, result, ref totalBytes);
                }
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"SendToLMFromSE: failed to process ProjectItem '{pi.Name}'", ex);
            }
        }

        private void CollectFolderEntries(ProjectItem folderPi, string rootDirectory, List<FileEntry> result, ref int totalBytes)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var allFiles = new List<string>();
            CollectAllFilesRecursive(folderPi.ProjectItems, rootDirectory, allFiles);

            if (allFiles.Count <= MaxFolderFlatFiles)
            {
                foreach (string filePath in allFiles)
                {
                    if (result.Count >= MaxFilesWithContent)
                        break;

                    AddFileEntry(filePath, result, ref totalBytes);
                }
            }
            else
            {
                result.Add(BuildFolderTree(folderPi, rootDirectory));
            }
        }

        private void CollectFromSolutionFolder(Project solutionFolder, string rootDirectory, List<FileEntry> result, ref int totalBytes)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                foreach (var rawItem in solutionFolder.ProjectItems)
                {
                    if (result.Count >= MaxFilesWithContent)
                        break;

                    if (rawItem is ProjectItem pi)
                    {
                        CollectFromProjectItem(pi, rootDirectory, result, ref totalBytes);
                    }
                }
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"SendToLMFromSE: failed to process Solution Folder '{solutionFolder.Name}'", ex);
            }
        }

        private void CollectAllFilesRecursive(ProjectItems items, string rootDirectory, List<string> allFiles)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (items == null)
                return;

            foreach (ProjectItem child in items)
            {
                try
                {
                    bool isFolder = child.ProjectItems?.Count > 0;
                    if (isFolder)
                    {
                        CollectAllFilesRecursive(child.ProjectItems, rootDirectory, allFiles);
                    }
                    else
                    {
                        string fullPath = GetProjectItemFullPath(child);
                        if (!string.IsNullOrEmpty(fullPath) && File.Exists(fullPath) && !ShouldExclude(fullPath, rootDirectory))
                        {
                            allFiles.Add(fullPath);
                        }
                    }
                }
                catch
                {
                    // Skip items we can't read (e.g. disposed, virtual, or malformed)
                }
            }
        }

        private void AddFileEntry(string fullPath, List<FileEntry> result, ref int totalBytes)
        {
            try
            {
                long fileLength = new FileInfo(fullPath).Length;

                if (totalBytes + fileLength > MaxTotalContentBytes)
                {
                    result.Add(new FileEntry
                    {
                        Path = fullPath,
                        Content = null,
                        IsTruncated = true
                    });
                    return;
                }

                string content = File.ReadAllText(fullPath);
                result.Add(new FileEntry
                {
                    Path = fullPath,
                    Content = content,
                    IsTruncated = false
                });
                totalBytes += Encoding.UTF8.GetByteCount(content);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"SendToLMFromSE: failed to read file '{fullPath}'", ex);
                result.Add(new FileEntry
                {
                    Path = fullPath,
                    Content = null,
                    IsTruncated = true
                });
            }
        }

        private FileEntry BuildProjectTree(Project project)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var lines = new List<string> { $"// Project: {project.Name}" };
            AppendProjectItemsTree(project.ProjectItems, lines, 1, _workspace?.Current.RootDirectory);

            return new FileEntry
            {
                Path = project.FullName,
                IsTree = true,
                TreeText = string.Join("\n", lines)
            };
        }

        private FileEntry BuildSolutionTree(Solution solution)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            string solutionName = !string.IsNullOrEmpty(solution?.FullName)
                ? System.IO.Path.GetFileNameWithoutExtension(solution.FullName)
                : "Solution";

            var lines = new List<string> { $"// Solution: {solutionName}" };

            try
            {
                string rootDirectory = _workspace?.Current.RootDirectory;

                foreach (Project project in solution.Projects)
                {
                    if (project == null)
                        continue;

                    lines.Add($"  {project.Name}/");
                    AppendProjectItemsTree(project.ProjectItems, lines, 2, rootDirectory);
                }
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("SendToLMFromSE: failed to build solution tree", ex);
            }

            return new FileEntry
            {
                Path = solution.FullName,
                IsTree = true,
                TreeText = string.Join("\n", lines)
            };
        }

        private FileEntry BuildFolderTree(ProjectItem folderPi, string rootDirectory)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var lines = new List<string> { $"// Folder: {folderPi.Name}/" };
            AppendProjectItemsTree(folderPi.ProjectItems, lines, 1, rootDirectory);

            return new FileEntry
            {
                Path = GetProjectItemFullPath(folderPi),
                IsTree = true,
                TreeText = string.Join("\n", lines)
            };
        }

        private void AppendProjectItemsTree(ProjectItems items, List<string> lines, int indentLevel, string rootDirectory)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (items == null)
                return;

            string indent = new string(' ', indentLevel * 2);

            foreach (ProjectItem item in items)
            {
                try
                {
                    if (IsTreeItemExcluded(item, rootDirectory))
                        continue;

                    bool isFolder = item.ProjectItems?.Count > 0;
                    if (isFolder)
                    {
                        lines.Add($"{indent}{item.Name}/");
                        AppendProjectItemsTree(item.ProjectItems, lines, indentLevel + 1, rootDirectory);
                    }
                    else
                    {
                        lines.Add($"{indent}{item.Name}");
                    }
                }
                catch
                {
                    // Skip items we can't read (e.g. disposed, virtual, or malformed)
                }
            }
        }

        private bool IsTreeItemExcluded(ProjectItem item, string rootDirectory)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                bool isFolder = item.ProjectItems?.Count > 0;
                string fullPath = GetProjectItemFullPath(item);

                if (isFolder)
                {
                    // Skip the whole branch for generated / dependency directories.
                    if (SourceFileFilter.ExcludedDirectories.Contains(item.Name))
                        return true;
                    if (!string.IsNullOrEmpty(fullPath) && SourceFileFilter.ShouldExcludePath(fullPath, rootDirectory))
                        return true;
                }
                else
                {
                    // Skip binary / image / minified / junk files.
                    if (SourceFileFilter.IsExcludedFile(item.Name))
                        return true;
                    if (!string.IsNullOrEmpty(fullPath) && SourceFileFilter.ShouldExclude(fullPath, rootDirectory))
                        return true;
                }
            }
            catch
            {
                return false;
            }

            return false;
        }

        private string GetProjectItemFullPath(ProjectItem pi)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                if (pi.Properties != null)
                {
                    var prop = pi.Properties.Item("FullPath");
                    if (prop?.Value != null)
                        return prop.Value.ToString();
                }

                if (pi.FileCount > 0)
                {
                    return pi.FileNames[0];
                }
            }
            catch
            {
                // Occurs for solution folders or virtual items
            }

            return null;
        }

        internal static bool ShouldExclude(string path, string rootDirectory = null) => SourceFileFilter.ShouldExclude(path, rootDirectory);

        /// <summary>
        /// Builds a combined markdown string from all collected file entries.
        /// </summary>
        internal static string BuildMultiFileMarkdown(List<FileEntry> entries)
        {
            var parts = new List<string>();

            foreach (var entry in entries)
            {
                if (entry.IsTree)
                {
                    parts.Add(entry.TreeText);
                    continue;
                }

                if (entry.Content == null)
                {
                    parts.Add(MarkdownCodeBlockFormatter.BuildTruncatedFileFence(entry.Path));
                    continue;
                }

                string formatted = MarkdownCodeBlockFormatter.FormatFileAsMarkdown(entry.Content, entry.Path);
                if (!string.IsNullOrEmpty(formatted))
                    parts.Add(formatted);
            }

            return string.Join("\n\n", parts);
        }
    }
}
