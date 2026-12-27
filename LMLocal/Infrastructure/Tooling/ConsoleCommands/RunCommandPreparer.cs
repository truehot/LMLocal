using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Parameters;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.Tooling.ConsoleCommands
{
    /// <summary>A command ready to run, or the reason it cannot; the check before the card and the run each prepare their own from the same arguments.</summary>
    internal sealed class PreparedCommand
    {
        /// <summary>Program as the call names it: dotnet, npm or npx.</summary>
        public string Program { get; set; }

        /// <summary>Arguments of the call, one element per process argument.</summary>
        public IReadOnlyList<string> Arguments { get; set; } = new string[0];

        /// <summary>Full path of the folder the command runs in.</summary>
        public string WorkingDirectory { get; set; }

        /// <summary>Full path of the executable that starts: dotnet.exe or node.exe.</summary>
        public string ExecutablePath { get; set; }

        /// <summary>Arguments of the process, with the npm or npx script in front of the arguments of the call.</summary>
        public IReadOnlyList<string> ProcessArguments { get; set; } = new string[0];

        /// <summary>The command line the card shows.</summary>
        public string DisplayCommand { get; set; }

        /// <summary>Note the card shows under the command line, such as what npx does with a missing package; null when there is none.</summary>
        public string Note { get; set; }

        /// <summary>Why the command cannot run; null when it can.</summary>
        public string Error { get; set; }

        public bool IsValid => Error == null;
    }

    /// <summary>
    /// Reads the arguments of <c>run_command</c>, resolves the folder and finds dotnet.exe or node.exe with the npm script, so the check before the card and the run follow the same rules.
    /// </summary>
    internal sealed class RunCommandPreparer
    {
        internal const string ProgramParameter = "program";
        internal const string ArgsParameter = "args";
        internal const string WorkingDirectoryParameter = "working_directory";

        internal const string DotnetProgram = "dotnet";
        internal const string NpmProgram = "npm";
        internal const string NpxProgram = "npx";

        /// <summary>Most arguments one call may pass.</summary>
        internal const int MaxArguments = 64;

        /// <summary>What the card says about npx: without a terminal it installs a missing package without asking.</summary>
        internal const string NpxNote = "npx downloads and runs the package if it is not installed.";

        /// <summary>The same warning for <c>npm exec</c> and its short form <c>npm x</c>.</summary>
        internal const string NpmExecNote = "npm exec downloads and runs the package if it is not installed.";

        /// <summary>The same warning for <c>npm init &lt;name&gt;</c> and its other name <c>npm create</c>.</summary>
        internal const string NpmInitNote = "npm init and npm create download and run the create-* package if it is not installed.";

        /// <summary>Names npm accepts for <c>exec</c>, shortened ones included.</summary>
        private static readonly HashSet<string> NpmExecNames = new HashSet<string>(StringComparer.Ordinal) { "exec", "exe", "x" };

        /// <summary>Names npm accepts for <c>init</c>, shortened ones included.</summary>
        private static readonly HashSet<string> NpmInitNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "init", "ini", "innit", "inni", "inn", "create", "creat", "crea", "cre", "cr"
        };

        private static readonly JsonSerializerSettings ArgumentsSettings = new JsonSerializerSettings { DateParseHandling = DateParseHandling.None };

        private readonly Func<string, string> _findInPath;

        public RunCommandPreparer(Func<string, string> findInPath = null)
        {
            _findInPath = findInPath ?? ExecutablePath.FindInPath;
        }

        /// <summary>Prepares the call from its arguments as the model sent them (JSON).</summary>
        public PreparedCommand PrepareFromJson(string argumentsJson, string workspaceRoot)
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
                return Invalid("The arguments are not valid JSON: " + ex.Message);
            }

            return Prepare(parameters, workspaceRoot);
        }

        public PreparedCommand Prepare(Dictionary<string, object> parameters, string workspaceRoot)
        {
            parameters = parameters ?? new Dictionary<string, object>();

            string programError = ReadProgram(parameters, out string program);
            if (programError != null)
                return Invalid(programError);

            string argsError = ReadRawArguments(parameters, out List<string> args);
            if (argsError != null)
                return Invalid(argsError);

            string directoryError = ResolveWorkingDirectory(parameters, workspaceRoot, out string workingDirectory);
            if (directoryError != null)
                return Invalid(directoryError);

            string executableError = ResolveExecutable(program, args, out string executablePath, out List<string> processArguments);
            if (executableError != null)
                return Invalid(executableError);

            return new PreparedCommand
            {
                Program = program,
                Arguments = args,
                WorkingDirectory = workingDirectory,
                ExecutablePath = executablePath,
                ProcessArguments = processArguments,
                DisplayCommand = FormatDisplay(program, args),
                Note = DescribeDownload(program, args)
            };
        }

        /// <summary>
        /// The download warning of npx, npm exec and npm init; null for other commands. A first argument that is not an option is the
        /// npm command; after an option the command may be any argument up to <c>--</c>, so all of them are looked at.
        /// </summary>
        private static string DescribeDownload(string program, List<string> args)
        {
            if (string.Equals(program, NpxProgram, StringComparison.Ordinal))
                return NpxNote;

            if (!string.Equals(program, NpmProgram, StringComparison.Ordinal))
                return null;

            for (int i = 0; i < args.Count; i++)
            {
                if (args[i] == "--")
                    break;

                if (NpmExecNames.Contains(args[i]))
                    return NpmExecNote;

                if (NpmInitNames.Contains(args[i]) && HasPackageName(args, i + 1))
                    return NpmInitNote;

                if (i == 0 && !IsOption(args[i]))
                    break;
            }

            return null;
        }

        /// <summary>Plain <c>npm init</c> only writes package.json; with a name it downloads and runs a package.</summary>
        private static bool HasPackageName(List<string> args, int start)
        {
            for (int i = start; i < args.Count; i++)
            {
                if (!IsOption(args[i]))
                    return true;
            }

            return false;
        }

        private static bool IsOption(string arg)
        {
            return arg.StartsWith("-", StringComparison.Ordinal);
        }

        private static string ReadProgram(Dictionary<string, object> parameters, out string program)
        {
            program = null;
            if (!parameters.TryGetValue(ProgramParameter, out object value) || ToolParameter.IsMissing(value))
                return "'program' is required: 'dotnet', 'npm' or 'npx'.";

            if (!ToolParameter.TryParseString(value, out string text))
                return "'program' must be a string: 'dotnet', 'npm' or 'npx'.";

            string trimmed = text.Trim().ToLowerInvariant();
            if (trimmed != DotnetProgram && trimmed != NpmProgram && trimmed != NpxProgram)
                return $"'{text.Trim()}' cannot be run: 'program' must be 'dotnet', 'npm' or 'npx'.";

            program = trimmed;
            return null;
        }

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
                    return $"Argument {index} is null; pass a string, or leave the argument out.";

                if (!(raw is string text))
                    return $"Argument {index} must be a string; every argument is passed as text.";

                args.Add(text);
                index++;
            }

            if (args.Count > MaxArguments)
                return $"At most {MaxArguments} arguments are allowed; {args.Count} were passed.";

            return null;
        }

        private static string ResolveWorkingDirectory(Dictionary<string, object> parameters, string workspaceRoot, out string workingDirectory)
        {
            workingDirectory = null;

            string requested = null;
            if (parameters.TryGetValue(WorkingDirectoryParameter, out object value) && !ToolParameter.IsMissing(value))
            {
                if (!ToolParameter.TryParseString(value, out string text))
                    return "'working_directory' must be a string.";

                if (!string.IsNullOrWhiteSpace(text))
                    requested = text.Trim();
            }

            string root = string.IsNullOrWhiteSpace(workspaceRoot) ? null : workspaceRoot;

            try
            {
                if (requested == null)
                {
                    if (root == null)
                        return "No solution or folder is open, so there is no folder to run the command in; pass an absolute 'working_directory'.";

                    workingDirectory = Path.GetFullPath(root);
                }
                else if (Path.IsPathRooted(requested))
                {
                    workingDirectory = Path.GetFullPath(requested);
                }
                else
                {
                    if (root == null)
                        return "'working_directory' is relative, but no solution or folder is open to count it from; pass an absolute path.";

                    workingDirectory = Path.GetFullPath(Path.Combine(root, requested));
                }
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return $"The folder '{requested ?? root}' is not a valid path: {ex.Message}";
            }

            workingDirectory = DirectoryPath.TrimTrailingSeparators(workingDirectory);

            if (!Directory.Exists(workingDirectory))
                return $"The folder '{workingDirectory}' does not exist.";

            return null;
        }

        private string ResolveExecutable(string program, List<string> args, out string executablePath, out List<string> processArguments)
        {
            executablePath = null;
            processArguments = new List<string>();

            if (string.Equals(program, DotnetProgram, StringComparison.Ordinal))
            {
                executablePath = _findInPath("dotnet.exe");
                if (executablePath == null)
                    return "dotnet.exe was not found in PATH.";

                processArguments.AddRange(args);
                return null;
            }

            string nodePath = _findInPath("node.exe");
            if (nodePath == null)
                return "node.exe was not found in PATH; Node.js is needed to run npm and npx.";

            string cliName = string.Equals(program, NpmProgram, StringComparison.Ordinal) ? "npm-cli.js" : "npx-cli.js";
            string nodeDirectory = Path.GetDirectoryName(nodePath) ?? string.Empty;
            string cliPath = Path.Combine(nodeDirectory, "node_modules", "npm", "bin", cliName);
            if (!File.Exists(cliPath))
                return $"'{cliName}' was not found next to node.exe (expected '{cliPath}').";

            executablePath = nodePath;
            processArguments.Add(cliPath);
            processArguments.AddRange(args);
            return null;
        }

        private static string FormatDisplay(string program, IReadOnlyList<string> args)
        {
            var text = new StringBuilder(program);
            foreach (string arg in args)
                text.Append(' ').Append(FormatDisplayArgument(arg));

            return text.ToString();
        }

        private static string FormatDisplayArgument(string arg)
        {
            if (arg.Length == 0)
                return "\"\"";

            string visible = MakeVisible(arg);
            return arg.IndexOfAny(new[] { ' ', '\t', '\r', '\n', '"' }) < 0
                ? visible
                : "\"" + visible.Replace("\"", "\\\"") + "\"";
        }

        /// <summary>
        /// The text with line breaks, invisible characters, unusual spaces and characters that change the text direction written as
        /// their codes, so the card cannot look different from what runs.
        /// </summary>
        internal static string MakeVisible(string text)
        {
            var visible = new StringBuilder(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                int length = char.IsSurrogatePair(text, i) ? 2 : 1;
                bool hidden = IsHidden(text, i);
                for (int j = i; j < i + length; j++)
                {
                    if (hidden)
                        visible.Append("\\u").Append(((int)text[j]).ToString("X4", CultureInfo.InvariantCulture));
                    else
                        visible.Append(text[j]);
                }

                i += length - 1;
            }

            return visible.ToString();
        }

        private static bool IsHidden(string text, int index)
        {
            switch (CharUnicodeInfo.GetUnicodeCategory(text, index))
            {
                case UnicodeCategory.Control:
                case UnicodeCategory.Format:
                case UnicodeCategory.LineSeparator:
                case UnicodeCategory.ParagraphSeparator:
                case UnicodeCategory.Surrogate:
                    return true;
                case UnicodeCategory.SpaceSeparator:
                    return text[index] != ' ';
                default:
                    return false;
            }
        }

        private static PreparedCommand Invalid(string error)
        {
            return new PreparedCommand { Error = error };
        }
    }
}
