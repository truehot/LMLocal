using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Git.Operations;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Parameters;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting
{
    /// <summary>A script ready to run or save, or the reason it cannot; the same object serves the approval card and the call itself.</summary>
    internal sealed class PreparedScript
    {
        /// <summary>One of <see cref="ScriptPreparer.RunAction"/>, <see cref="ScriptPreparer.RunAndSaveAction"/> or <see cref="ScriptPreparer.SaveAction"/>.</summary>
        public string Action { get; set; }

        /// <summary>The C# text: <c>code</c> as sent, or the contents of the <c>path</c> file.</summary>
        public string Code { get; set; }

        /// <summary>Path of a saved script inside the scripts folder that is run; null for inline code.</summary>
        public string Path { get; set; }

        /// <summary>Values the script runs with: the header defaults of the positions the call left out are already filled in.</summary>
        public List<string> Args { get; set; } = new List<string>();

        /// <summary>Destination of a run-and-save or save call (a path inside the scripts folder); null when nothing is written.</summary>
        public string SaveAs { get; set; }

        /// <summary>Full path of <see cref="SaveAs"/>.</summary>
        public string SaveAsFullPath { get; set; }

        /// <summary>The <see cref="SaveAs"/> file exists and is replaced.</summary>
        public bool SaveAsExists { get; set; }

        /// <summary>The code is only checked and written, so no sandbox, broker or script process starts.</summary>
        public bool SaveOnly => string.Equals(Action, ScriptPreparer.SaveAction, StringComparison.Ordinal);

        public ScriptCompilationResult Compilation { get; set; }

        public IReadOnlyList<ScriptNotAllowed> NotAllowed { get; set; } = new ScriptNotAllowed[0];

        /// <summary>A problem with the action, the arguments, the header or the file, before any compilation.</summary>
        public string ArgumentError { get; set; }

        public bool IsRunnable => ArgumentError == null && Compilation != null && Compilation.Success && NotAllowed.Count == 0;

        /// <summary>The tool's answer for a script that cannot run: action and argument errors, compile errors or forbidden symbols.</summary>
        public RunCSharpScriptResponse ToFailureResponse()
        {
            var response = new RunCSharpScriptResponse { Success = false, Action = Action, ErrorMessage = ArgumentError };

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
    /// Reads the tool arguments, loads a saved script, checks its header and the values of the call, compiles and checks it. The last
    /// compilations are cached by the hash of the code, so the check before the approval card and the call itself compile once.
    /// </summary>
    internal sealed class ScriptPreparer
    {
        internal const string ActionParameter = "action";
        internal const string CodeParameter = "code";
        internal const string PathParameter = "path";
        internal const string ArgsParameter = "args";

        internal const string RunAction = "run";
        internal const string RunAndSaveAction = "run_and_save";
        internal const string SaveAction = "save";

        /// <summary>The values <c>action</c> accepts; a call always names one, so a typo can never run or write anything.</summary>
        internal static readonly string[] Actions = { RunAction, RunAndSaveAction, SaveAction };

        internal const int MaxArgs = ScriptArguments.MaxCount;

        private const int CacheSize = 32;

        /// <summary>A string argument shaped like a date stays a string.</summary>
        private static readonly JsonSerializerSettings ArgumentsSettings = new JsonSerializerSettings { DateParseHandling = DateParseHandling.None };

        private readonly IScriptCompiler _compiler;
        private readonly ScriptAllowListChecker _checker;
        private readonly LinkedList<KeyValuePair<string, PreparedScript>> _cache = new LinkedList<KeyValuePair<string, PreparedScript>>();
        private readonly object _sync = new object();
        private readonly Dictionary<string, CheckedCall> _checkedCalls = new Dictionary<string, CheckedCall>(StringComparer.Ordinal);

        public ScriptPreparer(IScriptCompiler compiler = null, ScriptAllowListChecker checker = null)
        {
            _compiler = compiler ?? new ScriptCompiler();
            _checker = checker ?? new ScriptAllowListChecker();
        }

        /// <summary>
        /// The check before the approval card: the code and the script model are remembered, so <see cref="PrepareForRun"/> can
        /// refuse a file or a model connection changed between the card and the run.
        /// </summary>
        public PreparedScript PrepareForApproval(string argumentsJson, ScriptsConfigFile config, string solutionDirectory)
        {
            PreparedScript script = PrepareFromJson(argumentsJson, config, solutionDirectory);
            if (!script.IsRunnable || script.SaveOnly)
                return script;

            var checkedCall = new CheckedCall(Hash(script.Code), ModelConnection(config));
            lock (_sync)
            {
                if (_checkedCalls.Count >= CacheSize)
                    _checkedCalls.Clear();
                _checkedCalls[RunKey(script)] = checkedCall;
            }

            return script;
        }

        /// <summary>The run: a saved script whose code changed after the card, or a call whose script model changed, is refused, and nothing runs.</summary>
        public PreparedScript PrepareForRun(Dictionary<string, object> parameters, ScriptsConfigFile config, string solutionDirectory)
        {
            PreparedScript script = Prepare(parameters, config, solutionDirectory);
            if (script.Code == null || script.SaveOnly)
                return script;

            string key = RunKey(script);
            CheckedCall checkedCall;
            lock (_sync)
            {
                if (_checkedCalls.TryGetValue(key, out checkedCall))
                    _checkedCalls.Remove(key);
            }

            if (checkedCall == null)
                return script;

            if (!string.Equals(checkedCall.CodeHash, Hash(script.Code), StringComparison.Ordinal))
                return Refused(script, $"'{script.Path}' changed after it was checked for this call, so nothing ran; call csharp_script again to run the current file.");

            if (!string.Equals(checkedCall.ModelConnection, ModelConnection(config), StringComparison.Ordinal))
                return Refused(script, "The script model in the C# Scripts settings changed after this call was checked, so nothing ran; call csharp_script again to run it with the current model.");

            return script;
        }

        private static PreparedScript Refused(PreparedScript script, string error)
        {
            return new PreparedScript
            {
                Action = script.Action,
                ArgumentError = error,
                Path = script.Path,
                Args = script.Args
            };
        }

        /// <summary>The model connection the card stands for; empty while model calls are off. The key is left out: a renewed key sends the data to the same place.</summary>
        private static string ModelConnection(ScriptsConfigFile config)
        {
            if (config?.EnableModelCalls != true || config.Model == null)
                return string.Empty;

            return string.Join("\u0001", config.Model.ProviderType, config.Model.BaseUrl, config.Model.ModelId);
        }

        /// <summary>Prepares the call from its arguments as the model sent them (JSON).</summary>
        public PreparedScript PrepareFromJson(string argumentsJson, ScriptsConfigFile config, string solutionDirectory)
        {
            Dictionary<string, object> parameters;
            try
            {
                parameters = string.IsNullOrWhiteSpace(argumentsJson)
                    ? new Dictionary<string, object>()
                    : JsonConvert.DeserializeObject<Dictionary<string, object>>(argumentsJson, ArgumentsSettings) ?? new Dictionary<string, object>();
            }
            catch (JsonException ex)
            {
                return new PreparedScript { ArgumentError = "The arguments are not valid JSON: " + ex.Message };
            }

            return Prepare(parameters, config, solutionDirectory);
        }

        public PreparedScript Prepare(Dictionary<string, object> parameters, ScriptsConfigFile config, string solutionDirectory)
        {
            parameters = parameters ?? new Dictionary<string, object>();

            string legacy = LegacyFieldProblem(parameters);
            if (legacy != null)
                return new PreparedScript { ArgumentError = legacy };

            string actionError = ReadAction(parameters, out string action);
            if (actionError != null)
                return new PreparedScript { ArgumentError = actionError };

            bool writes = !string.Equals(action, RunAction, StringComparison.Ordinal);
            bool saveOnly = string.Equals(action, SaveAction, StringComparison.Ordinal);

            string code = GitParams.GetString(parameters, CodeParameter);
            string path = GitParams.GetString(parameters, PathParameter);
            bool hasCode = !string.IsNullOrWhiteSpace(code);
            bool hasPath = !string.IsNullOrWhiteSpace(path);

            if (writes)
            {
                if (!hasPath)
                    return Failure(action, null, $"'{action}' needs 'path': a .cs path inside the saved scripts folder, such as 'count-lines.cs'.");

                if (!hasCode)
                    return Failure(action, path, $"'{action}' writes 'code' to 'path': pass the script text in 'code' and its destination in 'path'.");

                if (saveOnly && HasArguments(parameters))
                    return Failure(action, path, "'save' only checks and writes the script, so 'args' has nothing to fill; pass the values when you run it.");
            }
            else if (hasCode == hasPath)
            {
                return Failure(
                    action,
                    path,
                    hasCode
                        ? "For 'run' pass exactly one field: 'code' or 'path'. To run the code and keep it as a script, choose 'run_and_save'."
                        : "For 'run' pass exactly one field: 'code' (the script text) or 'path' (a saved .cs script).");
            }

            string sourceCode = code;
            string sourcePath = hasPath && !writes ? path : null;

            if (sourcePath != null)
            {
                string loadError = LoadScriptFile(sourcePath, config, solutionDirectory, out sourceCode, out string relative);
                if (loadError != null)
                    return Failure(action, sourcePath, loadError);

                sourcePath = relative;
            }

            if (string.IsNullOrWhiteSpace(sourceCode))
                return Failure(action, sourcePath, "The script is empty.");

            if (sourceCode.Length > ScriptCompiler.MaxCodeLength)
                return Failure(action, sourcePath, $"The script is longer than {ScriptCompiler.MaxCodeLength} characters.");

            ScriptHeader header = ScriptMetadataParser.Read(sourceCode);
            string sourceName = sourcePath ?? path;
            if (header.Error != null)
                return Failure(action, sourceName, DescribeHeaderError(sourceName, header), sourceCode);

            if (writes && !header.HasMetadata)
            {
                return Failure(
                    action,
                    path,
                    $"'{path}' has no header: a saved script starts with a /// <summary> line and one <param> per argument; script_files action 'get_api' section 'authoring' shows the template.",
                    sourceCode);
            }

            string saveAs = null;
            string saveAsFullPath = null;
            bool saveAsExists = false;
            if (writes)
            {
                string saveError = ResolveSaveTarget(path, config, solutionDirectory, out saveAs, out saveAsFullPath, out saveAsExists);
                if (saveError != null)
                    return Failure(action, path, saveError, sourceCode);
            }

            List<string> args = new List<string>();
            if (!saveOnly)
            {
                string argsError = ReadArguments(parameters, header, out args);
                if (argsError != null)
                    return Failure(action, sourcePath, argsError, sourceCode);
            }

            PreparedScript compiled = GetOrCompile(sourceCode);

            return new PreparedScript
            {
                Action = action,
                Code = sourceCode,
                Path = sourcePath,
                Args = args,
                SaveAs = saveAs,
                SaveAsFullPath = saveAsFullPath,
                SaveAsExists = saveAsExists,
                Compilation = compiled.Compilation,
                NotAllowed = compiled.NotAllowed
            };
        }

        /// <summary>The action of the call; a missing or unknown one is reported before anything else happens.</summary>
        private static string ReadAction(Dictionary<string, object> parameters, out string action)
        {
            action = GitParams.GetEnum(parameters, ActionParameter, null, Actions, out string error);
            if (error != null)
                return error;

            if (action == null)
                return $"'{ActionParameter}' is required: 'run' (with 'code' or 'path'), 'run_and_save' (with 'code' and its destination in 'path') or 'save' (with 'code' and 'path').";

            return null;
        }

        /// <summary>The fields of the previous interface, refused with where they went: 'save_as' is now the destination of 'run_and_save'.</summary>
        private static string LegacyFieldProblem(Dictionary<string, object> parameters)
        {
            if (!HasValue(parameters, "save_as") && !HasValue(parameters, "save_only"))
                return null;

            return "'save_as' and 'save_only' are gone: pass action 'run_and_save' and the destination file in 'path', or action 'save' to write the code without running it.";
        }

        /// <summary>The values of the call: checked against the header when there is one, trimmed as before for an older script without a header.</summary>
        private static string ReadArguments(Dictionary<string, object> parameters, ScriptHeader header, out List<string> args)
        {
            args = new List<string>();

            if (!header.HasMetadata)
            {
                args = GitParams.GetStringArray(parameters, ArgsParameter, out string legacyError, scalarsAsText: true);
                if (legacyError != null)
                    return legacyError;

                if (args.Count > MaxArgs)
                    return $"At most {MaxArgs} args are allowed; {args.Count} were passed.";

                return null;
            }

            string rawError = ReadRawArguments(parameters, out List<string> raw);
            if (rawError != null)
                return rawError;

            if (!ScriptArguments.TryBind(header.Metadata, raw, out args, out string bindError))
                return bindError;

            return null;
        }

        /// <summary>Arguments exactly as sent, spaces and empty strings included, so a position never shifts; a null, a number or a boolean is refused.</summary>
        private static string ReadRawArguments(Dictionary<string, object> parameters, out List<string> args)
        {
            args = new List<string>();

            if (!parameters.TryGetValue(ArgsParameter, out object value) || ToolParameter.IsMissing(value))
                return null;

            if (value is string || (value is JValue single && single.Type == JTokenType.String))
                return "'args' must be an array of strings, not a single string.";

            var items = ToolParameter.IsArray(value) ? (IEnumerable)value : null;
            if (items == null)
                return "'args' must be an array of strings.";

            int index = 0;
            foreach (object item in items)
            {
                object raw = item is JValue jValue ? jValue.Value : item;

                if (raw == null)
                    return $"Argument {index} is null; pass a string, or leave the position out to use the default.";

                if (!(raw is string text))
                    return $"Argument {index} must be a string: values are passed as text, even when the header declares an integer or a boolean.";

                args.Add(text);
                index++;
            }

            if (args.Count > MaxArgs)
                return $"At most {MaxArgs} args are allowed; {args.Count} were passed.";

            return null;
        }

        private static string DescribeHeaderError(string name, ScriptHeader header)
        {
            string where = string.IsNullOrEmpty(name) ? "The header of the code" : $"'{name}'";
            string line = header.ErrorLine > 0 ? $" at line {header.ErrorLine}" : string.Empty;
            return $"{where}{line}: {header.Error}";
        }

        /// <summary>The file a script is written to; checked before the card, so a bad name never reaches a run.</summary>
        private static string ResolveSaveTarget(string destination, ScriptsConfigFile config, string solutionDirectory, out string normalizedName, out string fullPath, out bool exists)
        {
            normalizedName = null;
            fullPath = null;
            exists = false;

            string configured = (config.ScriptFolder ?? string.Empty).Trim();
            if (configured.Length == 0)
                return "No saved scripts folder is configured in the C# Scripts settings, so a script cannot be saved; run the code without saving it.";

            string folder = ScriptLibrary.ResolveFolderForWrite(configured, solutionDirectory, out string folderError);
            if (folderError != null)
                return folderError;

            fullPath = ScriptLibrary.ResolveScriptForWrite(folder, destination, out normalizedName, out exists, out string error);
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
                return $"The saved scripts folder '{configured}' was not found in the open workspace.";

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

        private static bool HasValue(Dictionary<string, object> parameters, string name)
        {
            if (!parameters.TryGetValue(name, out object value) || value == null)
                return false;

            if (value is JValue jValue)
                return jValue.Type != JTokenType.Null && jValue.Type != JTokenType.Undefined;

            return !(value is string text) || !string.IsNullOrWhiteSpace(text);
        }

        /// <summary>True when the call carries at least one value, so an empty array does not count as arguments.</summary>
        private static bool HasArguments(Dictionary<string, object> parameters)
        {
            if (!HasValue(parameters, ArgsParameter))
                return false;

            object value = parameters[ArgsParameter];
            if (value is string)
                return true;

            if (!(value is IEnumerable items))
                return true;

            foreach (object item in items)
            {
                if (item != null)
                    return true;
            }

            return false;
        }

        private static PreparedScript Failure(string action, string path, string message, string code = null)
        {
            return new PreparedScript { Action = action, Path = path, Code = code, ArgumentError = message };
        }

        /// <summary>Names one call: the file of a saved script or the hash of inline code, and the values it runs with.</summary>
        private static string RunKey(PreparedScript script)
        {
            string source = script.Path == null ? "\u0002" + Hash(script.Code) : script.Path.ToLowerInvariant();
            return source + "\u0001" + string.Join("\u0001", script.Args ?? new List<string>());
        }

        private static string Hash(string code)
        {
            using (SHA256 sha = SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(code)));
        }

        /// <summary>What the approval card of one call was shown for.</summary>
        private sealed class CheckedCall
        {
            public CheckedCall(string codeHash, string modelConnection)
            {
                CodeHash = codeHash;
                ModelConnection = modelConnection;
            }

            public string CodeHash { get; }

            public string ModelConnection { get; }
        }
    }
}
