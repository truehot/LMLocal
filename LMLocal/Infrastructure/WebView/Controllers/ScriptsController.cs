using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.ModelsList;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi.Responses;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;
using LMLocal.Infrastructure.Tooling.Scripts;
using Newtonsoft.Json;

namespace LMLocal.Infrastructure.WebView.Controllers
{
    /// <summary>Bridge of the C# Scripts dialog: <c>scripts.json</c>, the saved scripts folder and the sandbox status.</summary>
    public interface IScriptsController
    {
        Task<string> GetScriptsConfigAsync();
        Task<string> UpdateScriptsConfigAsync(string payloadJson);

        /// <summary>Opens the folder picker; answers with the chosen path or a cancellation, and saves nothing.</summary>
        Task<string> BrowseScriptFolderAsync(string currentPath);

        /// <summary>Lists the scripts of the folder chosen in the dialog, or of the saved one when no folder is passed; reads only and runs nothing.</summary>
        Task<string> ListScriptsAsync(string configuredFolder = null);

        Task<string> CheckSandboxAsync();
        Task<string> ResetSandboxAsync();

        /// <summary>Lists the models of the connection typed in the dialog: no chat fallback and no headers of another profile.</summary>
        Task<string> ListModelsAsync(string json);
    }

    [System.Runtime.InteropServices.ComVisible(true)]
    public class ScriptsController : IScriptsController
    {
        private readonly IScriptsConfigManager _config;
        private readonly IScriptSandbox _sandbox;
        private readonly IWorkspaceContext _workspace;
        private readonly IFolderPicker _folderPicker;
        private readonly IModelsListService _modelsListService;
        private readonly TimeSpan _modelListTimeout;
        private static readonly TimeSpan DefaultModelListTimeout = TimeSpan.FromSeconds(30);
        private const string StateOff = "off";
        private const string StateSolutionRequired = "solution-required";
        private const string StateMissing = "missing";
        private const string StateEmpty = "empty";
        private const string StateOk = "ok";
        private const string StateError = "error";

        internal ScriptsController(IScriptsConfigManager config, IScriptSandbox sandbox, IWorkspaceContext workspace, IFolderPicker folderPicker, IModelsListService modelsListService, TimeSpan? modelListTimeout = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _sandbox = sandbox ?? throw new ArgumentNullException(nameof(sandbox));
            _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
            _folderPicker = folderPicker ?? throw new ArgumentNullException(nameof(folderPicker));
            _modelsListService = modelsListService ?? throw new ArgumentNullException(nameof(modelsListService));
            _modelListTimeout = modelListTimeout ?? DefaultModelListTimeout;
        }

        public async Task<string> GetScriptsConfigAsync()
        {
            try
            {
                ScriptsConfigFile config = await _config.GetAsync().ConfigureAwait(false);
                return JsonConvert.SerializeObject(ToDialog(config));
            }
            catch (Exception ex)
            {
                InternalLogger.Error("GetScriptsConfigAsync failed", ex);
                return JsonConvert.SerializeObject(new DialogResult { Error = ex.Message, Sandbox = DescribeSandbox() });
            }
        }

