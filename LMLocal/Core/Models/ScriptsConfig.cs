using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace LMLocal.Core.Models
{
    /// <summary>
    /// One read-only folder a script may read, addressed in the script by its alias.
    /// </summary>
    public sealed class ScriptsReadFolder
    {
        /// <summary>Longest description a folder may carry; it reaches the model as one line.</summary>
        public const int MaxDescriptionLength = 200;

        /// <summary>Name used in front of a path: <c>chathistory:no-solution/202612/&lt;session id&gt;.jsonl</c>.</summary>
        [JsonProperty("alias")]
        public string Alias { get; set; }

        /// <summary>Absolute folder the alias points to.</summary>
        [JsonProperty("path")]
        public string Path { get; set; }

        /// <summary>Optional one-line text about what the folder holds, shown to the model; null when the folder has none.</summary>
        [JsonProperty("description", NullValueHandling = NullValueHandling.Ignore)]
        public string Description { get; set; }
    }

    /// <summary>Values of <see cref="ScriptsConfigFile.ScriptFolder"/> offered by the Scripts dialog: a preset folder of the solution, the first folder found, or any other path the user types.</summary>
    public static class ScriptsFolderPresets
    {
        /// <summary>No saved scripts folder: only inline code runs.</summary>
        public const string Off = "";

        /// <summary>The first existing folder of <see cref="AutoFolders"/> in the open solution.</summary>
        public const string Auto = "auto";

        /// <summary>Folder of the LM Local conventions.</summary>
        public const string LmLocal = ".lmlocal/scripts";

        /// <summary>Folder of the Claude conventions.</summary>
        public const string Claude = ".claude/scripts";

        /// <summary>Folder of the GitHub Copilot conventions.</summary>
        public const string Copilot = ".github/scripts";

        /// <summary>Folder of the AGENTS.md conventions.</summary>
        public const string Agents = ".agents/scripts";

        /// <summary>Folders tried by <see cref="Auto"/>, the most specific first.</summary>
        public static readonly string[] AutoFolders = { LmLocal, Claude, Copilot, Agents };
    }

    /// <summary>Values of <see cref="ScriptsConfigFile.ModelToolAccess"/>: no tools offered to the script model, or only read-only built-in tools.</summary>
    public static class ScriptsModelToolAccess
    {
        /// <summary>The model answers from the prompt alone.</summary>
        public const string None = "none";

        /// <summary>The model may call read-only built-in tools, except <c>todo_write</c>.</summary>
        public const string Read = "read";

        /// <summary>The access as a known value; an unknown or missing one means no tools.</summary>
        public static string Normalize(string value)
        {
            return string.Equals(value?.Trim(), Read, StringComparison.OrdinalIgnoreCase) ? Read : None;
        }
    }

    /// <summary>Connection of the model C# scripts call with <c>Llm.Ask</c>; a copy of the values the user typed or took from a profile, so a later change of that profile does not touch it.</summary>
    public sealed class ScriptsModelConfig
    {
        /// <summary>Provider type key, such as <c>lmstudio</c> or <c>openai</c>.</summary>
        [JsonProperty("providerType")]
        public string ProviderType { get; set; }

        /// <summary>Base URL of the API endpoint.</summary>
        [JsonProperty("baseUrl")]
        public string BaseUrl { get; set; }

        /// <summary>API key of the connection; empty when the server needs none.</summary>
        [JsonProperty("apiKey")]
        public string ApiKey { get; set; }

        /// <summary>Extra request headers by name; null when the connection has none.</summary>
        [JsonProperty("headers", NullValueHandling = NullValueHandling.Ignore)]
        public Dictionary<string, string> Headers { get; set; }

        /// <summary>Model id the scripts ask.</summary>
        [JsonProperty("modelId")]
        public string ModelId { get; set; }
    }

    /// <summary>
    /// Contents of <c>scripts.json</c>: whether C# scripts may run, what has to be confirmed, and the limits of a run.
    /// </summary>
    public sealed class ScriptsConfigFile
    {
        /// <summary>Name of the configuration file next to the other files of <c>LMLocalChat</c>.</summary>
        public const string FileName = "scripts.json";

        /// <summary>Folder of the saved scripts: a preset, an absolute folder or a path inside the solution; empty when unset.</summary>
        public const string DefaultScriptFolder = "";

        public const int DefaultTimeoutSeconds = 60;
        public const int DefaultMemoryLimitMb = 512;

        private const int MinTimeoutSeconds = 5;
        internal const int MaxTimeoutSeconds = 3600;
        private const int MinMemoryLimitMb = 64;
        private const int MaxMemoryLimitMb = 4096;
        private const int MaxModelCallsLimit = 100000;

        /// <summary>Model calls (<c>Llm.Ask</c>) one script run may make by default.</summary>
        public const int DefaultMaxModelCalls = 1000;

        /// <summary>Root a relative scripts folder is checked against: only the escape above the solution matters, not the drive.</summary>
        private const string DummySolutionRoot = @"C:\solution";

        /// <summary>The only folder of <c>LMLocalChat</c> an absolute scripts folder may be placed in.</summary>
        private const string AllowedChatScriptsFolder = "Scripts";

        /// <summary>
        /// The only folders of <c>LMLocalChat</c> a script may read: logs. The rest holds keys (<c>providers.json</c>,
        /// <c>mcp.json</c>, their copies in <c>backup</c>) or the WebView profile with cookies. <c>ChatHistory_Old</c> exists only
        /// where hourly logs of an earlier version were migrated, so it is allowed but not in the defaults.
        /// </summary>
        internal static readonly string[] ReadableChatFolders = { "ChatHistory", "ChatHistory_Old", "SubAgentsLogs", "ScriptLlmLogs", "Logs", "Usage" };

        /// <summary>What a folder of <c>LMLocalChat</c> holds, by folder name; it saves the model a guess when the read folder has no description of its own.</summary>
        internal static readonly IReadOnlyDictionary<string, string> ChatFolderDescriptions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["ChatHistory"] = "Chat sessions of LM Local: <solution folder or no-solution>/yyyyMM/<session id>.jsonl, one JSON object per line.",
            ["ChatHistory_Old"] = "Chat sessions of an earlier version: yyyyMMdd_HH_<label>.jsonl, one JSON object per line.",
            ["SubAgentsLogs"] = "Run logs of the sub-agents of LM Local: yyyyMMdd_HH_log.jsonl, one JSON object per line.",
            ["ScriptLlmLogs"] = "Logs of the model calls of C# scripts of LM Local: yyyyMMdd_HH_log.jsonl, one JSON object per line.",
            ["Logs"] = "Logs of the extension: lmlocal-*.log.",
            ["Usage"] = "Usage statistics of LM Local: yyyyMM_usage.jsonl, one object per request, in the month of the request."
        };

        /// <summary>Built-in description of a log folder of <c>LMLocalChat</c> itself, by its name; null for its subfolders and any other folder.</summary>
        public static string GetChatFolderDescription(string folderPath, string chatFolder)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || string.IsNullOrWhiteSpace(chatFolder))
                return null;

            string chatFull;
            string folderFull;
            try
            {
                chatFull = TrimEndSeparator(System.IO.Path.GetFullPath(chatFolder));
                folderFull = TrimEndSeparator(System.IO.Path.GetFullPath(folderPath));
            }
            catch (Exception)
            {
                return null;
            }

            if (!folderFull.StartsWith(chatFull + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return null;

            string relative = folderFull.Substring(chatFull.Length + 1);
            if (relative.IndexOfAny(new[] { System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar }) >= 0)
                return null;

            return ChatFolderDescriptions.TryGetValue(relative, out string description) ? description : null;
        }

        /// <summary>Whether the script tools are offered to the model; off by default, because the sandbox has to be checked first.</summary>
        [JsonProperty("EnableScripts")]
        public bool EnableScripts { get; set; }

        /// <summary>
        /// When a script run has to be confirmed by the user: one of the <see cref="ToolApprovalModes"/> values. Deliberately
        /// without a default, so a file written before the setting existed stays distinguishable from one that carries it.
        /// </summary>
        [JsonProperty("ApprovalMode")]
        public string ApprovalMode { get; set; }

        /// <summary>Folder of the saved scripts: one of the <see cref="ScriptsFolderPresets"/> values or a path; empty when the user chose none.</summary>
        [JsonProperty("ScriptFolder")]
        public string ScriptFolder { get; set; } = DefaultScriptFolder;

        /// <summary>Read-only folders with their aliases.</summary>
        [JsonProperty("ReadFolders")]
        public List<ScriptsReadFolder> ReadFolders { get; set; }

        /// <summary>Wall-clock limit of one run; the script process is killed when it is reached.</summary>
        [JsonProperty("TimeoutSeconds")]
        public int TimeoutSeconds { get; set; } = DefaultTimeoutSeconds;

        /// <summary>Memory limit of the script process in megabytes.</summary>
        [JsonProperty("MemoryLimitMb")]
        public int MemoryLimitMb { get; set; } = DefaultMemoryLimitMb;

        /// <summary>Whether scripts may ask a model with <c>Llm.Ask</c>; off by default, because a script could send what it read to another server.</summary>
        [JsonProperty("EnableModelCalls")]
        public bool EnableModelCalls { get; set; }

        /// <summary>Connection of the script model; null until the user fills it.</summary>
        [JsonProperty("Model")]
        public ScriptsModelConfig Model { get; set; }

        /// <summary>Tools offered to the script model: one of the <see cref="ScriptsModelToolAccess"/> values.</summary>
        [JsonProperty("ModelToolAccess")]
        public string ModelToolAccess { get; set; } = ScriptsModelToolAccess.None;

        /// <summary>How many <c>Llm.Ask</c> calls one script run may make.</summary>
        [JsonProperty("MaxModelCalls")]
        public int MaxModelCalls { get; set; } = DefaultMaxModelCalls;

        /// <summary>
        /// A configuration for a machine that has never enabled scripts: off, every run confirmed, no saved scripts
        /// folder, the default read-only folders of <c>LMLocalChat</c>.
        /// </summary>
        public static ScriptsConfigFile CreateDefault()
        {
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string chatRoot = System.IO.Path.Combine(localAppData, "LMLocalChat");

            return new ScriptsConfigFile
            {
                EnableScripts = false,
                ApprovalMode = ToolApprovalModes.Ask,
                ScriptFolder = DefaultScriptFolder,
                TimeoutSeconds = DefaultTimeoutSeconds,
                MemoryLimitMb = DefaultMemoryLimitMb,
                EnableModelCalls = false,
                ModelToolAccess = ScriptsModelToolAccess.None,
                MaxModelCalls = DefaultMaxModelCalls,
                ReadFolders = new List<ScriptsReadFolder>
                {
                    new ScriptsReadFolder { Alias = "chathistory", Path = System.IO.Path.Combine(chatRoot, "ChatHistory") },
                    new ScriptsReadFolder { Alias = "subagentslogs", Path = System.IO.Path.Combine(chatRoot, "SubAgentsLogs") },
                    new ScriptsReadFolder { Alias = "logs", Path = System.IO.Path.Combine(chatRoot, "Logs") },
                    new ScriptsReadFolder { Alias = "usage", Path = System.IO.Path.Combine(chatRoot, "Usage") }
                }
            };
        }

        /// <summary>The approval mode as a known value; an unknown or missing one asks every time.</summary>
        public string NormalizeApprovalMode()
        {
            return ToolApprovalModes.Normalize(ApprovalMode);
        }

        /// <summary>
        /// Values that cannot be used are brought back into range, so a hand-edited file never produces an unworkable run.
        /// </summary>
        public void Normalize()
        {
            ApprovalMode = ToolApprovalModes.Normalize(ApprovalMode);

            ScriptFolder = NormalizeScriptFolder(ScriptFolder);

            TimeoutSeconds = Clamp(TimeoutSeconds, MinTimeoutSeconds, MaxTimeoutSeconds, DefaultTimeoutSeconds);
            MemoryLimitMb = Clamp(MemoryLimitMb, MinMemoryLimitMb, MaxMemoryLimitMb, DefaultMemoryLimitMb);
            ModelToolAccess = ScriptsModelToolAccess.Normalize(ModelToolAccess);
            MaxModelCalls = Clamp(MaxModelCalls, 1, MaxModelCallsLimit, DefaultMaxModelCalls);

            if (ReadFolders == null)
                ReadFolders = new List<ScriptsReadFolder>();
        }

        /// <summary>Rejects a configuration that would expose the API keys: a read folder equal to the <c>LMLocalChat</c> folder, containing it, or inside it but outside its log folders, and a scripts folder in the same places. Returns null when the configuration is usable.</summary>
        public string Validate(string localAppDataChatFolder)
        {
            string chatFull = GetChatFull(localAppDataChatFolder, out string chatProblem);
            if (chatProblem != null)
                return chatProblem;

            if (ReadFolders != null)
            {
                var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (ScriptsReadFolder folder in ReadFolders)
                {
                    string problem = ValidateReadFolder(folder, chatFull, aliases);
                    if (problem != null)
                        return problem;
                }
            }

            return ValidateScriptFolder(ScriptFolder, chatFull);
        }

        /// <summary>Drops what <see cref="Validate"/> rejects, so a hand-edited file cannot expose the keys either; returns the reasons.</summary>
        public List<string> RemoveUnsafe(string localAppDataChatFolder)
        {
            var problems = new List<string>();
            string chatFull = GetChatFull(localAppDataChatFolder, out string chatProblem);
            if (chatProblem != null)
            {
                problems.Add(chatProblem);
                ReadFolders = new List<ScriptsReadFolder>();
                ScriptFolder = DefaultScriptFolder;
                return problems;
            }

            var kept = new List<ScriptsReadFolder>();
            var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ScriptsReadFolder folder in ReadFolders ?? new List<ScriptsReadFolder>())
            {
                if (folder == null)
                    continue;

                string problem = ValidateReadFolder(folder, chatFull, aliases);
                if (problem == null)
                    kept.Add(folder);
                else
                    problems.Add(problem);
            }
            ReadFolders = kept;

            string scriptFolderProblem = ValidateScriptFolder(ScriptFolder, chatFull);
            if (scriptFolderProblem != null)
            {
                problems.Add(scriptFolderProblem);
                ScriptFolder = DefaultScriptFolder;
            }

            return problems;
        }

        private static string GetChatFull(string localAppDataChatFolder, out string problem)
        {
            problem = null;
            if (string.IsNullOrWhiteSpace(localAppDataChatFolder))
            {
                problem = "The LMLocalChat folder is unknown, so the read folders cannot be checked.";
                return null;
            }

            try
            {
                return TrimEndSeparator(System.IO.Path.GetFullPath(localAppDataChatFolder));
            }
            catch (Exception ex)
            {
                problem = $"The LMLocalChat folder is not a valid path: {ex.Message}";
                return null;
            }
        }

        /// <summary>One read folder: absolute, uniquely aliased and outside the key files of <c>LMLocalChat</c>.</summary>
        private static string ValidateReadFolder(ScriptsReadFolder folder, string chatFull, HashSet<string> aliases)
        {
            if (folder == null)
                return null;

            if (string.IsNullOrWhiteSpace(folder.Alias))
                return "Every read folder needs an alias.";

            if (folder.Alias.IndexOf(':') >= 0 || folder.Alias.IndexOf('\\') >= 0 || folder.Alias.IndexOf('/') >= 0)
                return $"The alias '{folder.Alias}' must not contain ':', '\\' or '/'.";

            if (!aliases.Add(folder.Alias))
                return $"The alias '{folder.Alias}' is used twice.";

            if (string.IsNullOrWhiteSpace(folder.Path))
                return $"The read folder '{folder.Alias}' has no path.";

            if (!System.IO.Path.IsPathRooted(folder.Path))
                return $"The read folder '{folder.Alias}' must be an absolute path.";

            if (folder.Description != null && (folder.Description.IndexOf('\r') >= 0 || folder.Description.IndexOf('\n') >= 0))
                return $"The description of the read folder '{folder.Alias}' must be a single line.";

            if (folder.Description != null && folder.Description.Length > ScriptsReadFolder.MaxDescriptionLength)
                return $"The description of the read folder '{folder.Alias}' is limited to {ScriptsReadFolder.MaxDescriptionLength} characters.";

            string folderFull;
            try
            {
                folderFull = TrimEndSeparator(System.IO.Path.GetFullPath(folder.Path));
            }
            catch (Exception ex)
            {
                return $"The read folder '{folder.Alias}' is not a valid path: {ex.Message}";
            }

            if (string.Equals(folderFull, chatFull, StringComparison.OrdinalIgnoreCase))
                return $"The read folder '{folder.Alias}' points at the LMLocalChat folder itself, which holds provider and MCP keys.";

            if (chatFull.StartsWith(folderFull + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return $"The read folder '{folder.Alias}' contains the LMLocalChat folder, which holds provider and MCP keys.";

            if (folderFull.StartsWith(chatFull + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                !IsReadableChatFolder(folderFull.Substring(chatFull.Length + 1)))
            {
                return $"The read folder '{folder.Alias}' is inside LMLocalChat; only its log folders can be read: {string.Join(", ", ReadableChatFolders)}.";
            }

            return null;
        }

        /// <summary>The saved scripts folder: an absolute one must keep the keys of <c>LMLocalChat</c> hidden, a relative one must stay inside the solution; unset, <c>auto</c> and the presets are always usable.</summary>
        private static string ValidateScriptFolder(string scriptFolder, string chatFull)
        {
            string folder = NormalizeScriptFolder(scriptFolder);

            if (folder.Length == 0 || string.Equals(folder, ScriptsFolderPresets.Auto, StringComparison.Ordinal))
                return null;

            if (!System.IO.Path.IsPathRooted(folder))
            {
                string full;
                try
                {
                    full = TrimEndSeparator(System.IO.Path.GetFullPath(System.IO.Path.Combine(DummySolutionRoot, folder)));
                }
                catch (Exception ex)
                {
                    return $"The saved scripts folder '{scriptFolder}' is not a valid path: {ex.Message}";
                }

                string dummyRoot = TrimEndSeparator(DummySolutionRoot);
                if (!string.Equals(full, dummyRoot, StringComparison.OrdinalIgnoreCase) &&
                    !full.StartsWith(dummyRoot + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    return $"The saved scripts folder '{scriptFolder}' must stay inside the workspace root.";
                }

                return null;
            }

            string absolute;
            try
            {
                absolute = TrimEndSeparator(System.IO.Path.GetFullPath(folder));
            }
            catch (Exception ex)
            {
                return $"The saved scripts folder '{scriptFolder}' is not a valid path: {ex.Message}";
            }

            if (string.Equals(absolute, chatFull, StringComparison.OrdinalIgnoreCase))
                return "The saved scripts folder points at the LMLocalChat folder itself, which holds provider and MCP keys.";

            if (chatFull.StartsWith(absolute + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return "The saved scripts folder contains the LMLocalChat folder, which holds provider and MCP keys.";

            if (absolute.StartsWith(chatFull + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(TopFolderName(absolute.Substring(chatFull.Length + 1)), AllowedChatScriptsFolder, StringComparison.OrdinalIgnoreCase))
            {
                return $"The saved scripts folder is inside LMLocalChat; only its '{AllowedChatScriptsFolder}' folder can hold scripts.";
            }

            return null;
        }

        /// <summary>Trims the folder and brings <c>auto</c> to its preset spelling; an unset folder stays unset.</summary>
        private static string NormalizeScriptFolder(string scriptFolder)
        {
            string trimmed = (scriptFolder ?? string.Empty).Trim();

            if (string.Equals(trimmed, ScriptsFolderPresets.Auto, StringComparison.OrdinalIgnoreCase))
                return ScriptsFolderPresets.Auto;

            return trimmed;
        }

        /// <summary>The first segment of a relative path, so a folder below an allowed folder is accepted.</summary>
        private static string TopFolderName(string relativePath)
        {
            int separator = relativePath.IndexOfAny(new[] { System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar });
            return separator < 0 ? relativePath : relativePath.Substring(0, separator);
        }

        /// <summary>True when the path inside <c>LMLocalChat</c> is one of the log folders or a folder under one.</summary>
        private static bool IsReadableChatFolder(string relativePath)
        {
            string top = TopFolderName(relativePath);

            foreach (string name in ReadableChatFolders)
            {
                if (string.Equals(top, name, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        private static int Clamp(int value, int min, int max, int fallback)
        {
            if (value <= 0)
                return fallback;

            return value < min ? min : (value > max ? max : value);
        }

        private static string TrimEndSeparator(string path)
        {
            if (string.IsNullOrEmpty(path))
                return path;

            return path.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
        }
    }
}
