using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Chat;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using Microsoft.VisualStudio.Shell;
using Newtonsoft.Json;

namespace LMLocal.Infrastructure.WebView.Controllers
{
    /// <summary>
    /// Bridge controller for host-level operations: clipboard access, window focus and the debugger stop banner.
    /// </summary>
    public interface IWebViewHostController
    {
        /// <summary>Copies the given text to the clipboard.</summary>
        Task<bool> CopyToClipboardAsync(string text);

        /// <summary>Restores OS-level focus to the WebView2 host, then puts the caret in the user input textarea.</summary>
        Task FocusAsync();

        /// <summary>
        /// Configures the delegate that restores focus to the WebView2 host control.
        /// </summary>
        void ConfigureFocus(Func<Task> focusAction);

        /// <summary>
        /// Collects the context of the current debugger stop, builds the prompt and sends it to the chat.
        /// </summary>
        Task<bool> ExplainDebugStopAsync();

        /// <summary>Project instructions of the current chat as JSON, or "null" when there is no file.</summary>
        Task<string> GetProjectInstructionsInfoAsync();

        /// <summary>Skills found for the open solution as JSON, or "null" when they cannot be read.</summary>
        Task<string> GetSkillsInfoAsync();
    }

    [ComVisible(true)]
    public class WebViewHostController : IWebViewHostController
    {
        private readonly IDebuggerContextService _debuggerContextService;
        private readonly IVsDependencies _vsDependencies;
        private readonly IPathResolver _pathResolver;
        private readonly Func<IChatInjectionService> _chatInjection;
        private readonly IChatHistoryManager _chatHistoryManager;
        private readonly IProjectInstructionsProvider _projectInstructionsProvider;
        private readonly ISkillCatalog _skillCatalog;

        private Func<Task> _focusAction;

        internal WebViewHostController(
            IDebuggerContextService debuggerContextService,
            IVsDependencies vsDependencies,
            IPathResolver pathResolver,
            Func<IChatInjectionService> chatInjection,
            IChatHistoryManager chatHistoryManager,
            IProjectInstructionsProvider projectInstructionsProvider,
            ISkillCatalog skillCatalog)
        {
            _debuggerContextService = debuggerContextService ?? throw new ArgumentNullException(nameof(debuggerContextService));
            _vsDependencies = vsDependencies ?? throw new ArgumentNullException(nameof(vsDependencies));
            _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
            _chatInjection = chatInjection ?? throw new ArgumentNullException(nameof(chatInjection));
            _chatHistoryManager = chatHistoryManager ?? throw new ArgumentNullException(nameof(chatHistoryManager));
            _projectInstructionsProvider = projectInstructionsProvider ?? throw new ArgumentNullException(nameof(projectInstructionsProvider));
            _skillCatalog = skillCatalog ?? throw new ArgumentNullException(nameof(skillCatalog));
        }

        /// <summary>
        /// Configures the delegate that restores focus to the WebView2 host control.
        /// </summary>
        public void ConfigureFocus(Func<Task> focusAction)
        {
            _focusAction = focusAction ?? throw new ArgumentNullException(nameof(focusAction));
        }

        /// <summary>
        /// Copies the specified text to the clipboard.
        /// </summary>
        public async Task<bool> CopyToClipboardAsync(string text)
        {
            try
            {
                if (string.IsNullOrEmpty(text)) return false;
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                System.Windows.Clipboard.SetText(text);
                return true;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("CopyToClipboardAsync failed", ex);
                return false;
            }
        }

        /// <summary>
        /// Restores focus to the WebView2 host and the user input textarea.
        /// </summary>
        public async Task FocusAsync()
        {
            if (_focusAction == null)
            {
                InternalLogger.Warn("WebViewHostController: FocusAsync called but no focus action is configured.");
                return;
            }

            try
            {
                await _focusAction().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                InternalLogger.Error("FocusAsync failed", ex);
            }
        }

        /// <summary>
        /// Reads the full stop context now, because none of it survives leaving Break Mode, and sends it.
        /// </summary>
        public async Task<bool> ExplainDebugStopAsync()
        {
            try
            {
                DebugStopContext context = await _debuggerContextService.CollectContextAsync();

                if (context?.Info == null)
                {
                    InternalLogger.Info("ExplainDebugStop: nothing was collected — Visual Studio already left Break Mode.");
                    return false;
                }

                string prompt = DebugStopPromptBuilder.Build(context, CreatePathConverter());
                if (string.IsNullOrWhiteSpace(prompt))
                {
                    InternalLogger.Warn("ExplainDebugStop: the prompt is empty — nothing to send.");
                    return false;
                }

                await _chatInjection().InjectAndAutoSendAsync(prompt);
                return true;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("ExplainDebugStopAsync failed", ex);
                return false;
            }
        }