        /// <summary>Saves the dialog; turning scripts on checks the sandbox right away, so the dialog shows whether they can run. A chosen folder is created when it does not exist yet.</summary>
        public async Task<string> UpdateScriptsConfigAsync(string payloadJson)
        {
            try
            {
                DialogState state = JsonConvert.DeserializeObject<DialogState>(payloadJson ?? "{}") ?? new DialogState();
                ScriptsConfigFile previous = await _config.GetAsync().ConfigureAwait(false);

                string parseError = ParseReadFolders(state.ReadFolders, out List<ScriptsReadFolder> folders, previous.ReadFolders);
                if (parseError != null)
                    return JsonConvert.SerializeObject(new DialogResult { Error = parseError, Sandbox = DescribeSandbox() });

                string modelError = ValidateModel(state.EnableModelCalls, state.Model);
                if (modelError != null)
                    return JsonConvert.SerializeObject(new DialogResult { Error = modelError, Sandbox = DescribeSandbox() });

                var config = new ScriptsConfigFile
                {
                    EnableScripts = state.EnableScripts,
                    ApprovalMode = state.ApprovalMode,
                    ScriptFolder = state.ScriptFolder,
                    ReadFolders = folders,
                    TimeoutSeconds = state.TimeoutSeconds,
                    MemoryLimitMb = state.MemoryLimitMb,
                    EnableModelCalls = state.EnableModelCalls,
                    Model = ToModelConfig(state.Model),
                    ModelToolAccess = ScriptsModelToolAccess.Normalize(state.ModelToolAccess),
                    MaxModelCalls = state.MaxModelCalls
                };

                await _config.UpdateAsync(config).ConfigureAwait(false);

                string createError = await Task.Run(() => EnsureScriptFolder(config.ScriptFolder)).ConfigureAwait(false);
                if (createError != null)
                    return JsonConvert.SerializeObject(new DialogResult { Error = createError, Sandbox = DescribeSandbox() });

                if (config.EnableScripts && (!previous.EnableScripts || _sandbox.Status.State != ScriptSandboxState.Ready))
                    await _sandbox.CheckAsync(force: true, CancellationToken.None).ConfigureAwait(false);

                return JsonConvert.SerializeObject(new DialogResult { Success = true, Sandbox = DescribeSandbox() });
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("UpdateScriptsConfigAsync failed", ex);
                return JsonConvert.SerializeObject(new DialogResult { Error = ex.Message, Sandbox = DescribeSandbox() });
            }
        }

        public async Task<string> BrowseScriptFolderAsync(string currentPath)
        {
            try
            {
                string selected = await _folderPicker.PickFolderAsync(currentPath ?? string.Empty).ConfigureAwait(false);
                return JsonConvert.SerializeObject(new BrowseResult { SelectedPath = selected, Cancelled = selected == null });
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("BrowseScriptFolderAsync failed", ex);
                return JsonConvert.SerializeObject(new BrowseResult { Cancelled = true, Error = ex.Message });
            }
        }

        /// <summary>Lists the scripts of the folder chosen in the dialog without saving it, or of the saved folder when no folder is passed; reads only, never runs a script, creates a folder, checks the sandbox or changes the setting.</summary>
        public async Task<string> ListScriptsAsync(string configuredFolder = null)
        {
            try
            {
                var workspace = _workspace.Current;
                string solutionDirectory = workspace.IsOpen ? workspace.RootDirectory : null;
                string folder = configuredFolder;
                if (folder == null)
                {
                    ScriptsConfigFile config = await _config.GetAsync().ConfigureAwait(false);
                    folder = config.ScriptFolder;
                }

                ScriptsListView view = await Task.Run(() => BuildScriptsList(folder, solutionDirectory)).ConfigureAwait(false);
                return JsonConvert.SerializeObject(view);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("ListScriptsAsync failed", ex);
                return JsonConvert.SerializeObject(new ScriptsListView { State = StateError, Error = ex.Message, Scripts = new List<ScriptsListItem>() });
            }
        }

        /// <summary>The whole catalogue of the requested folder with the state the dialog shows; the dialog chooses which folder to view and the saved setting is used only when it passes none.</summary>
        private static ScriptsListView BuildScriptsList(string configuredFolder, string solutionDirectory)
        {
            var view = new ScriptsListView { Scripts = new List<ScriptsListItem>() };
            ScriptCatalogue catalogue = ScriptCatalogue.Resolve(configuredFolder, solutionDirectory);

            if (!catalogue.Configured)
            {
                view.State = StateOff;
                return view;
            }

            if (catalogue.SolutionRequired)
            {
                view.State = StateSolutionRequired;
                return view;
            }

            if (catalogue.Error != null)
            {
                view.State = StateError;
                view.Error = catalogue.Error;
                return view;
            }

            view.Folder = catalogue.Folder;

            if (catalogue.Folder == null || !Directory.Exists(catalogue.Folder))
            {
                view.State = StateMissing;
                return view;
            }

            catalogue.List(CancellationToken.None);

            if (catalogue.ReadError != null)
            {
                view.State = StateError;
                view.Error = catalogue.ReadError;
                return view;
            }

            foreach (string name in catalogue.Names)
                view.Scripts.Add(new ScriptsListItem { Name = name, Summary = catalogue.ReadSummary(name) });

            view.Truncated = catalogue.Truncated;
            view.State = view.Scripts.Count == 0 ? StateEmpty : StateOk;
            return view;
        }

