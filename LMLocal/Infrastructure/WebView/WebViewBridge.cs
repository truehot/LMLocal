using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Chat;
using LMLocal.Application.ChatSession;
using LMLocal.Application.ChatSession.Messages;
using LMLocal.Application.Skills;
using LMLocal.Application.Tool;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot;
using LMLocal.Infrastructure.VisualStudio;
using LMLocal.Infrastructure.WebView.Messaging;
using LMLocal.Infrastructure.WebView.Models;
using LMLocal.Models;
using Microsoft.VisualStudio.Shell;
using Newtonsoft.Json;

namespace LMLocal.Infrastructure.WebView
{
    /// <summary>
    /// Bridge class for communication between WebView2 and backend logic.
    /// </summary>
    public interface IWebViewBridge
    {
        /// <summary>Executes a prompt request and streams the response to WebView2.</summary>
        Task ExecutePromptAsync(string requestJson);

        /// <summary>Resets the chat history using the specified action.</summary>
        Task<bool> ResetHistoryWithActionAsync(string action);

        /// <summary>True when the chat on screen stays when a solution is opened: it belongs to the open solution, was kept from another solution, or is not on disk.</summary>
        Task<bool> KeepsChatInOpenSolutionAsync();

        /// <summary>Summarizes and compacts the current chat history via the given model and returns the outcome with the tokens and the time of the summary as JSON.</summary>
        Task<string> SummarizeAndCompactAsync(string modelId);

        /// <summary>Stops the current text generation process and active tools.</summary>
        Task StopExecutionAsync();

        /// <summary>Answers the approval card of a tool call that is waiting for the user's decision.</summary>
        Task<bool> ResolveToolApprovalAsync(string callId, string decision);

        /// <summary>Loads the snapshot of changed files.</summary>
        Task<bool> GetSnapshotAsync();

        /// <summary>Discards (rolls back) all accepted file changes.</summary>
        Task<bool> DiscardChangesAsync();

        /// <summary>Accepts (commits) all file changes.</summary>
        Task<bool> AcceptChangesAsync();

        /// <summary>Opens a single changed file for review: a compare tab or the review window, per the Review setting.</summary>
        Task<bool> ReviewFileAsync(string filePath);

        /// <summary>Opens all changed files for review: a compare tab per file or the review window, per the Review setting.</summary>
        Task<bool> ReviewAllFilesAsync(string filePathsJson);

        /// <summary>Opens all changed files from the JSON list in the editor.</summary>
        Task<bool> OpenAllFilesAsync(string filePathsJson);

        /// <summary>Discards (rolls back) a single changed file.</summary>
        Task<bool> DiscardFileAsync(string filePath);

        /// <summary>Accepts (commits) a single changed file.</summary>
        Task<bool> AcceptFileAsync(string filePath);
    }


    [ComVisible(true)]
    public class WebViewBridge : IWebViewBridge
    {
        private readonly IWebViewScriptExecutor _scriptExecutor;
        private readonly IGetActiveDocument _activeDocumentTool;
        private readonly ISessionManager _sessionManager;
        private readonly IChatHistoryService _chatHistoryService;
        private readonly ISnapshotManager _snapshotManager;
        private readonly IVsDependencies _vsDependencies;
        private readonly ISettingsManager _settingsManager;
        private readonly Func<IReviewWindowService> _reviewWindow;
        private readonly IToolApprovalService _approvalService;
        private readonly ISkillPromptExpander _skillPromptExpander;

