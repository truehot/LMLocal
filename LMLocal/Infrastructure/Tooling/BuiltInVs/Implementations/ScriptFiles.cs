using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Abstractions;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Git.Operations;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;
using LMLocal.Infrastructure.Tooling.Scripts;
using Newtonsoft.Json;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>Read-only window on what the scripts of this chat produced: the saved scripts of the configured folder and the scratch files of the session. Never runs anything and needs no confirmation card.</summary>
    internal sealed class ScriptFiles : IBuiltInTool, IBuiltInToolAvailability
    {
        internal const string Name = "script_files";

        internal const string ActionParameter = "action";
        internal const string NameParameter = "name";
        internal const string StartLineParameter = "start_line";
        internal const string EndLineParameter = "end_line";
        internal const string FilterParameter = "filter";

        internal const string ListScriptsAction = "list_scripts";
        internal const string GetScriptAction = "get_script";
        internal const string ListScratchAction = "list_scratch";
        internal const string ReadScratchAction = "read_scratch";
        internal const string ListFoldersAction = "list_folders";

        /// <summary>Lines returned when end_line is omitted.</summary>
        internal const int DefaultWindowLines = 200;

        /// <summary>Largest window one call returns, whatever end_line says.</summary>
        internal const int MaxWindowLines = 500;

        /// <summary>Lines read only to report total_lines; a bigger file reports has_more without a total.</summary>
        internal const int MaxCountedLines = 20000;

        /// <summary>Matches a filtered scratch read returns.</summary>
        internal const int MaxFilterMatches = 200;

        /// <summary>Bytes a filtered scratch read scans; the limit of one scratch file.</summary>
        internal const long MaxFilterScanBytes = 32L * 1024 * 1024;

        /// <summary>Files one read folder is counted up to; a bigger folder reports <c>10000+</c>.</summary>
        internal const int MaxCountedFolderFiles = 10000;

        /// <summary>File types one read folder line shows, the most frequent first.</summary>
        internal const int MaxFolderTypes = 5;

        /// <summary>Example paths one read folder line shows, the newest files first.</summary>
        internal const int MaxFolderExamples = 3;

        /// <summary>Characters of one line an answer shows; the rest is replaced by a count.</summary>
        internal const int MaxShownLineChars = 2000;

        /// <summary>Characters of line text one answer carries; a window that would pass it ends early, with has_more.</summary>
        internal const int MaxResponseChars = 256 * 1024;

        /// <summary>Characters of one line a filter searches.</summary>
        internal const int MaxSearchedLineChars = 1000000;

        private static readonly string[] Actions = { ListScriptsAction, GetScriptAction, ListScratchAction, ReadScratchAction, ListFoldersAction };

        private readonly IScriptsConfigManager _config;
        private readonly IScriptSandbox _sandbox;
        private readonly IVsDependencies _vsDependencies;
        private readonly IChatPersistenceService _chatPersistence;
        private readonly ISettingsManager _settings;

        public ScriptFiles(
            IScriptsConfigManager config,
            IScriptSandbox sandbox,
            IVsDependencies vsDependencies,
            IChatPersistenceService chatPersistence,
            ISettingsManager settings = null)
        {
            _config = config ?? throw new ArgumentNullException(nameof(config));
            _sandbox = sandbox ?? throw new ArgumentNullException(nameof(sandbox));
            _vsDependencies = vsDependencies ?? throw new ArgumentNullException(nameof(vsDependencies));
            _chatPersistence = chatPersistence ?? throw new ArgumentNullException(nameof(chatPersistence));
            _settings = settings;
        }

        public string ToolName => Name;

        public ToolAccessLevel AccessLevel => ToolAccessLevel.ReadOnly;

        /// <summary>
        /// Offered together with run_csharp_script only: scripts are switched on, write tools are on (as run_csharp_script
        /// needs) and the sandbox check of this Visual Studio session has not failed.
        /// </summary>
        public bool IsAvailable =>
            _config.Current.EnableScripts &&
            (_settings?.Current?.EnableAiWriteTools ?? true) &&
            _sandbox.Status.State != ScriptSandboxState.Failed;

        /// <summary>Nothing is executed and nothing is written, so a card would only slow the model down.</summary>
        public bool RequiresConfirmation => false;

        public Task<object> ExecuteAsync(Dictionary<string, object> parameters, CancellationToken cancellationToken = default)
        {
            return Task.Run(() => Execute(parameters ?? new Dictionary<string, object>(), cancellationToken), cancellationToken);
        }

        public ToolDefinition GetToolInfo()
        {
            return new ToolDefinition
            {
                Name = ToolName,
                Description =
                    "Lists and reads what the C# scripts of this chat produced and shows the folders a script may read; nothing is executed and no confirmation is needed. " +
                    "Actions:\n" +
                    "- 'list_scripts': the saved .cs scripts of the scripts folder configured in the C# Scripts settings, with their size and first comment line; " +
                    "the names are what run_csharp_script takes as 'path'.\n" +
                    "- 'get_script': the source of one saved script, in [line, text] pairs.\n" +
                    "- 'list_scratch': the files the scripts of this chat saved in its scratch folder (newest first).\n" +
                    "- 'read_scratch': lines or filtered matches of one scratch file, such as the full output of a script. " +
                    "Use it instead of read_file_lines for a file name a script reported as written to scratch.\n" +
                    "- 'list_folders': the read-only folders of the C# Scripts settings with their alias, what each one holds, how many files it has, their types " +
                    "and the newest examples; Files.* of a script reads them as \"alias:relative/path\".",
                Parameters = new ToolParameters
                {
                    Type = "object",
                    Properties = new Dictionary<string, ToolDetails>
                    {
                        [ActionParameter] = new ToolDetails
                        {
                            Type = "string",
                            Description = "One of: " + string.Join(", ", Actions) + "."
                        },
                        [NameParameter] = new ToolDetails
                        {
                            Type = "string",
                            Description = "Required for get_script and read_scratch: the path of a script inside the scripts folder, or the name of a scratch file; a 'scratch:' prefix as reported in scratch_written is accepted."
                        },
                        [StartLineParameter] = new ToolDetails
                        {
                            Type = "integer",
                            Description = "Optional first line (1-indexed, >= 1, default 1) of get_script or read_scratch."
                        },
                        [EndLineParameter] = new ToolDetails
                        {
                            Type = "integer",
                            Description = $"Optional inclusive last line; defaults to start_line plus {DefaultWindowLines - 1} and never exceeds {MaxWindowLines} lines. A line longer than {MaxShownLineChars} characters is cut, and a long window can end early with has_more; continue after its last line number."
                        },
                        [FilterParameter] = new ToolDetails
                        {
                            Type = "string",
                            Description = "Only for read_scratch: return the lines containing this text (case-insensitive) with their line numbers instead of a window."
                        }
                    },
                    Required = new List<string> { ActionParameter }
                }
            };
        }

        public string GetProcessingMessage(Dictionary<string, object> parameters)
        {
            string action = parameters != null && parameters.TryGetValue(ActionParameter, out object value) ? value?.ToString() : null;
            return string.IsNullOrWhiteSpace(action) ? "Reading script files... " : $"Reading script files ({action})... ";
        }

        public string GetCompletionMessage(object result)
        {
            if (result is ListResponse list)
            {
                if (!list.Success)
                    return "Reading script files failed: " + list.ErrorMessage;

                return list.Configured
                    ? $"Listed {list.Scripts.Count} saved {Pluralizer.Pluralize(list.Scripts.Count, "script", "scripts")}."
                    : "No saved scripts folder is configured.";
            }

            if (result is FoldersResponse folders)
            {
                if (!folders.Success)
                    return "Reading script files failed: " + folders.ErrorMessage;

                return $"Listed {folders.Folders.Count} read-only {Pluralizer.Pluralize(folders.Folders.Count, "folder", "folders")}.";
            }

            if (result is ScratchResponse scratch)
            {
                if (!scratch.Success)
                    return "Reading script files failed: " + scratch.ErrorMessage;

                return $"Listed {scratch.Files.Count} scratch {Pluralizer.Pluralize(scratch.Files.Count, "file", "files")}.";
            }

            if (result is TextResponse text)
                return text.Success ? $"Read {text.Lines.Count} {Pluralizer.Pluralize(text.Lines.Count, "line", "lines")}." : "Reading script files failed: " + text.ErrorMessage;

            return "Script files read.";
        }

        private object Execute(Dictionary<string, object> parameters, CancellationToken cancellationToken)
        {
            try
            {
                ScriptsConfigFile config = _config.Current;
                if (!config.EnableScripts)
                    return Failure("C# scripts are switched off in the Scripts settings.");

                string action = GitParams.GetEnum(parameters, ActionParameter, null, Actions, out string actionError);
                if (actionError != null)
                    return Failure(actionError);

                if (action == null)
                    return Failure($"'{ActionParameter}' is required, one of: {string.Join(", ", Actions)}.");

                string solutionDirectory = _vsDependencies.IsSolutionOpen ? _vsDependencies.GetSolutionDirectory() : null;

                switch (action)
                {
                    case ListScriptsAction:
                        return ListSavedScripts(config, solutionDirectory, cancellationToken);
                    case GetScriptAction:
                        return ReadSavedScript(parameters, config, solutionDirectory, cancellationToken);
                    case ListScratchAction:
                        return ListScratchFiles(config);
                    case ReadScratchAction:
                        return ReadScratchFile(parameters, config, cancellationToken);
                    case ListFoldersAction:
                        return ListReadFolders(config, cancellationToken);
                    default:
                        return Failure($"Unknown action '{action}'; use one of: {string.Join(", ", Actions)}.");
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return Failure("The script files could not be read: " + ex.Message);
            }
        }

        private object ListSavedScripts(ScriptsConfigFile config, string solutionDirectory, CancellationToken cancellationToken)
        {
            string configured = (config.ScriptFolder ?? string.Empty).Trim();

            if (configured.Length == 0)
            {
                return new ListResponse
                {
                    Success = true,
                    Configured = false,
                    Scripts = new List<ScriptEntry>(),
                    Note = "No saved scripts folder is configured in the C# Scripts settings; inline 'code' still works."
                };
            }

            string folder = ScriptLibrary.ResolveFolder(configured, solutionDirectory, out string error);
            if (error != null)
                return ListFailure(error);

            if (folder == null)
                return new ListResponse { Success = true, Configured = true, Folder = configured, Scripts = new List<ScriptEntry>() };

            List<ScriptFileInfo> scripts = ScriptLibrary.ListScripts(folder, cancellationToken, out bool truncated);

            return new ListResponse
            {
                Success = true,
                Configured = true,
                Folder = configured,
                Truncated = truncated,
                Scripts = scripts
                    .Select(file => new ScriptEntry
                    {
                        Name = file.Name,
                        SizeBytes = file.SizeBytes,
                        ModifiedUtc = file.ModifiedUtc,
                        Summary = file.Summary
                    })
                    .ToList()
            };
        }

        private object ReadSavedScript(Dictionary<string, object> parameters, ScriptsConfigFile config, string solutionDirectory, CancellationToken cancellationToken)
        {
            string name = GitParams.GetString(parameters, NameParameter);
            if (name == null)
                return Failure($"'{NameParameter}' is required: the path of a .cs script inside the saved scripts folder.");

            string problem = ReadRange(parameters, out int startLine, out int endLine);
            if (problem != null)
                return Failure(problem);

            string configured = (config.ScriptFolder ?? string.Empty).Trim();
            if (configured.Length == 0)
                return Failure("No saved scripts folder is configured in the C# Scripts settings.");

            string folder = ScriptLibrary.ResolveFolder(configured, solutionDirectory, out string folderError);
            if (folderError != null)
                return Failure(folderError);

            if (folder == null)
                return Failure($"The saved scripts folder '{configured}' was not found in the open solution.");

            FileStream stream = ScriptLibrary.OpenScript(folder, name, out string normalizedName, out string openError);
            if (stream == null)
                return Failure(openError);

            using (stream)
            {
                Window window = ReadWindow(stream, startLine, endLine, cancellationToken);
                return new TextResponse
                {
                    Success = true,
                    Name = normalizedName,
                    TotalLines = window.TotalLines,
                    HasMore = window.HasMore,
                    Lines = window.Lines
                };
            }
        }

        private object ListScratchFiles(ScriptsConfigFile config)
        {
            string folder = ScriptScratch.GetSessionFolder(_config.ChatFolder, _chatPersistence.CurrentSessionId);
            var files = new List<ScratchEntry>();

            if (!Directory.Exists(folder))
                return new ScratchResponse { Success = true, Files = files };

            foreach (string path in Directory.GetFiles(folder))
            {
                string name = Path.GetFileName(path);
                if (ScriptScratch.IsTemporaryName(name))
                    continue;

                if (!TryGetFileInfo(path, out long sizeBytes, out DateTime modifiedUtc))
                    continue;

                files.Add(new ScratchEntry { Name = name, SizeBytes = sizeBytes, ModifiedUtc = modifiedUtc });
            }

            files.Sort((left, right) =>
            {
                int byTime = right.ModifiedUtc.CompareTo(left.ModifiedUtc);
                return byTime != 0 ? byTime : string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase);
            });

            return new ScratchResponse { Success = true, Files = files };
        }

        private object ReadScratchFile(Dictionary<string, object> parameters, ScriptsConfigFile config, CancellationToken cancellationToken)
        {
            string raw = GitParams.GetString(parameters, NameParameter);
            if (raw == null)
                return Failure($"'{NameParameter}' is required: the name of a file a script saved to scratch.");

            string name = ScriptScratch.TryGetName(raw) ?? raw;
            string problem = ScriptScratch.ValidateName(name);
            if (problem != null)
                return Failure(problem);

            string filter = GitParams.GetSearchText(parameters, FilterParameter, out string filterError);
            if (filterError != null)
                return Failure(filterError);

            string rangeProblem = ReadRange(parameters, out int startLine, out int endLine);
            if (rangeProblem != null)
                return Failure(rangeProblem);

            string folder = ScriptScratch.GetSessionFolder(_config.ChatFolder, _chatPersistence.CurrentSessionId);
            if (!Directory.Exists(folder))
                return Failure($"This chat has no scratch files yet; no file named '{name}' was found.");

            string path = Path.Combine(folder, name);
            if (!File.Exists(path))
                return Failure($"Scratch file not found: '{name}'. Use action 'list_scratch' to see what this chat saved.");

            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                string realFolder = RealPath.OfDirectory(folder);
                string realFile = RealPath.Of(stream.SafeFileHandle);

                if (realFolder == null || realFile == null || !ScriptLibrary.IsInside(realFile, realFolder))
                    return Failure($"'{name}' is not a file inside the scratch folder: a junction or a symbolic link may lead outside it.");

                if (!string.IsNullOrEmpty(filter))
                {
                    Window matches = SearchWindow(stream, filter, startLine, cancellationToken);
                    return new TextResponse
                    {
                        Success = true,
                        Name = name,
                        Lines = matches.Lines,
                        TotalMatches = matches.HasMore ? (int?)null : matches.Lines.Count,
                        HasMore = matches.HasMore
                    };
                }

                Window window = ReadWindow(stream, startLine, endLine, cancellationToken);
                return new TextResponse
                {
                    Success = true,
                    Name = name,
                    TotalLines = window.TotalLines,
                    HasMore = window.HasMore,
                    Lines = window.Lines
                };
            }
        }

        private object ListReadFolders(ScriptsConfigFile config, CancellationToken cancellationToken)
        {
            List<ScriptsReadFolder> configured = (config.ReadFolders ?? new List<ScriptsReadFolder>()).Where(folder => folder != null).ToList();
            var folders = new List<FolderEntry>(configured.Count);

            foreach (ScriptsReadFolder folder in configured)
            {
                cancellationToken.ThrowIfCancellationRequested();
                folders.Add(DescribeReadFolder(folder, cancellationToken));
            }

            return new FoldersResponse
            {
                Success = true,
                Folders = folders,
                Note = folders.Count == 0 ? "No read-only folders are configured in the C# Scripts settings; Files.* has nothing to read." : null
            };
        }

        /// <summary>One read folder: what it holds and what the model finds in it, as paths relative to the folder only.</summary>
        private FolderEntry DescribeReadFolder(ScriptsReadFolder folder, CancellationToken cancellationToken)
        {
            string description = string.IsNullOrWhiteSpace(folder.Description)
                ? ScriptsConfigFile.GetChatFolderDescription(folder.Path, _config.ChatFolder)
                : folder.Description.Trim();

            var entry = new FolderEntry { Alias = folder.Alias, Description = description };

            string root = string.IsNullOrWhiteSpace(folder.Path) ? null : RealPath.OfDirectory(folder.Path);
            if (root == null || !Directory.Exists(root))
            {
                entry.Error = "missing";
                return entry;
            }

            if (!IsReadableRoot(root))
            {
                entry.Error = "not readable";
                return entry;
            }

            var types = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var newest = new List<FileSample>(MaxFolderExamples + 1);
            int files = 0;
            bool more = false;

            foreach (string path in ScriptBroker.EnumerateFiles(root, skipServiceFolders: false))
            {
                if (files >= MaxCountedFolderFiles)
                {
                    more = true;
                    break;
                }

                if ((files & 0x3FF) == 0)
                    cancellationToken.ThrowIfCancellationRequested();

                if (!TryGetFileInfo(path, out _, out DateTime modifiedUtc))
                    continue;

                files++;
                string relative = path.Substring(root.Length).TrimStart('\\', '/').Replace('\\', '/');
                string extension = System.IO.Path.GetExtension(relative);
                string type = extension.Length == 0 ? "(none)" : extension.ToLowerInvariant();
                types[type] = types.TryGetValue(type, out int count) ? count + 1 : 1;

                var sample = new FileSample(relative, modifiedUtc);
                if (newest.Count < MaxFolderExamples || sample.ModifiedUtc > newest[newest.Count - 1].ModifiedUtc)
                {
                    newest.Add(sample);
                    newest.Sort((left, right) =>
                    {
                        int byTime = right.ModifiedUtc.CompareTo(left.ModifiedUtc);
                        return byTime != 0 ? byTime : string.CompareOrdinal(left.Path, right.Path);
                    });

                    if (newest.Count > MaxFolderExamples)
                        newest.RemoveAt(MaxFolderExamples);
                }
            }

            entry.Files = more ? (object)(MaxCountedFolderFiles + "+") : files;
            entry.Newest = newest.Count == 0 ? null : newest[0].ModifiedUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            entry.Types = types.Count == 0 ? null : types
                .OrderByDescending(type => type.Value)
                .ThenBy(type => type.Key, StringComparer.OrdinalIgnoreCase)
                .Take(MaxFolderTypes)
                .ToDictionary(type => type.Key, type => type.Value);
            entry.Examples = newest.Count == 0 ? null : newest.Select(sample => sample.Path).ToList();

            return entry;
        }

        /// <summary>The broker's rule on the real path: not <c>LMLocalChat</c> or a folder holding it, and inside it only its log folders, so a link never shows the names of the key files.</summary>
        private bool IsReadableRoot(string realRoot)
        {
            string chat = string.IsNullOrWhiteSpace(_config.ChatFolder) ? null : RealPath.OfDirectory(_config.ChatFolder);
            if (chat == null)
                return true;

            string rootPrefix = realRoot.TrimEnd('\\') + "\\";
            string chatPrefix = chat.TrimEnd('\\') + "\\";
            if (chatPrefix.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                return false;

            if (!rootPrefix.StartsWith(chatPrefix, StringComparison.OrdinalIgnoreCase))
                return true;

            string relative = rootPrefix.Substring(chatPrefix.Length);
            string top = relative.Substring(0, relative.IndexOf('\\'));
            return ScriptsConfigFile.ReadableChatFolders.Contains(top, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>One file of a read folder as the model sees it: the path relative to the folder and its last write time.</summary>
        private sealed class FileSample
        {
            public FileSample(string path, DateTime modifiedUtc)
            {
                Path = path;
                ModifiedUtc = modifiedUtc;
            }

            public string Path { get; }

            public DateTime ModifiedUtc { get; }
        }

        /// <summary>The window of get_script and read_scratch; a window wider than the limit is cut to its first lines.</summary>
        private static string ReadRange(Dictionary<string, object> parameters, out int startLine, out int endLine)
        {
            startLine = 1;
            endLine = DefaultWindowLines;

            int start = GitParams.GetInt(parameters, StartLineParameter, 1, 1, int.MaxValue, out string startError);
            if (startError != null)
                return startError;

            int end = GitParams.GetInt(parameters, EndLineParameter, start + DefaultWindowLines - 1, 1, int.MaxValue, out string endError);
            if (endError != null)
                return endError;

            if (end < start)
                return $"'{EndLineParameter}' must be at or after '{StartLineParameter}'.";

            startLine = start;
            endLine = Math.Min(end, start + MaxWindowLines - 1);
            return null;
        }

        /// <summary>Lines [start..end] of a scripted file, reading line by line; total_lines is null for a file over the counting limit.</summary>
        private static Window ReadWindow(Stream stream, int startLine, int endLine, CancellationToken cancellationToken)
        {
            var window = new Window();
            int lineNumber = 0;
            long shownChars = 0;
            bool full = false;

            using (var reader = new BoundedLineReader(new StreamReader(stream, Encoding.UTF8, true, 4096, leaveOpen: true), MaxShownLineChars))
            {
                BoundedLine line;
                while ((line = reader.ReadLine()) != null)
                {
                    lineNumber++;

                    if (lineNumber >= startLine && lineNumber <= endLine && !full)
                        full = !TryAdd(window, lineNumber, line, ref shownChars);

                    int stopAt = full ? Math.Max(lineNumber, MaxCountedLines) : Math.Max(endLine, MaxCountedLines);
                    if (lineNumber >= stopAt)
                        break;

                    if ((lineNumber & 0x3FF) == 0)
                        cancellationToken.ThrowIfCancellationRequested();
                }

                bool atEnd = IsAtEnd(reader);

                window.TotalLines = atEnd ? lineNumber : (int?)null;
                window.HasMore = full || !atEnd || lineNumber > endLine;
            }

            return window;
        }

        /// <summary>Lines containing the filter, case-insensitive, without loading the file; stops at the match or scan limit.</summary>
        private static Window SearchWindow(Stream stream, string filter, int startLine, CancellationToken cancellationToken)
        {
            var window = new Window();
            int lineNumber = 0;
            long scanned = 0;
            long shownChars = 0;

            using (var reader = new BoundedLineReader(new StreamReader(stream, Encoding.UTF8, true, 4096, leaveOpen: true), MaxSearchedLineChars))
            {
                BoundedLine line;
                while ((line = reader.ReadLine()) != null)
                {
                    lineNumber++;

                    if (lineNumber < startLine)
                    {
                        if ((lineNumber & 0x3FF) == 0)
                            cancellationToken.ThrowIfCancellationRequested();
                        continue;
                    }

                    scanned += line.Length + 2;

                    if (line.Text.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        if (window.Lines.Count >= MaxFilterMatches || !TryAdd(window, lineNumber, line, ref shownChars))
                        {
                            window.HasMore = true;
                            break;
                        }
                    }

                    if (scanned >= MaxFilterScanBytes)
                    {
                        window.HasMore = !IsAtEnd(reader);
                        break;
                    }

                    if ((lineNumber & 0x3FF) == 0)
                        cancellationToken.ThrowIfCancellationRequested();
                }
            }

            return window;
        }

        /// <summary>True when the file has no more lines; a stream that cannot answer counts as read to its end.</summary>
        private static bool IsAtEnd(BoundedLineReader reader)
        {
            try
            {
                return reader.EndOfStream;
            }
            catch (IOException)
            {
                return true;
            }
        }

        /// <summary>Size and write time of a file, or false when the file vanished meanwhile, as a rotating log does.</summary>
        private static bool TryGetFileInfo(string path, out long sizeBytes, out DateTime modifiedUtc)
        {
            sizeBytes = 0;
            modifiedUtc = default(DateTime);

            try
            {
                var info = new FileInfo(path);
                sizeBytes = info.Length;
                modifiedUtc = info.LastWriteTimeUtc;
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>Adds a line cut to <see cref="MaxShownLineChars"/>; false, without adding, when the answer would pass <see cref="MaxResponseChars"/>.</summary>
        private static bool TryAdd(Window window, int lineNumber, BoundedLine line, ref long shownChars)
        {
            string text = line.Length > MaxShownLineChars
                ? line.Text.Substring(0, MaxShownLineChars) + $" ...[+{line.Length - MaxShownLineChars} chars]"
                : line.Text;

            if (window.Lines.Count > 0 && shownChars + text.Length > MaxResponseChars)
                return false;

            shownChars += text.Length;
            window.Lines.Add(new object[] { lineNumber, text });
            return true;
        }

        private static object Failure(string message) => new TextResponse { Success = false, ErrorMessage = message, Lines = new List<object[]>() };

        private static object ListFailure(string message) => new ListResponse { Success = false, ErrorMessage = message, Scripts = new List<ScriptEntry>() };

        private sealed class Window
        {
            public List<object[]> Lines { get; } = new List<object[]>();

            public int? TotalLines { get; set; }

            public bool HasMore { get; set; }
        }

        /// <summary>Answer of <c>list_scripts</c>.</summary>
        public sealed class ListResponse
        {
            [JsonProperty("success")]
            public bool Success { get; set; }

            /// <summary>False when no scripts folder is set in the Scripts settings; the model then uses inline code.</summary>
            [JsonProperty("configured", DefaultValueHandling = DefaultValueHandling.Ignore)]
            public bool Configured { get; set; }

            /// <summary>The configured setting as it stands, so the model knows where the names below live.</summary>
            [JsonProperty("folder", NullValueHandling = NullValueHandling.Ignore)]
            public string Folder { get; set; }

            [JsonProperty("scripts", NullValueHandling = NullValueHandling.Ignore)]
            public List<ScriptEntry> Scripts { get; set; }

            /// <summary>True when the folder holds more scripts than the answer lists.</summary>
            [JsonProperty("truncated", DefaultValueHandling = DefaultValueHandling.Ignore)]
            public bool Truncated { get; set; }

            [JsonProperty("note", NullValueHandling = NullValueHandling.Ignore)]
            public string Note { get; set; }

            [JsonProperty("error_message", NullValueHandling = NullValueHandling.Ignore)]
            public string ErrorMessage { get; set; }
        }

        /// <summary>One saved script of <c>list_scripts</c>.</summary>
        public sealed class ScriptEntry
        {
            [JsonProperty("name")]
            public string Name { get; set; }

            [JsonProperty("size_bytes")]
            public long SizeBytes { get; set; }

            [JsonProperty("modified_utc")]
            public DateTime ModifiedUtc { get; set; }

            [JsonProperty("summary", NullValueHandling = NullValueHandling.Ignore)]
            public string Summary { get; set; }
        }

        /// <summary>Answer of <c>list_scratch</c>.</summary>
        public sealed class ScratchResponse
        {
            [JsonProperty("success")]
            public bool Success { get; set; }

            [JsonProperty("files", NullValueHandling = NullValueHandling.Ignore)]
            public List<ScratchEntry> Files { get; set; }

            [JsonProperty("error_message", NullValueHandling = NullValueHandling.Ignore)]
            public string ErrorMessage { get; set; }
        }

        /// <summary>One scratch file of <c>list_scratch</c>.</summary>
        public sealed class ScratchEntry
        {
            [JsonProperty("name")]
            public string Name { get; set; }

            [JsonProperty("size_bytes")]
            public long SizeBytes { get; set; }

            [JsonProperty("modified_utc")]
            public DateTime ModifiedUtc { get; set; }
        }

        /// <summary>Answer of <c>list_folders</c>: the read-only folders of the settings and what is in them.</summary>
        public sealed class FoldersResponse
        {
            [JsonProperty("success")]
            public bool Success { get; set; }

            [JsonProperty("folders", NullValueHandling = NullValueHandling.Ignore)]
            public List<FolderEntry> Folders { get; set; }

            /// <summary>Set when no read folder is configured, so the model knows why the list is empty.</summary>
            [JsonProperty("note", NullValueHandling = NullValueHandling.Ignore)]
            public string Note { get; set; }

            [JsonProperty("error_message", NullValueHandling = NullValueHandling.Ignore)]
            public string ErrorMessage { get; set; }
        }

        /// <summary>One read folder of <c>list_folders</c>; a folder that is not on this computer carries its alias, description and <c>error</c> only.</summary>
        public sealed class FolderEntry
        {
            [JsonProperty("alias")]
            public string Alias { get; set; }

            /// <summary>What the folder holds: the description of the settings or the built-in one of an LMLocalChat folder; null when neither is known.</summary>
            [JsonProperty("description", NullValueHandling = NullValueHandling.Ignore)]
            public string Description { get; set; }

            /// <summary>Number of files, or <c>10000+</c> when the folder holds more than the counting limit.</summary>
            [JsonProperty("files", NullValueHandling = NullValueHandling.Ignore)]
            public object Files { get; set; }

            /// <summary>UTC date of the newest file, yyyy-MM-dd.</summary>
            [JsonProperty("newest", NullValueHandling = NullValueHandling.Ignore)]
            public string Newest { get; set; }

            /// <summary>File types by extension, the most frequent first, up to five.</summary>
            [JsonProperty("types", NullValueHandling = NullValueHandling.Ignore)]
            public Dictionary<string, int> Types { get; set; }

            /// <summary>Up to three newest files, relative to the folder.</summary>
            [JsonProperty("examples", NullValueHandling = NullValueHandling.Ignore)]
            public List<string> Examples { get; set; }

            /// <summary><c>missing</c> when the folder does not exist on this computer.</summary>
            [JsonProperty("error", NullValueHandling = NullValueHandling.Ignore)]
            public string Error { get; set; }
        }

        /// <summary>Answer of <c>get_script</c> and <c>read_scratch</c>: [line, text] pairs.</summary>
        public sealed class TextResponse
        {
            [JsonProperty("success")]
            public bool Success { get; set; }

            [JsonProperty("name", NullValueHandling = NullValueHandling.Ignore)]
            public string Name { get; set; }

            [JsonProperty("total_lines", NullValueHandling = NullValueHandling.Ignore)]
            public int? TotalLines { get; set; }

            /// <summary>Set by a filtered read; <see cref="Lines"/> then holds the matching lines only.</summary>
            [JsonProperty("total_matches", NullValueHandling = NullValueHandling.Ignore)]
            public int? TotalMatches { get; set; }

            [JsonProperty("has_more")]
            public bool HasMore { get; set; }

            [JsonProperty("lines")]
            public List<object[]> Lines { get; set; }

            [JsonProperty("error_message", NullValueHandling = NullValueHandling.Ignore)]
            public string ErrorMessage { get; set; }
        }
    }
}