        public async Task<string> CheckSandboxAsync()
        {
            try
            {
                await _sandbox.CheckAsync(force: true, CancellationToken.None).ConfigureAwait(false);
                return JsonConvert.SerializeObject(new DialogResult { Success = true, Sandbox = DescribeSandbox() });
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("CheckSandboxAsync failed", ex);
                return JsonConvert.SerializeObject(new DialogResult { Error = ex.Message, Sandbox = DescribeSandbox() });
            }
        }

        public async Task<string> ResetSandboxAsync()
        {
            try
            {
                if (_sandbox.IsRunning)
                    return JsonConvert.SerializeObject(new DialogResult { Error = "A script is running; reset the sandbox when it ends.", Sandbox = DescribeSandbox() });

                await _sandbox.ResetAsync(CancellationToken.None).ConfigureAwait(false);
                return JsonConvert.SerializeObject(new DialogResult { Success = true, Sandbox = DescribeSandbox() });
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("ResetSandboxAsync failed", ex);
                return JsonConvert.SerializeObject(new DialogResult { Error = ex.Message, Sandbox = DescribeSandbox() });
            }
        }

        /// <summary>Creates the folder chosen for saved scripts. An unset, <c>auto</c> or solution-only folder without an open solution is left alone: it is a valid setting, not an error.</summary>
        private string EnsureScriptFolder(string configuredFolder)
        {
            string folder = (configuredFolder ?? string.Empty).Trim();

            if (folder.Length == 0 || string.Equals(folder, ScriptsFolderPresets.Auto, StringComparison.OrdinalIgnoreCase))
                return null;

            var workspace = _workspace.Current;
            string solutionDirectory = workspace.IsOpen ? workspace.RootDirectory : null;
            string target = ScriptLibrary.ResolveFolder(folder, solutionDirectory, out string resolveError);

            if (target == null)
                return solutionDirectory != null ? resolveError : null;

            try
            {
                if (!Directory.Exists(target))
                    Directory.CreateDirectory(target);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is NotSupportedException)
            {
                return "The saved scripts folder could not be created: " + ex.Message;
            }

            return null;
        }

        private DialogState ToDialog(ScriptsConfigFile config)
        {
            return new DialogState
            {
                EnableScripts = config.EnableScripts,
                ApprovalMode = config.NormalizeApprovalMode(),
                ScriptFolder = config.ScriptFolder,
                ReadFolders = FormatReadFolders(config.ReadFolders),
                TimeoutSeconds = config.TimeoutSeconds,
                MemoryLimitMb = config.MemoryLimitMb,
                EnableModelCalls = config.EnableModelCalls,
                Model = ToDialogModel(config.Model),
                ModelToolAccess = ScriptsModelToolAccess.Normalize(config.ModelToolAccess),
                MaxModelCalls = config.MaxModelCalls,
                Sandbox = DescribeSandbox()
            };
        }

        /// <summary>Models of the connection typed in the dialog; no chat key, chat address or other profile's headers take part.</summary>
        public async Task<string> ListModelsAsync(string json)
        {
            try
            {
                ModelListRequest request = JsonConvert.DeserializeObject<ModelListRequest>(json ?? "{}") ?? new ModelListRequest();

                if (string.IsNullOrWhiteSpace(request.ProviderType))
                    return JsonConvert.SerializeObject(new UnifiedListModelsResponse { Error = "Choose the provider type of the script model." });

                if (string.IsNullOrWhiteSpace(request.BaseUrl))
                    return JsonConvert.SerializeObject(new UnifiedListModelsResponse { Error = "Enter the address of the script model." });

                using (var timeout = new CancellationTokenSource(_modelListTimeout))
                {
                    UnifiedListModelsResponse response = await _modelsListService.ListModelsForProviderAsync(
                        request.ProviderType.Trim(),
                        request.BaseUrl.Trim(),
                        request.ApiKey ?? string.Empty,
                        timeout.Token,
                        CleanHeaders(request.Headers),
                        useChatConnection: false).ConfigureAwait(false);

                    return JsonConvert.SerializeObject(response ?? new UnifiedListModelsResponse { Error = "No answer from the provider." });
                }
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("ListModelsAsync failed", ex);
                return JsonConvert.SerializeObject(new UnifiedListModelsResponse { Error = ex.Message });
            }
        }