        internal WebViewBridge(
            IWebViewScriptExecutor scriptExecutor,
            IGetActiveDocument activeDocumentTool,
            ISessionManager sessionManager,
            IChatHistoryService chatHistoryService,
            ISnapshotManager snapshotManager,
            IVsDependencies vsDependencies,
            ISettingsManager settingsManager,
            Func<IReviewWindowService> reviewWindow,
            IToolApprovalService approvalService,
            ISkillPromptExpander skillPromptExpander)
        {
            _skillPromptExpander = skillPromptExpander ?? throw new ArgumentNullException(nameof(skillPromptExpander));
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _reviewWindow = reviewWindow ?? throw new ArgumentNullException(nameof(reviewWindow));
            _approvalService = approvalService ?? throw new ArgumentNullException(nameof(approvalService));
            _scriptExecutor = scriptExecutor ?? throw new ArgumentNullException(nameof(scriptExecutor));
            _activeDocumentTool = activeDocumentTool ?? throw new ArgumentNullException(nameof(activeDocumentTool));
            _sessionManager = sessionManager ?? throw new ArgumentNullException(nameof(sessionManager));
            _chatHistoryService = chatHistoryService ?? throw new ArgumentNullException(nameof(chatHistoryService));
            _snapshotManager = snapshotManager ?? throw new ArgumentNullException(nameof(snapshotManager));
            _vsDependencies = vsDependencies ?? throw new ArgumentNullException(nameof(vsDependencies));
            _snapshotManager.SnapshotChangedAsync += OnSnapshotChangedAsync;
            _vsDependencies.SolutionOpened += OnSolutionChanged;
            _vsDependencies.SolutionClosed += OnSolutionChanged;
            _vsDependencies.SolutionChanged += OnSolutionOpenedOrClosed;
        }

        /// <summary>
        /// Executes the provided prompt against LM Studio and streams the response to WebView2.
        /// </summary>
        public async Task ExecutePromptAsync(string requestJson)
        {
            if (string.IsNullOrWhiteSpace(requestJson))
            {
                InternalLogger.Error("ExecutePromptAsync: requestJson is null or empty");
                return;
            }

            ExecutePromptRequest request = requestJson.FromJson<ExecutePromptRequest>();
            if (request == null)
            {
                InternalLogger.Error("ExecutePromptAsync: deserialized request is null");
                return;
            }

            try
            {
                const int MaxServerImages = 3;
                const long MaxServerImageBase64Chars = 6L * 1024 * 1024; // ~4 MB file

                bool hasImages = request.Images != null && request.Images.Count > 0;
                if (hasImages &&
                    (request.Images.Count > MaxServerImages ||
                     request.Images.Any(i => string.IsNullOrWhiteSpace(i)
                         || i.Length > MaxServerImageBase64Chars
                         || !i.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))))
                {
                    InternalLogger.Warn("ExecutePromptAsync: invalid image payload rejected");
                    return;
                }

                var context = new GenerateStreamContext
                {
                    Prompt = request.Prompt,
                    ActiveDocumentContent = request.IncludeContent ? await GetIncludedContentAsync() : null,
                    AdditionalPrompt = request.AdditionalPrompt,
                    ModelId = request.ModelId,
                    Temperature = request.Temperature,
                    Images = request.Images,
                    ReplaceLast = request.ReplaceLast,
                    ReplaceLastPrompt = request.ReplaceLastPrompt
                };

                _skillPromptExpander.Expand(context);

                async Task OnMessageAsync(SessionMessage message)
                {
                    await _scriptExecutor.PostMessageAsJsonAsync(WebView2SessionMessageMapper.ToWebView2(message)).ConfigureAwait(false);
                }

                if (!await _sessionManager.TryStartSessionAsync(
                    context,
                    OnMessageAsync,
                    cancellationToken: CancellationToken.None).ConfigureAwait(false))
                {
                    InternalLogger.Info("ExecutePromptAsync: Session already running");
                }
            }
            catch (Exception ex)
            {
                InternalLogger.Error("ExecutePromptAsync failed", ex);
            }
        }

        /// <summary>
        /// Reads the active document and formats it as a Markdown fenced code block.
        /// </summary>
        private async Task<string> GetIncludedContentAsync()
        {
            var doc = await _activeDocumentTool.GetActiveDocumentInfoAsync();
            if (doc?.Success != true || string.IsNullOrWhiteSpace(doc.Content))
                return null;

            return MarkdownCodeBlockFormatter.FormatFileAsMarkdown(doc.Content, doc.FilePath);
        }


        /// <summary>
        /// Resets the chat history with the specified action.
        /// </summary>
        public Task<bool> ResetHistoryWithActionAsync(string action)
        {
            return _chatHistoryService.ResetHistoryAsync(action);
        }

        /// <summary>
        /// True when the chat on screen stays when a solution is opened: it belongs to the open solution, was kept from another solution, or is not on disk.
        /// </summary>
        public Task<bool> KeepsChatInOpenSolutionAsync()
        {
            return Task.FromResult(_chatHistoryService.KeepsChatInOpenSolution());
        }

