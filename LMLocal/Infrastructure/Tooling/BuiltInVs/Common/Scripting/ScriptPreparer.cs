using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Git.Operations;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using Newtonsoft.Json;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting
{
    /// <summary>A script ready to run, or the reason it cannot run; the same object serves the approval card and the run.</summary>
    internal sealed class PreparedScript
    {
        /// <summary>The C# text: <c>code</c> as sent, or the contents of the <c>path</c> file.</summary>
        public string Code { get; set; }

        /// <summary>Path of a saved script inside the scripts folder; null for inline code.</summary>
        public string Path { get; set; }

        public List<string> Args { get; set; } = new List<string>();

        /// <summary>Where the code is saved after a successful run (a path inside the scripts folder); null when nothing is saved.</summary>
        public string SaveAs { get; set; }

        /// <summary>Full path of <see cref="SaveAs"/>.</summary>
        public string SaveAsFullPath { get; set; }

        /// <summary>The <see cref="SaveAs"/> file exists and is replaced.</summary>
        public bool SaveAsExists { get; set; }

        public ScriptCompilationResult Compilation { get; set; }

        public IReadOnlyList<ScriptNotAllowed> NotAllowed { get; set; } = new ScriptNotAllowed[0];

        /// <summary>A problem with the arguments or the file, before any compilation.</summary>
        public string ArgumentError { get; set; }

        public bool IsRunnable => ArgumentError == null && Compilation != null && Compilation.Success && NotAllowed.Count == 0;

        /// <summary>The tool's answer for a script that cannot run: argument error, compile errors or forbidden symbols.</summary>
        public RunCSharpScriptResponse ToFailureResponse()
        {
            var response = new RunCSharpScriptResponse { Success = false, ErrorMessage = ArgumentError };

            if (Compilation != null && !Compilation.Success)
            {
                response.CompileErrors = Compilation.Errors
                    .Take(20)
                    .Select(e => new RunCSharpScriptResponse.LineMessage { Line = e.Line, Message = e.Id + ": " + e.Message })
                    .ToList();
                response.ErrorMessage = "The script does not compile.";
            }
            else if (NotAllowed.Count > 0)
            {
                response.NotAllowed = NotAllowed
                    .Select(n => new RunCSharpScriptResponse.LineSymbol { Line = n.Line, Symbol = n.Symbol })
                    .ToList();
                response.ErrorMessage = "The script uses members the sandbox does not allow; rewrite those lines with the allowed API.";
            }

            return response;
        }
    }

    /// <summary>
    /// Reads the tool arguments, loads a saved script, compiles and checks it. The last results are cached by the hash of the
    /// code and arguments, so the check before the approval card and the run itself compile once.
    /// </summary>
    internal sealed class ScriptPreparer
    {
        internal const int MaxArgs = 32;
        private const int CacheSize = 32;

        private readonly IScriptCompiler _compiler;
        private readonly ScriptAllowListChecker _checker;
        private readonly LinkedList<KeyValuePair<string, PreparedScript>> _cache = new LinkedList<KeyValuePair<string, PreparedScript>>();
        private readonly object _sync = new object();
        private readonly Dictionary<string, string> _checkedSavedCode = new Dictionary<string, string>(StringComparer.Ordinal);

        public ScriptPreparer(IScriptCompiler compiler = null, ScriptAllowListChecker checker = null)
        {
            _compiler = compiler ?? new ScriptCompiler();
            _checker = checker ?? new ScriptAllowListChecker();
        }

        /// <summary>
        /// The check before the approval card: the code of a saved script is remembered, so <see cref="PrepareForRun"/> can refuse
        /// a file changed between the card and the run.
        /// </summary>
        public PreparedScript PrepareForApproval(string argumentsJson, ScriptsConfigFile config, string solutionDirectory)
        {
            PreparedScript script = PrepareFromJson(argumentsJson, config, solutionDirectory);
            if (!script.IsRunnable || script.Path == null)
                return script;

            lock (_sync)
            {
                if (_checkedSavedCode.Count >= CacheSize)
                    _checkedSavedCode.Clear();
                _checkedSavedCode[RunKey(script)] = Hash(script.Code);
            }

            return script;
        }

        /// <summary>The run: a saved script whose code is not the code checked before the card is refused, and nothing runs.</summary>
        public PreparedScript PrepareForRun(Dictionary<string, object> parameters, ScriptsConfigFile config, string solutionDirectory)
        {
            PreparedScript script = Prepare(parameters, config, solutionDirectory);
            if (script.Path == null || script.Code == null)
                return script;

            string key = RunKey(script);
            string checkedHash;
            lock (_sync)
            {
                if (_checkedSavedCode.TryGetValue(key, out checkedHash))
                    _checkedSavedCode.Remove(key);
            }

            if (checkedHash != null && !string.Equals(checkedHash, Hash(script.Code), StringComparison.Ordinal))
            {
                return new PreparedScript
                {
                    ArgumentError = $"'{script.Path}' changed after it was checked for this call, so nothing ran; call run_csharp_script again to run the current file.",
                    Path = script.Path,
                    Args = script.Args
                };
            }

            return script;
        }

        /// <summary>Prepares the call from its arguments as the model sent them (JSON).</summary>
        public PreparedScript PrepareFromJson(string argumentsJson, ScriptsConfigFile config, string solutionDirectory)
        {
            Dictionary<string, object> parameters;
            try
            {
                parameters = string.IsNullOrWhiteSpace(argumentsJson)
                    ? new Dictionary<string, object>()
                    : JsonConvert.DeserializeObject<Dictionary<string, object>>(argumentsJson) ?? new Dictionary<string, object>();
            }
            catch (JsonException ex)
            {
                return new PreparedScript { ArgumentError = "The arguments are not valid JSON: " + ex.Message };
            }

            return Prepare(parameters, config, solutionDirectory);
        }

        public PreparedScript Prepare(Dictionary<string, object> parameters, ScriptsConfigFile config, string solutionDirectory)
        {
            string code = GitParams.GetString(parameters, "code");
            string path = GitParams.GetString(parameters, "path");
            List<string> args = GitParams.GetStringArray(parameters, "args", out string argsError);

            if (argsError != null)
                return new PreparedScript { ArgumentError = argsError };

            if (args.Count > MaxArgs)
                return new PreparedScript { ArgumentError = $"At most {MaxArgs} args are allowed; {args.Count} were passed." };

            bool hasCode = !string.IsNullOrWhiteSpace(code);
            bool hasPath = !string.IsNullOrWhiteSpace(path);

            if (hasCode == hasPath)
                return new PreparedScript { ArgumentError = "Pass exactly one of 'code' (the script text) or 'path' (a saved .cs script)." };

            string saveAs = GitParams.GetString(parameters, "save_as");
            string saveAsFullPath = null;
            bool saveAsExists = false;
            if (!string.IsNullOrWhiteSpace(saveAs))
            {
                if (hasPath)
                    return new PreparedScript { ArgumentError = "'save_as' saves inline 'code'; a script run by 'path' is already saved.", Path = path, Args = args };

                string saveError = ResolveSaveTarget(saveAs, config, solutionDirectory, out saveAs, out saveAsFullPath, out saveAsExists);
                if (saveError != null)
                    return new PreparedScript { ArgumentError = saveError, Args = args };
            }
            else
            {
                saveAs = null;
            }

            if (hasPath)
            {
                string loadError = LoadScriptFile(path, config, solutionDirectory, out code, out string relative);
                if (loadError != null)
                    return new PreparedScript { ArgumentError = loadError, Path = path, Args = args };
                path = relative;
            }

            if (code.Length > ScriptCompiler.MaxCodeLength)
                return new PreparedScript { ArgumentError = $"The script is longer than {ScriptCompiler.MaxCodeLength} characters.", Path = path, Args = args };

            PreparedScript prepared = GetOrCompile(code);
            return new PreparedScript
            {
                Code = code,
                Path = path,
                Args = args,
                SaveAs = saveAs,
                SaveAsFullPath = saveAsFullPath,
                SaveAsExists = saveAsExists,
                Compilation = prepared.Compilation,
                NotAllowed = prepared.NotAllowed
            };
        }

        /// <summary>The file inline code is saved to after a successful run; checked before the card, so a bad name never reaches a run.</summary>
        private static string ResolveSaveTarget(string saveAs, ScriptsConfigFile config, string solutionDirectory, out string normalizedName, out string fullPath, out bool exists)
        {
            normalizedName = null;
            fullPath = null;
            exists = false;

            string configured = (config.ScriptFolder ?? string.Empty).Trim();
            if (configured.Length == 0)
                return "No saved scripts folder is configured in the C# Scripts settings, so 'save_as' has nowhere to save; run without 'save_as'.";

            string folder = ScriptLibrary.ResolveFolderForWrite(configured, solutionDirectory, out string folderError);
            if (folderError != null)
                return folderError;

            fullPath = ScriptLibrary.ResolveScriptForWrite(folder, saveAs, out normalizedName, out exists, out string error);
            return error;
        }

        /// <summary>A saved script: a <c>.cs</c> file inside the configured scripts folder.</summary>
        private static string LoadScriptFile(string path, ScriptsConfigFile config, string solutionDirectory, out string code, out string relative)
        {
            code = null;
            relative = path;

            string configured = (config.ScriptFolder ?? string.Empty).Trim();
            if (configured.Length == 0)
                return "No saved scripts folder is configured in the C# Scripts settings; pass inline 'code' or configure a scripts folder.";

            string folder = ScriptLibrary.ResolveFolder(configured, solutionDirectory, out string folderError);
            if (folderError != null)
                return folderError;

            if (folder == null)
                return $"The saved scripts folder '{configured}' was not found in the open solution.";

            FileStream stream = ScriptLibrary.OpenScript(folder, path, out string normalizedName, out string openError);
            if (stream == null)
                return openError;

            long size = stream.Length;
            if (size > (long)ScriptCompiler.MaxCodeLength * 3 + 3)
            {
                stream.Dispose();
                return $"'{path}' is {size} bytes; a script is limited to {ScriptCompiler.MaxCodeLength} characters.";
            }

            using (stream)
            using (var reader = new StreamReader(stream, Encoding.UTF8, true))
            {
                try
                {
                    code = reader.ReadToEnd();
                }
                catch (IOException ex)
                {
                    return $"'{path}' cannot be read: {ex.Message}";
                }
            }

            relative = normalizedName;
            return null;
        }

        private PreparedScript GetOrCompile(string code)
        {
            string key = Hash(code);

            lock (_sync)
            {
                for (LinkedListNode<KeyValuePair<string, PreparedScript>> node = _cache.First; node != null; node = node.Next)
                {
                    if (node.Value.Key != key)
                        continue;
                    _cache.Remove(node);
                    _cache.AddFirst(node);
                    return node.Value.Value;
                }
            }

            ScriptCompilationResult compilation = _compiler.Compile(code);
            IReadOnlyList<ScriptNotAllowed> notAllowed = compilation.Success ? _checker.Check(compilation) : new ScriptNotAllowed[0];
            var prepared = new PreparedScript { Code = code, Compilation = compilation, NotAllowed = notAllowed };

            lock (_sync)
            {
                _cache.AddFirst(new KeyValuePair<string, PreparedScript>(key, prepared));
                while (_cache.Count > CacheSize)
                    _cache.RemoveLast();
            }

            return prepared;
        }

        private static string RunKey(PreparedScript script)
        {
            return script.Path.ToLowerInvariant() + "\u0001" + string.Join("\u0001", script.Args ?? new List<string>());
        }

        private static string Hash(string code)
        {
            using (SHA256 sha = SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(code)));
        }
    }
}