        /// <summary>A call that turns model calls on needs a provider type, an address and a model, so a script never falls back to the chat connection.</summary>
        private static string ValidateModel(bool enabled, DialogModel model)
        {
            if (!enabled)
                return null;

            if (model == null || string.IsNullOrWhiteSpace(model.ProviderType))
                return "Choose the provider type of the script model.";

            if (string.IsNullOrWhiteSpace(model.BaseUrl))
                return "Enter the address of the script model.";

            if (string.IsNullOrWhiteSpace(model.ModelId))
                return "Choose the model scripts call.";

            return null;
        }

        private static ScriptsModelConfig ToModelConfig(DialogModel model)
        {
            if (model == null)
                return null;

            return new ScriptsModelConfig
            {
                ProviderType = (model.ProviderType ?? string.Empty).Trim(),
                BaseUrl = (model.BaseUrl ?? string.Empty).Trim(),
                ApiKey = model.ApiKey ?? string.Empty,
                Headers = CleanHeaders(model.Headers),
                ModelId = (model.ModelId ?? string.Empty).Trim()
            };
        }

        private static DialogModel ToDialogModel(ScriptsModelConfig model)
        {
            if (model == null)
                return new DialogModel();

            return new DialogModel
            {
                ProviderType = model.ProviderType,
                BaseUrl = model.BaseUrl,
                ApiKey = model.ApiKey,
                Headers = CleanHeaders(model.Headers),
                ModelId = model.ModelId
            };
        }

        /// <summary>Headers with a name and a value only; null when there are none, so an empty set is never sent or stored.</summary>
        private static Dictionary<string, string> CleanHeaders(Dictionary<string, string> headers)
        {
            var cleaned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            if (headers != null)
            {
                foreach (KeyValuePair<string, string> header in headers)
                {
                    string name = (header.Key ?? string.Empty).Trim();
                    if (name.Length == 0)
                        continue;

                    cleaned[name] = (header.Value ?? string.Empty).Trim();
                }
            }

            return cleaned.Count == 0 ? null : cleaned;
        }

        private SandboxView DescribeSandbox()
        {
            ScriptSandboxStatus status = _sandbox.Status;
            return new SandboxView
            {
                State = status.State.ToString(),
                Text = status.Describe(),
                IsRunning = _sandbox.IsRunning
            };
        }

        /// <summary>
        /// One <c>alias = path</c> or just a path per line, an optional <c> # description</c> after it; empty lines are skipped.
        /// A path alone keeps the alias it was saved with when the dialog showed it without one, so scripts that use it go on working; a new one gets the first free of
        /// its folder name, <c>parent_folder</c> and <c>parent_folder_2</c>, <c>_3</c>...
        /// </summary>
        internal static string ParseReadFolders(string text, out List<ScriptsReadFolder> folders, IEnumerable<ScriptsReadFolder> previous = null)
        {
            folders = new List<ScriptsReadFolder>();
            if (string.IsNullOrWhiteSpace(text))
                return null;

            var autoLines = new Dictionary<ScriptsReadFolder, int>();
            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = SplitDescription(lines[i].Trim(), out string description);
                if (line.Length == 0)
                    continue;

                int equals = line.IndexOf('=');
                string beforeEquals = equals < 0 ? null : line.Substring(0, equals);
                bool hasAlias = beforeEquals != null && beforeEquals.IndexOfAny(new[] { ':', '\\', '/' }) < 0;
                if (!hasAlias)
                {
                    var folder = new ScriptsReadFolder { Path = line.Trim('"'), Description = description };
                    autoLines[folder] = i + 1;
                    folders.Add(folder);
                    continue;
                }

                if (beforeEquals.Trim().Length == 0 || equals == line.Length - 1)
                    return $"Read folders, line {i + 1}: write 'alias = folder path' or just the folder path.";

                folders.Add(new ScriptsReadFolder
                {
                    Alias = beforeEquals.Trim(),
                    Path = line.Substring(equals + 1).Trim().Trim('"'),
                    Description = description
                });
            }