        /// <summary>
        /// Summarizes the current chat history via LLM, then replaces it with a compact user instruction + summary assistant pair; returns the outcome with the tokens and the time of the summary as JSON.
        /// </summary>
        public async Task<string> SummarizeAndCompactAsync(string modelId)
        {
            SummarizeOutcome outcome = await _chatHistoryService.SummarizeAndCompactAsync(modelId).ConfigureAwait(false);
            bool success = outcome?.Success == true;

            return new SummarizeResponse
            {
                Success = success,
                TotalTokens = success ? outcome.Usage?.TotalTokens : null,
                ReasoningTokens = success ? outcome.Usage?.ReasoningTokens : null,
                CachedTokens = success ? outcome.Usage?.CachedTokens : null,
                DurationMs = success ? outcome.DurationMs : 0
            }.ToJson();
        }

        /// <summary>
        /// Stops the current text generation process and active tools, and cancels a running manual summarization.
        /// </summary>
        public Task StopExecutionAsync()
        {
            InternalLogger.Info("StopExecutionAsync called");
            _sessionManager.TryStopSession();
            _chatHistoryService.CancelSummarize();
            return Task.CompletedTask;
        }

        /// <summary>
        /// Answers the approval card of a tool call: <paramref name="decision"/> is "once", "session", "always" or
        /// "deny"; false when it is something else or the call is no longer waiting.
        /// </summary>
        public Task<bool> ResolveToolApprovalAsync(string callId, string decision)
        {
            if (!TryParseApprovalDecision(decision, out ToolApprovalDecision parsed))
                return Task.FromResult(false);

            return Task.FromResult(_approvalService.Resolve(callId, parsed));
        }

