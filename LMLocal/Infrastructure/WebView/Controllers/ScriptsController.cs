using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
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

        Task<string> CheckSandboxAsync();
        Task<string> ResetSandboxAsync();
    }

    [System.Runtime.InteropServices.ComVisible(true)]
    public class ScriptsController : IScriptsController
    {
        private readonly IScriptsConfigManager _config;
        private readonly IScriptSandbox _sandbox;
        private readonly IVsDependencies _vsDependencies;
        private readonly IFolderPicker _folderPicker;

        internal ScriptsController(IScriptsConfigManager config, IScriptSandbox sandbox, IVsDependencies vsDependencies, IFolderPicker folderPicker)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _sandbox = sandbox ?? throw new ArgumentNullException(nameof(sandbox));
            _vsDependencies = vsDependencies ?? throw new ArgumentNullException(nameof(vsDependencies));
            _folderPicker = folderPicker ?? throw new ArgumentNullException(nameof(folderPicker));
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

                List<ScriptsReadFolder> folders;
                string parseError = ParseReadFolders(state.ReadFolders, out folders, previous.ReadFolders);
                if (parseError != null)
                    return JsonConvert.SerializeObject(new DialogResult { Error = parseError, Sandbox = DescribeSandbox() });

                var config = new ScriptsConfigFile
                {
                    EnableScripts = state.EnableScripts,
                    ApprovalMode = state.ApprovalMode,
                    ScriptFolder = state.ScriptFolder,
                    ReadFolders = folders,
                    TimeoutSeconds = state.TimeoutSeconds,
                    MemoryLimitMb = state.MemoryLimitMb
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

            string solutionDirectory = _vsDependencies.IsSolutionOpen ? _vsDependencies.GetSolutionDirectory() : null;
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
                Sandbox = DescribeSandbox()
            };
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
            public SandboxView Sandbox { get; set; }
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
    }
}