            var taken = new HashSet<string>(folders.Where(f => !autoLines.ContainsKey(f)).Select(f => f.Alias), StringComparer.OrdinalIgnoreCase);
            var savedAliases = new Dictionary<string, Queue<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (ScriptsReadFolder saved in previous ?? Enumerable.Empty<ScriptsReadFolder>())
            {
                if (saved == null || string.IsNullOrWhiteSpace(saved.Alias) || string.IsNullOrWhiteSpace(saved.Path) || !IsPathAlias(saved.Alias, saved.Path))
                    continue;

                string key = SamePathKey(saved.Path);
                if (!savedAliases.TryGetValue(key, out Queue<string> aliases))
                    savedAliases[key] = aliases = new Queue<string>();
                aliases.Enqueue(saved.Alias);
            }

            var newFolders = new List<ScriptsReadFolder>();
            foreach (ScriptsReadFolder folder in folders.Where(autoLines.ContainsKey))
            {
                string kept = null;
                if (savedAliases.TryGetValue(SamePathKey(folder.Path), out Queue<string> aliases))
                {
                    while (kept == null && aliases.Count > 0)
                    {
                        string saved = aliases.Dequeue();
                        if (taken.Add(saved))
                            kept = saved;
                    }
                }

                if (kept != null)
                    folder.Alias = kept;
                else
                    newFolders.Add(folder);
            }

            foreach (ScriptsReadFolder folder in newFolders)
            {
                string name = AliasPart(folder.Path, 0);
                if (name.Length == 0)
                    return $"Read folders, line {autoLines[folder]}: '{folder.Path}' has no folder name; write 'alias = folder path'.";

                string parent = AliasPart(folder.Path, 1);
                string withParent = parent.Length == 0 ? name : parent + "_" + name;
                string alias = taken.Contains(name) ? withParent : name;
                for (int number = 2; taken.Contains(alias); number++)
                    alias = withParent + "_" + number.ToString(System.Globalization.CultureInfo.InvariantCulture);

                folder.Alias = alias;
                taken.Add(alias);
            }

            return null;
        }

        /// <summary>Lines of the dialog, a path with <c> #</c> in quotes: just the path when the alias is one the path would get on its own, otherwise <c>alias = path</c>, followed by <c> # description</c> when the folder has one.</summary>
        internal static string FormatReadFolders(IEnumerable<ScriptsReadFolder> folders)
        {
            var lines = new List<string>();
            foreach (ScriptsReadFolder folder in (folders ?? Enumerable.Empty<ScriptsReadFolder>()).Where(folder => folder != null))
            {
                string path = folder.Path != null && folder.Path.IndexOf(" #", StringComparison.Ordinal) >= 0 ? "\"" + folder.Path + "\"" : folder.Path;
                string line = IsPathAlias(folder.Alias, folder.Path) ? path : folder.Alias + " = " + path;
                if (!string.IsNullOrWhiteSpace(folder.Description))
                    line += " # " + folder.Description.Trim();

                lines.Add(line);
            }

            return string.Join(System.Environment.NewLine, lines);
        }

        /// <summary>True for the folder name, <c>parent_folder</c> and <c>parent_folder_N</c> of the path: the aliases a path alone is given.</summary>
        private static bool IsPathAlias(string alias, string path)
        {
            string name = AliasPart(path, 0);
            if (string.IsNullOrEmpty(alias) || name.Length == 0)
                return false;

            string parent = AliasPart(path, 1);
            string withParent = parent.Length == 0 ? name : parent + "_" + name;
            if (string.Equals(alias, name, StringComparison.OrdinalIgnoreCase) || string.Equals(alias, withParent, StringComparison.OrdinalIgnoreCase))
                return true;

            string prefix = withParent + "_";
            return alias.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                   alias.Length > prefix.Length &&
                   alias.Substring(prefix.Length).All(char.IsDigit);
        }