        private static bool TryParseApprovalDecision(string decision, out ToolApprovalDecision result)
        {
            switch ((decision ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "once":
                    result = ToolApprovalDecision.Once;
                    return true;
                case "session":
                    result = ToolApprovalDecision.Session;
                    return true;
                case "always":
                    result = ToolApprovalDecision.Always;
                    return true;
                case "deny":
                    result = ToolApprovalDecision.Deny;
                    return true;
                default:
                    result = default;
                    return false;
            }
        }

        /// <summary>
        /// Loads the snapshot of changed files.
        /// </summary>
        public async Task<bool> GetSnapshotAsync()
        {
            try
            {
                await _snapshotManager.LoadSnapshotAsync().ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("GetSnapshotAsync failed", ex);
                return false;
            }
        }

        /// <summary>
        /// Discards (rolls back) all accepted file changes.
        /// </summary>
        public async Task<bool> DiscardChangesAsync()
        {
            try
            {
                await _snapshotManager.RollbackAllAsync().ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("DiscardChangesAsync failed", ex);
                return false;
            }
        }

        /// <summary>
        /// Accepts (commits) all file changes.
        /// </summary>
        public async Task<bool> AcceptChangesAsync()
        {
            try
            {
                await _snapshotManager.CommitAllAsync().ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("AcceptChangesAsync failed", ex);
                return false;
            }
        }

        /// <summary>
        /// Opens a single changed file for review: a compare tab, or the combined review window with only this file,
        /// depending on <see cref="AppSettings.ReviewMode"/>.
        /// </summary>
        public async Task<bool> ReviewFileAsync(string filePath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(filePath))
                    return false;

                var mode = ReviewModes.Normalize(_settingsManager.Current?.ReviewMode);
                if (mode != ReviewModes.Separate)
                {
                    await _reviewWindow().ShowAsync(mode == ReviewModes.CombinedChanges, filePath).ConfigureAwait(false);
                    return true;
                }

                var leftPath = await _snapshotManager.GetSnapshotFilePathAsync(filePath).ConfigureAwait(false);
                var rightPath = _snapshotManager.GetCurrentFilePath(filePath);
                var tmpDirectory = _snapshotManager.GetTmpDirectoryPath();

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                await DiffViewer.ShowDiffAsync(leftPath, rightPath, tmpDirectory).ConfigureAwait(false);

                return true;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("ReviewFileDiffAsync failed", ex);
                return false;
            }
        }

        /// <summary>
        /// Opens all changed files for review: a compare tab per file from the JSON list, or the combined review window
        /// with every pending change, depending on <see cref="AppSettings.ReviewMode"/>.
        /// </summary>
        public async Task<bool> ReviewAllFilesAsync(string filePathsJson)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(filePathsJson))
                    return false;

                var filePaths = JsonConvert.DeserializeObject<string[]>(filePathsJson);
                if (filePaths == null || filePaths.Length == 0)
                    return false;

                var mode = ReviewModes.Normalize(_settingsManager.Current?.ReviewMode);
                if (mode != ReviewModes.Separate)
                {
                    await _reviewWindow().ShowAsync(mode == ReviewModes.CombinedChanges, null).ConfigureAwait(false);
                    return true;
                }

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                var tmpDirectory = _snapshotManager.GetTmpDirectoryPath();

                foreach (var relativePath in filePaths)
                {
                    if (string.IsNullOrWhiteSpace(relativePath))
                        continue;

                    var leftPath = await _snapshotManager.GetSnapshotFilePathAsync(relativePath).ConfigureAwait(false);
                    var rightPath = _snapshotManager.GetCurrentFilePath(relativePath);

                    await DiffViewer.ShowDiffAsync(leftPath, rightPath, tmpDirectory).ConfigureAwait(false);
                }

                return true;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("ReviewAllFilesAsync failed", ex);
                return false;
            }
        }

        /// <summary>
        /// Opens all changed files from the JSON list in the editor.
        /// </summary>
        public async Task<bool> OpenAllFilesAsync(string filePathsJson)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(filePathsJson))
                    return false;

                var filePaths = JsonConvert.DeserializeObject<string[]>(filePathsJson);
                if (filePaths == null || filePaths.Length == 0)
                    return false;

                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

                foreach (var relativePath in filePaths)
                {
                    if (string.IsNullOrWhiteSpace(relativePath))
                        continue;

                    var absolutePath = _snapshotManager.GetCurrentFilePath(relativePath);
                    if (absolutePath == null)
                        continue;

                    await FileViewer.OpenFileAsync(absolutePath).ConfigureAwait(false);
                }

                return true;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("OpenAllFilesAsync failed", ex);
                return false;
            }
        }

        /// <summary>
        /// Discards (rolls back) a single changed file.
        /// </summary>
        public async Task<bool> DiscardFileAsync(string filePath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(filePath))
                    return false;

                await _snapshotManager.RollbackFilesAsync(new[] { filePath }).ConfigureAwait(false);

                return true;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("DiscardFileAsync failed", ex);
                return false;
            }
        }

        /// <summary>
        /// Accepts (commits) a single changed file.
        /// </summary>
        public async Task<bool> AcceptFileAsync(string filePath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(filePath))
                    return false;

                await _snapshotManager.CommitFilesAsync(new[] { filePath }).ConfigureAwait(false);

                return true;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("AcceptFileAsync failed", ex);
                return false;
            }
        }

        private async Task OnSnapshotChangedAsync(IReadOnlyList<SnapshotFileChange> changedFiles)
        {
            var message = new WebView2SnapshotMessage
            {
                ChangedFiles = changedFiles.ToList(),
            };
            await _scriptExecutor.PostMessageAsJsonAsync(message).ConfigureAwait(false);
        }

        /// <summary>Tells the page a solution was opened or closed: the running answer stops, and an opened solution may replace the chat with its last conversation.</summary>
        private void OnSolutionOpenedOrClosed(bool opened)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await _scriptExecutor
                        .PostMessageAsJsonAsync(new WebView2SolutionChangedMessage { Opened = opened })
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    InternalLogger.Warn("WebViewBridge: cannot announce the solution change", ex);
                }
            });
        }

        /// <summary>Tells the page the solution changed, so it re-reads the project instructions info.</summary>
        private void OnSolutionChanged()
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await _scriptExecutor
                        .PostMessageAsJsonAsync(new WebView2ScriptMessage { Type = WebView2MessageType.ProjectInstructionsChanged })
                        .ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    InternalLogger.Warn("WebViewBridge: cannot announce the project instructions of the solution", ex);
                }
            });
        }
    }
}