        /// <summary>
        /// The prompt shows paths relative to the solution, the same way the code commands do.
        /// </summary>
        private Func<string, string> CreatePathConverter()
        {
            string solutionDirectory = null;

            try
            {
                solutionDirectory = _vsDependencies.GetSolutionDirectory();
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"ExplainDebugStop: cannot read the solution directory: {ex.Message}");
            }

            return fullPath => ToRelativePath(fullPath, solutionDirectory);
        }

        /// <summary>
        /// A path outside the solution — or an unknown solution directory — stays absolute.
        /// </summary>
        private string ToRelativePath(string fullPath, string solutionDirectory)
        {
            if (string.IsNullOrEmpty(fullPath) || string.IsNullOrEmpty(solutionDirectory))
                return fullPath;

            if (_pathResolver.TryGetRelativePath(fullPath, solutionDirectory, out string relative)
                && !string.IsNullOrWhiteSpace(relative))
            {
                return relative;
            }

            return fullPath;
        }

        /// <summary>Project instructions of the current chat as JSON, or "null" when there is no file.</summary>
        public Task<string> GetProjectInstructionsInfoAsync()
        {
            return Task.Run(() =>
            {
                try
                {
                    ProjectInstructions instructions = _chatHistoryManager.GetProjectInstructionsInfo(_projectInstructionsProvider);

                    if (instructions == null)
                        return "null";

                    return new ProjectInstructionsInfo
                    {
                        FileName = instructions.FileName,
                        Size = instructions.OriginalLength,
                        Used = instructions.HasText ? instructions.Text.Length : 0,
                        Truncated = instructions.Truncated,
                        Error = instructions.Error
                    }.ToJson();
                }
                catch (Exception ex)
                {
                    InternalLogger.Error("GetProjectInstructionsInfoAsync failed", ex);
                    return "null";
                }
            });
        }

        /// <summary>Skills found for the open solution as JSON, for the "/" list and the status bar tip; the folders are rescanned first.</summary>
        public Task<string> GetSkillsInfoAsync()
        {
            return Task.Run(() =>
            {
                try
                {
                    _skillCatalog.Refresh();

                    SkillsInfo info = _skillCatalog.GetSkills();

                    return new SkillsInfoResponse
                    {
                        Mode = info.Mode,
                        Skills = info.Skills.Select(skill => new SkillInfoResponse
                        {
                            Name = skill.Name,
                            Description = skill.Description,
                            Folder = skill.Folder,
                            Size = skill.Size,
                            Large = skill.Large
                        }).ToList(),
                        Skipped = info.Skipped.Select(skipped => new SkippedSkillResponse
                        {
                            Name = skipped.Name,
                            Folder = skipped.Folder,
                            Reason = skipped.Reason
                        }).ToList()
                    }.ToJson();
                }
                catch (Exception ex)
                {
                    InternalLogger.Error("GetSkillsInfoAsync failed", ex);
                    return "null";
                }
            });
        }
    }

    /// <summary>JSON of the skills tip line and of the "/" list; explicit names because the default serializer emits PascalCase.</summary>
    internal sealed class SkillsInfoResponse
    {
        [JsonProperty("mode")]
        public string Mode { get; set; }

        [JsonProperty("skills")]
        public List<SkillInfoResponse> Skills { get; set; } = new List<SkillInfoResponse>();

        [JsonProperty("skipped")]
        public List<SkippedSkillResponse> Skipped { get; set; } = new List<SkippedSkillResponse>();
    }

    /// <summary>One skill of the "/" list.</summary>
    internal sealed class SkillInfoResponse
    {
        [JsonProperty("name")]
        public string Name { get; set; }

        [JsonProperty("description", NullValueHandling = NullValueHandling.Ignore)]
        public string Description { get; set; }

        [JsonProperty("folder")]
        public string Folder { get; set; }

        [JsonProperty("size")]
        public int Size { get; set; }

        [JsonProperty("large")]
        public bool Large { get; set; }
    }

    /// <summary>A folder that looks like a skill but cannot be used.</summary>
    internal sealed class SkippedSkillResponse
    {
        [JsonProperty("name", NullValueHandling = NullValueHandling.Ignore)]
        public string Name { get; set; }

        [JsonProperty("folder")]
        public string Folder { get; set; }

        [JsonProperty("reason")]
        public string Reason { get; set; }
    }

    /// <summary>JSON of the project instructions tip line; explicit names because the default serializer emits PascalCase.</summary>
    internal sealed class ProjectInstructionsInfo
    {
        [JsonProperty("fileName")]
        public string FileName { get; set; }

        /// <summary>Characters of the whole file.</summary>
        [JsonProperty("size")]
        public int Size { get; set; }

        /// <summary>Characters of the file that go into the prompt.</summary>
        [JsonProperty("used")]
        public int Used { get; set; }

        [JsonProperty("truncated")]
        public bool Truncated { get; set; }

        [JsonProperty("error", NullValueHandling = NullValueHandling.Ignore)]
        public string Error { get; set; }
    }
}