        /// <summary>Path as the dialog compares it with the saved one: no quotes, no trailing separator, any case.</summary>
        private static string SamePathKey(string path)
        {
            return (path ?? string.Empty).Trim().Trim('"').TrimEnd('\\', '/');
        }

        /// <summary>Text before the first '#' that starts the line or follows a space outside quotes, so <c>D:\C#\Bench</c> and <c>"D:\My #1"</c> stay paths, and the description after it; null when the line has no description.</summary>
        private static string SplitDescription(string line, out string description)
        {
            description = null;
            bool quoted = false;
            for (int i = 0; i < line.Length; i++)
            {
                if (line[i] == '"')
                    quoted = !quoted;

                if (quoted || line[i] != '#' || (i > 0 && line[i - 1] != ' '))
                    continue;

                string text = line.Substring(i + 1).Trim();
                description = text.Length == 0 ? null : text;
                return line.Substring(0, i).Trim();
            }

            return line;
        }

        /// <summary>Lower-case name of the folder (<paramref name="levelsUp"/> = 0) or of its parent (1), spaces and '=' as '_'; empty for a drive root.</summary>
        private static string AliasPart(string path, int levelsUp)
        {
            string rest = (path ?? string.Empty).TrimEnd('\\', '/');
            for (int level = 0; ; level++)
            {
                int separator = rest.LastIndexOfAny(new[] { '\\', '/' });
                string name = rest.Substring(separator + 1);
                if (name.Length == 0 || name.IndexOf(':') >= 0)
                    return string.Empty;

                if (level == levelsUp)
                    return name.ToLowerInvariant().Replace(' ', '_').Replace('=', '_');

                if (separator < 0)
                    return string.Empty;

                rest = rest.Substring(0, separator).TrimEnd('\\', '/');
            }
        }

        private sealed class DialogState
        {
            public bool EnableScripts { get; set; }
            public string ApprovalMode { get; set; }
            public string ScriptFolder { get; set; }
            public string ReadFolders { get; set; }
            public int TimeoutSeconds { get; set; }
            public int MemoryLimitMb { get; set; }
            public bool EnableModelCalls { get; set; }
            public DialogModel Model { get; set; }
            public string ModelToolAccess { get; set; }
            public int MaxModelCalls { get; set; }
            public SandboxView Sandbox { get; set; }
        }

        /// <summary>Connection of the script model as the dialog shows it.</summary>
        private sealed class DialogModel
        {
            public string ProviderType { get; set; }
            public string BaseUrl { get; set; }
            public string ApiKey { get; set; }
            public Dictionary<string, string> Headers { get; set; }
            public string ModelId { get; set; }
        }

        /// <summary>Fields of the connection the dialog asks the models of.</summary>
        private sealed class ModelListRequest
        {
            public string ProviderType { get; set; }
            public string BaseUrl { get; set; }
            public string ApiKey { get; set; }
            public Dictionary<string, string> Headers { get; set; }
        }

        private sealed class SandboxView
        {
            public string State { get; set; }
            public string Text { get; set; }
            public bool IsRunning { get; set; }
        }

        private sealed class DialogResult
        {
            public bool Success { get; set; }
            public string Error { get; set; }
            public SandboxView Sandbox { get; set; }
        }

        private sealed class BrowseResult
        {
            public string SelectedPath { get; set; }
            public bool Cancelled { get; set; }
            public string Error { get; set; }
        }

        /// <summary>Answer of the Show scripts button: the folder that was listed and the scripts inside it.</summary>
        private sealed class ScriptsListView
        {
            public string State { get; set; }
            public string Folder { get; set; }
            public List<ScriptsListItem> Scripts { get; set; }
            public bool Truncated { get; set; }
            public string Error { get; set; }
        }

        /// <summary>One script of the dialog list: its path relative to the folder and its short description when the header has one.</summary>
        private sealed class ScriptsListItem
        {
            public string Name { get; set; }
            public string Summary { get; set; }
        }
    }
}
