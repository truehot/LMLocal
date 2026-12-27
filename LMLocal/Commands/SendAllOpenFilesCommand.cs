using System;
using System.Collections.Generic;
using System.ComponentModel.Design;
using EnvDTE;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.ChatSession;
using LMLocal.Core.Common;
using Microsoft.VisualStudio.Shell;
using Task = System.Threading.Tasks.Task;

namespace LMLocal.Commands
{
    /// <summary>
    /// Command handler for "Send All Open Files to LM Local" in the editor document tab context menu.
    /// </summary>
    internal sealed class SendAllOpenFilesCommand
    {
        public const int CommandId = 0x020C;
        public static readonly Guid CommandSet = new Guid("c29700c4-7786-468f-bf99-0ecb9d69343f");

        private readonly AsyncPackage _package;
        private readonly ISessionManager _sessionManager;
        private readonly IWorkspaceContext _workspace;

        private SendAllOpenFilesCommand(
            AsyncPackage package,
            OleMenuCommandService commandService,
            ISessionManager sessionManager,
            IWorkspaceContext workspace)
        {
            _package = package ?? throw new ArgumentNullException(nameof(package));
            _sessionManager = sessionManager;
            _workspace = workspace;

            var menuCommandID = new CommandID(CommandSet, CommandId);

            var menuItem = new OleMenuCommand(Execute, menuCommandID);
            menuItem.BeforeQueryStatus += OnBeforeQueryStatus;

            commandService.AddCommand(menuItem);
        }

        public static async Task InitializeAsync(AsyncPackage package, ISessionManager sessionManager, IWorkspaceContext workspace)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(package.DisposalToken);

            if (await package.GetServiceAsync(typeof(IMenuCommandService)) is OleMenuCommandService commandService)
            {
                new SendAllOpenFilesCommand(package, commandService, sessionManager, workspace);
            }
        }

        private void OnBeforeQueryStatus(object sender, EventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (sender is OleMenuCommand menuCommand)
            {
                bool isBusy = _sessionManager?.IsSessionRunning ?? false;
                menuCommand.Visible = true;
                menuCommand.Enabled = !isBusy && HasOpenDocuments();
            }
        }

        /// <summary>
        /// True when at least one open document has a path and is not filtered out as junk.
        /// </summary>
        private bool HasOpenDocuments()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return CollectOpenDocuments(_workspace?.Current.RootDirectory, out _).Count > 0;
        }

        /// <summary>
        /// Single source of truth for "All Open Files": every open document that has a path and is not junk.
        /// </summary>
        private static List<OpenDocumentsPromptBuilder.DocumentItem> CollectOpenDocuments(string rootDirectory, out int skippedCount)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            skippedCount = 0;
            var items = new List<OpenDocumentsPromptBuilder.DocumentItem>();

            try
            {
                var dte = Package.GetGlobalService(typeof(DTE)) as DTE;
                if (dte?.Documents == null)
                    return items;

                foreach (Document document in dte.Documents)
                {
                    if (document == null)
                        continue;

                    string filePath;
                    try
                    {
                        filePath = document.FullName;
                    }
                    catch (Exception ex)
                    {
                        InternalLogger.Warn("SendAllOpenFiles: cannot read document path", ex);
                        continue;
                    }

                    if (string.IsNullOrEmpty(filePath) || SourceFileFilter.ShouldExclude(filePath, rootDirectory))
                    {
                        skippedCount++;
                        continue;
                    }

                    Document openDocument = document;
                    items.Add(new OpenDocumentsPromptBuilder.DocumentItem(
                        filePath,
                        () => CodeCommandHelper.ReadDocumentContent(openDocument)));
                }
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("SendAllOpenFiles: failed to enumerate open documents", ex);
            }

            return items;
        }

        private void Execute(object sender, EventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            string rootDirectory = _workspace?.Current.RootDirectory;
            List<OpenDocumentsPromptBuilder.DocumentItem> items = CollectOpenDocuments(rootDirectory, out int skipped);

            InternalLogger.Info($"SendAllOpenFiles: {items.Count} open document(s) collected, {skipped} skipped.");

            string markdownText = OpenDocumentsPromptBuilder.Build(items, rootDirectory);

            if (string.IsNullOrWhiteSpace(markdownText))
            {
                InternalLogger.Warn("SendAllOpenFiles: no content to inject — aborting.");
                return;
            }

            _ = _package.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    await ChatInjectionService.Instance.InjectPromptAsync(markdownText);
                }
                catch (Exception ex)
                {
                    InternalLogger.Error("SendAllOpenFiles: injection failed", ex);
                }
            });
        }
    }
}
