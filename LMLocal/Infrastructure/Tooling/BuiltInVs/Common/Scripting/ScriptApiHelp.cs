using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting
{
    /// <summary>One signature of the script API as the <c>get_api</c> reference shows it, also usable to check the reference against the real host.</summary>
    internal sealed class ScriptApiMember
    {
        public ScriptApiMember(string type, string member, string parameters, string returns)
        {
            Type = type;
            Member = member;
            Parameters = parameters;
            Returns = returns;
        }

        /// <summary>Name of the class in <c>LMLocal.ScriptHost.Api</c>, such as <c>Solution</c>.</summary>
        public string Type { get; }

        /// <summary>Method name as the reference writes it, which may carry a generic parameter list as in <c>Measure&lt;T&gt;</c>.</summary>
        public string Member { get; }

        /// <summary>Parameter list with types, such as <c>string path, int count</c>.</summary>
        public string Parameters { get; }

        /// <summary>Return type, such as <c>string[]</c>.</summary>
        public string Returns { get; }

        /// <summary>Method name of the host assembly, without the generic parameter list.</summary>
        public string MethodName => Member.Split('<')[0];

        /// <summary>The documented parameters as separate declarations, so a test can compare their number with the real method.</summary>
        public IReadOnlyList<string> ParameterList => SplitParameters(Parameters);

        public string Line => Type + "." + Member + "(" + Parameters + ") → " + Returns;

        /// <summary>Splits a parameter list at its own commas, ignoring those inside brackets and quotes.</summary>
        private static IReadOnlyList<string> SplitParameters(string parameters)
        {
            var parts = new List<string>();
            if (string.IsNullOrWhiteSpace(parameters))
                return parts;

            int depth = 0;
            int start = 0;
            char quote = '\0';

            for (int i = 0; i < parameters.Length; i++)
            {
                char c = parameters[i];

                if (quote != '\0')
                {
                    if (c == quote)
                        quote = '\0';
                    continue;
                }

                if (c == '\'')
                {
                    quote = c;
                    continue;
                }

                if (c == '(' || c == '[' || c == '<')
                    depth++;
                else if (c == ')' || c == ']' || c == '>')
                    depth--;
                else if (c == ',' && depth == 0)
                {
                    parts.Add(parameters.Substring(start, i - start).Trim());
                    start = i + 1;
                }
            }

            parts.Add(parameters.Substring(start).Trim());
            return parts;
        }
    }

    /// <summary>
    /// The reference printed by <c>script_files</c> action <c>get_api</c>: what a script may call, how a header is written and
    /// which limits apply. Signatures are listed once in <see cref="Members"/> and rendered from there.
    /// </summary>
    internal static class ScriptApiHelp
    {
        internal const string AuthoringSection = "authoring";
        internal const string FilesSection = "files";
        internal const string DataSection = "data";
        internal const string BenchSection = "bench";
        internal const string LlmSection = "llm";
        internal const string LimitsSection = "limits";

        /// <summary>Deepest JSON nesting of <c>Json.Parse</c>; the script process is not referenced here, so a test keeps the two equal.</summary>
        internal const int JsonMaxDepth = 64;

        /// <summary>The saved script the <c>authoring</c> section shows; the tests parse its header, compile it and check it against the allow-list.</summary>
        internal static readonly string[] AuthoringTemplateLines =
        {
            "/// <summary>Counts the lines of a workspace file that contain a text.</summary>",
            "/// <param name=\"file\" type=\"solution-path\">Path relative to the workspace root.</param>",
            "/// <param name=\"text\" default=\"TODO\">Text to look for.</param>",
            "/// <returns>The number of matching lines, printed.</returns>",
            "/// <example><arg>README.md</arg><arg>known issues</arg></example>",
            string.Empty,
            "var count = Solution.ReadLines(args[0])",
            "    .Count(line => line.IndexOf(args[1], StringComparison.OrdinalIgnoreCase) >= 0);",
            "Console.WriteLine(count);"
        };

        /// <summary>The sections <c>get_api</c> accepts, in the order the overview lists them.</summary>
        internal static readonly string[] Sections = { AuthoringSection, FilesSection, DataSection, BenchSection, LlmSection, LimitsSection };

        /// <summary>Every documented method of the script API; the tests resolve each of them on the host assembly.</summary>
        internal static readonly IReadOnlyList<ScriptApiMember> Members = CreateMembers();

        internal static bool IsSection(string section)
        {
            foreach (string candidate in Sections)
            {
                if (string.Equals(candidate, section, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }

        /// <summary>Text of one section; no section gives the short overview with the list of sections.</summary>
        internal static string Get(string section, ScriptsConfigFile config)
        {
            if (string.IsNullOrWhiteSpace(section))
                return Overview();

            if (string.Equals(section, AuthoringSection, StringComparison.OrdinalIgnoreCase))
                return Authoring();

            if (string.Equals(section, FilesSection, StringComparison.OrdinalIgnoreCase))
                return Files();

            if (string.Equals(section, DataSection, StringComparison.OrdinalIgnoreCase))
                return Data();

            if (string.Equals(section, BenchSection, StringComparison.OrdinalIgnoreCase))
                return Bench();

            if (string.Equals(section, LlmSection, StringComparison.OrdinalIgnoreCase))
                return Llm(config);

            return Limits(config);
        }

        private static string Overview()
        {
            var text = new StringBuilder();
            text.AppendLine("C# scripts of LM Local: top-level statements on .NET Framework 4.8, run in a sandbox with no network, no file system and no processes.");
            text.AppendLine("A script receives its values in 'args', reads files only through Solution, Files and Scratch, and writes only to the session scratch folder; what it prints comes back in the answer.");
            text.AppendLine("Call them with 'csharp_script' action 'run' (code or path), 'run_and_save' (new code, saved after a successful run) or 'save' (checked and written without running).");
            text.AppendLine();
            text.AppendLine("Sections of get_api: " + string.Join(", ", Sections) + ".");
            text.AppendLine("- 'authoring': how the header of a saved script is written, with a template and the rules of the arguments.");
            text.AppendLine("- 'files': Solution, Files, Scratch and FileEntry, with path formats and read limits.");
            text.AppendLine("- 'data': Json, Csv and LINQ to XML.");
            text.AppendLine("- 'bench': how to time an operation with Bench.Measure, compare alternatives with Bench.Compare and interpret the results.");
            text.AppendLine("- 'llm': Llm.Ask, the model of the C# Scripts settings, with LlmOptions, read-only tools and the call limit.");
            text.AppendLine("- 'limits': compiler, allow-list, broker, output, time and memory limits.");
            return text.ToString().TrimEnd();
        }

        private static string Authoring()
        {
            var text = new StringBuilder();
            text.AppendLine("Header of a saved script: an initial /// block whose first tag is <summary>. The code itself is never rewritten.");
            text.AppendLine("- <summary> is required and says what the script does, including a side effect such as a report written to Scratch.");
            text.AppendLine("- One <param> per argument, in the order the script reads 'args': <param name=\"file\" type=\"solution-path\">Path relative to the workspace root.</param>.");
            text.AppendLine("- <param> types: " + string.Join(", ", ScriptParameterTypes.All) + "; without a type the argument is a string. The script still receives string[].");
            text.AppendLine("- Without 'default' the argument is required; required=\"false\" needs a default, an empty one included; a required argument may not follow an optional one.");
            text.AppendLine("- <returns> and <example> are optional. <example><arg>README.md</arg><arg>known issues</arg></example> is one ready call, checked against the header.");
            text.AppendLine("- The host checks the values of a run before the confirmation card and fills the defaults of the positions a call leaves out.");
            text.AppendLine();
            text.AppendLine("Template:");
            foreach (string line in AuthoringTemplateLines)
                text.AppendLine(line);

            text.AppendLine();
            text.AppendLine("Rules of the code: top-level statements first, then local functions, records and classes; global usings cover System, collections, LINQ, Regex, Text, Json.Linq and Xml.Linq.");
            text.AppendLine("A script worth keeping is saved with 'csharp_script' action 'run_and_save' or 'save'; every save needs a valid header, while older files without one still run.");
            return text.ToString().TrimEnd();
        }

        private static string Files()
        {
            var limits = new ScriptBrokerOptions();
            var text = new StringBuilder();
            text.AppendLine("Files of the open workspace (Solution.*, for an open solution or folder), read-only folders of the C# Scripts settings and the session scratch folder.");
            text.AppendLine();
            text.AppendLine("Signatures:");
            foreach (ScriptApiMember member in Members)
            {
                if (string.Equals(member.Type, "Solution", StringComparison.Ordinal) ||
                    string.Equals(member.Type, "Files", StringComparison.Ordinal) ||
                    string.Equals(member.Type, "Scratch", StringComparison.Ordinal))
                {
                    text.AppendLine("- " + member.Line);
                }
            }

            text.AppendLine();
            text.AppendLine("FileEntry: Path (string, as resolved), Size (long, bytes) and ModifiedUtc (string, yyyy-MM-dd HH:mm:ss, UTC); ToString() gives one line.");
            text.AppendLine("Paths: Solution.* takes a path relative to the workspace root ('src/Program.cs', either separator; '..' is refused).");
            text.AppendLine("Files.* takes 'alias:relative/path' ('bench:2026/results.csv'); the aliases come from script_files action 'list_folders'.");
            text.AppendLine("Scratch.* takes a plain file name without folders; the scratch folder belongs to this session and survives the run.");
            text.AppendLine("FindFiles matches names with a glob: '*.cs' anywhere, 'src/**/*Tests.cs' across folders; bin, obj, .git and the like are skipped, newest first, at most " + Count(limits.MaxFoundFiles) + " files.");
            text.AppendLine("Large files: ReadLines streams a file page by page and stops as soon as the loop ends; for the first lines pass the count, ReadLines(path, 40), which reads only them, while Take(40) still reads a page of 1000; ReadTailLines reads from the end. ReadAllText refuses a file over " + Megabytes(limits.MaxFileBytes) + ".");
            text.AppendLine("Reads are limited in total per run, and every path is checked as text and again as the real path of the opened file, so a link cannot lead outside its folder.");
            text.AppendLine("Writes: only Scratch.WriteAllText, AppendAllText and Delete; a scratch file is limited to " + Megabytes(limits.MaxScratchFileBytes) + " and " + Count(limits.MaxScratchFiles) + " files, and each write is atomic.");
            text.AppendLine("A forbidden member or a wrong path fails that call with its message; nothing can write into the workspace.");
            return text.ToString().TrimEnd();
        }

        private static string Data()
        {
            var text = new StringBuilder();
            text.AppendLine("Reading data: JSON, CSV and LINQ to XML on text a script already holds.");
            text.AppendLine();
            text.AppendLine("Signatures:");
            foreach (ScriptApiMember member in Members)
            {
                if (string.Equals(member.Type, "Json", StringComparison.Ordinal) || string.Equals(member.Type, "Csv", StringComparison.Ordinal))
                    text.AppendLine("- " + member.Line);
            }

            text.AppendLine();
            text.AppendLine("Json.Parse reads one value (depth up to " + Count(JsonMaxDepth) + ") and keeps dates as strings, so a log line is compared as text; Json.ParseLines reads JSON Lines and names the broken line.");
            text.AppendLine("Navigate with indexers, Value<T>(), Children(), Properties() and SelectToken; Csv.Parse returns rows of fields and understands quotes, doubled quotes and line breaks inside a quoted field.");
            text.AppendLine("XML: XDocument.Parse and XElement.Parse with LINQ to XML (elements, attributes, Descendants, Value); if a root has xmlns, match Name.LocalName or prefix Root.GetDefaultNamespace().");
            text.AppendLine("Use instead of: File.ReadAllText -> Solution.ReadAllText; File.ReadAllLines -> Solution.ReadAllLines; JToken.Parse -> Json.Parse; JsonConvert.DeserializeObject -> Json.Parse + navigation; XDocument.Load -> Solution.ReadAllText + XDocument.Parse.");
            text.AppendLine("Not available: JsonConvert, JsonSerializer, XDocument.Load and its Save, System.IO.File and Directory, streams and readers.");
            return text.ToString().TrimEnd();
        }

        internal const string BenchMeasureExample =
@"var data = Enumerable.Range(0, 1000).ToArray();
var copy = new int[data.Length];
Bench.Measure(""Copy"", () => Array.Copy(data, copy, data.Length), iterations: 1000);
var result = Bench.Measure<int>(""Sum"", () => data.Sum());
Console.WriteLine(result.MeanMilliseconds);";

        internal const string BenchCompareExample =
@"var list = Enumerable.Range(0, 10000).ToList();
var set = new HashSet<int>(list);
int key = 9999;
if (list.Contains(key) != set.Contains(key))
    throw new InvalidOperationException(""Results differ"");
Bench.Compare<bool>(
    (""List.Contains"", () => list.Contains(key)),
    (""HashSet.Contains"", () => set.Contains(key)));";

        private static string Bench()
        {
            var text = new StringBuilder();
            text.AppendLine("Bench times C# code inside the script process (.NET Framework 4.8, Release). Use it to compare algorithms on the same input.");
            text.AppendLine("Project assemblies are not referenced. Include the relevant implementations in the script and report what you actually measured.");
            text.AppendLine();
            text.AppendLine("Run either example as 'code' with csharp_script action 'run'.");
            text.AppendLine("Bench.Measure prints a summary and returns a BenchResult. Use Action for void operations or Func<T> for a value of type T.");
            text.AppendLine(BenchMeasureExample);
            text.AppendLine();
            text.AppendLine("Bench.Compare takes (name, lambda) pairs, prints a table and returns void. Use Compare<T> when all cases return the same type T, or Compare for void actions.");
            text.AppendLine(BenchCompareExample);
            text.AppendLine();
            text.AppendLine("Measurement rules:");
            text.AppendLine("- Prepare data outside the lambdas and verify equivalent results first. Keep inputs stable across repeated calls.");
            text.AppendLine("- Finish deferred LINQ work inside the lambda, e.g. with ToArray(). Keep file reads and printing outside unless measuring I/O.");
            text.AppendLine("- Each case runs during warm-up and then for five timed series. By default Bench also runs the case to calibrate the count, doubling it until a series takes at least 8 ms or the count reaches 8,388,608.");
            text.AppendLine("- Only Measure accepts iterations. A positive value skips calibration. With iterations: 1000, expect 5,000 timed calls plus warm-up. Compare always calibrates each case separately.");
            text.AppendLine();
            text.AppendLine("Reading the output:");
            text.AppendLine("- Mean, median and min are in ms per call, computed from the five series averages. A ratio of 2.00 means twice the mean time of the fastest case.");
            text.AppendLine("- B/call estimates managed bytes allocated per call (-1 if unavailable). It includes measurement overhead and may include boxing of value types. GC counts cover all five timed series.");
            text.AppendLine();
            text.AppendLine("Signatures:");
            foreach (ScriptApiMember member in Members)
            {
                if (string.Equals(member.Type, "Bench", StringComparison.Ordinal))
                    text.AppendLine("- " + member.Line);
            }

            text.AppendLine();
            text.AppendLine("BenchResult: Name, Iterations (per series), MeanMilliseconds, MedianMilliseconds, MinMilliseconds, AllocatedBytesPerCall, Gen0Collections, Gen1Collections, Gen2Collections.");
            return text.ToString().TrimEnd();
        }

        internal const string LlmCsvExample =
@"var labels = new[] { ""offer"", ""invoice"", ""price_list"", ""other"" };
var done = Scratch.Exists(""results.csv"")
    ? new HashSet<string>(Scratch.ReadAllLines(""results.csv"").Select(l => l.Split(';')[0]))
    : new HashSet<string>();

foreach (var f in Files.FindFiles(""csv:*.csv""))
{
    if (done.Contains(f.Path)) continue;

    string sample = string.Join(""\n"", Files.ReadLines(f.Path, 40));
    string answer = Llm.Ask(""Answer with one word: "" + string.Join("", "", labels), sample).Trim();
    if (!labels.Contains(answer)) answer = ""unsure"";
    Scratch.AppendAllText(""results.csv"", f.Path + "";"" + answer + ""\n"");
}";

        private static string Llm(ScriptsConfigFile config)
        {
            var text = new StringBuilder();
            text.AppendLine("Asking a model from a script: the host sends the request to the model chosen in the C# Scripts settings; the address, the key and the headers never reach the script, and the script process stays without network.");
            text.AppendLine();
            text.AppendLine("Signatures:");
            foreach (ScriptApiMember member in Members)
            {
                if (string.Equals(member.Type, "Llm", StringComparison.Ordinal))
                    text.AppendLine("- " + member.Line);
            }

            text.AppendLine();
            text.AppendLine("Ask returns the text of the answer. A provider error, a timeout, a stop at the token limit or the end of rounds throws ScriptApiException with the message of the error, so the script may catch it and go on with the next file.");
            text.AppendLine("LlmOptions: Temperature (double?), ReasoningEffort (\"none\", \"low\", \"medium\", \"high\"), MaxTokens (int?), MaxRounds (int?, 1 to 100) and TimeoutSeconds (int?, 1 to 3600); an unset value follows the settings or the provider, and without TimeoutSeconds only the time limit of the run applies.");
            text.AppendLine("Tools: the names passed to Ask are read-only built-in tools; the host runs their calls itself and returns the final answer. The model may call only the named tools; 'todo_write' and 'get_active_document' are never allowed.");
            text.AppendLine("When the user stops the run or its time limit expires, the script ends at once, also inside Ask: write each result to Scratch as soon as you have it.");
            text.AppendLine();

            if (config?.EnableModelCalls != true)
            {
                text.AppendLine("Model calls are switched off in the C# Scripts settings: Ask throws ScriptApiException until the user turns them on.");
            }
            else
            {
                text.AppendLine("Model: " + ModelName(config) + ".");
                text.AppendLine("Tools for script models: " + (string.Equals(ScriptsModelToolAccess.Normalize(config.ModelToolAccess), ScriptsModelToolAccess.Read, StringComparison.Ordinal)
                    ? "Read only, so read-only built-in tools can be called."
                    : "No tools, so passing a tool name is an error."));
                int limit = config.MaxModelCalls > 0 ? config.MaxModelCalls : ScriptsConfigFile.DefaultMaxModelCalls;
                text.AppendLine("Calls per run: at most " + Count(limit) + "; the next Ask throws ScriptApiException.");
            }

            text.AppendLine();
            text.AppendLine("Example: label CSV files with one model call per file; the results go to Scratch and the run continues after a stop.");
            text.AppendLine(LlmCsvExample);
            return text.ToString().TrimEnd();
        }

        private static string ModelName(ScriptsConfigFile config)
        {
            string model = config?.Model?.ModelId;
            return string.IsNullOrWhiteSpace(model) ? "not chosen yet" : model.Trim();
        }

        private static string Limits(ScriptsConfigFile config)
        {
            int timeoutSeconds = config?.TimeoutSeconds ?? ScriptsConfigFile.DefaultTimeoutSeconds;
            int memoryMb = config?.MemoryLimitMb ?? ScriptsConfigFile.DefaultMemoryLimitMb;
            int answerKilobytes = RunCSharpScript.MaxResponseOutputChars / 1024;
            var limits = new ScriptBrokerOptions();

            var text = new StringBuilder();
            text.AppendLine("Limits of one script call:");
            text.AppendLine("- Code: at most " + ScriptCompiler.MaxCodeLength.ToString("N0", CultureInfo.InvariantCulture) + " characters.");
            text.AppendLine("- Arguments: " + ScriptArguments.MaxCount + " declared parameters and " + ScriptArguments.MaxCount + " values per call.");
            text.AppendLine("- Output: " + answerKilobytes + " KB come back in the answer; a longer output is cut, saved whole and reported in 'output_file' of the scratch folder.");
            text.AppendLine("- Time: " + timeoutSeconds.ToString(CultureInfo.InvariantCulture) + " s from the C# Scripts settings; the script is stopped and nothing after the stop runs.");
            text.AppendLine("- Memory: " + memoryMb.ToString(CultureInfo.InvariantCulture) + " MB from the C# Scripts settings.");
            text.AppendLine("- Reads through the broker: " + Megabytes(limits.MaxFileBytes) + " per file, " + Megabytes(limits.MaxTransferBytes) + " per run, " +
                Count(limits.MaxFoundFiles) + " files per FindFiles, lines up to " + Count(limits.MaxLineChars) + " characters.");
            text.AppendLine("- Writes: only the session scratch folder, " + Megabytes(limits.MaxScratchFileBytes) + " per file and " + Count(limits.MaxScratchFiles) + " files.");
            text.AppendLine();
            text.AppendLine("Allowed: System primitives, collections, LINQ, Regex, StringBuilder, Math, DateTime, Stopwatch, Random, string helpers of Path, Console.Write and Console.WriteLine, Newtonsoft.Json.Linq, LINQ to XML and the script API.");
            text.AppendLine("Not allowed: System.IO.File and Directory, streams and readers, reflection, Type and GetType, dynamic, threads and tasks, Process, network, Environment (except NewLine), unsafe and extern.");
            text.AppendLine("The header of a script grants no permission: the allow-list and the broker decide, whatever the metadata says.");
            return text.ToString().TrimEnd();
        }

        private static string Megabytes(long bytes) => (bytes / (1024 * 1024)).ToString(CultureInfo.InvariantCulture) + " MB";

        private static string Count(long value) => value.ToString(CultureInfo.InvariantCulture);

        private static IReadOnlyList<ScriptApiMember> CreateMembers()
        {
            var members = new List<ScriptApiMember>();

            foreach (string type in new[] { "Solution", "Files" })
            {
                members.Add(new ScriptApiMember(type, "ReadAllText", "string path", "string"));
                members.Add(new ScriptApiMember(type, "ReadAllLines", "string path", "string[]"));
                members.Add(new ScriptApiMember(type, "ReadLines", "string path", "IEnumerable<string>"));
                members.Add(new ScriptApiMember(type, "ReadLines", "string path, int count", "IEnumerable<string>"));
                members.Add(new ScriptApiMember(type, "ReadTailLines", "string path, int count", "string[]"));
                members.Add(new ScriptApiMember(type, "Exists", "string path", "bool"));
                members.Add(new ScriptApiMember(type, "GetInfo", "string path", "FileEntry"));
                members.Add(new ScriptApiMember(type, "FindFiles", "string glob", "FileEntry[]"));
            }

            members.Add(new ScriptApiMember("Scratch", "ReadAllText", "string name", "string"));
            members.Add(new ScriptApiMember("Scratch", "ReadAllLines", "string name", "string[]"));
            members.Add(new ScriptApiMember("Scratch", "ReadLines", "string name", "IEnumerable<string>"));
            members.Add(new ScriptApiMember("Scratch", "ReadLines", "string name, int count", "IEnumerable<string>"));
            members.Add(new ScriptApiMember("Scratch", "ReadTailLines", "string name, int count", "string[]"));
            members.Add(new ScriptApiMember("Scratch", "Exists", "string name", "bool"));
            members.Add(new ScriptApiMember("Scratch", "GetInfo", "string name", "FileEntry"));
            members.Add(new ScriptApiMember("Scratch", "ListFiles", string.Empty, "string[]"));
            members.Add(new ScriptApiMember("Scratch", "WriteAllText", "string name, string text", "void"));
            members.Add(new ScriptApiMember("Scratch", "AppendAllText", "string name, string text", "void"));
            members.Add(new ScriptApiMember("Scratch", "Delete", "string name", "void"));

            members.Add(new ScriptApiMember("Json", "Parse", "string text", "JToken"));
            members.Add(new ScriptApiMember("Json", "ParseLines", "string text", "List<JToken>"));
            members.Add(new ScriptApiMember("Csv", "Parse", "string text, char delimiter = ','", "List<string[]>"));

            members.Add(new ScriptApiMember("Bench", "Measure", "string name, Action action, int iterations = 0", "BenchResult"));
            members.Add(new ScriptApiMember("Bench", "Measure<T>", "string name, Func<T> func, int iterations = 0", "BenchResult"));
            members.Add(new ScriptApiMember("Bench", "Compare", "params (string name, Action action)[] cases", "void"));
            members.Add(new ScriptApiMember("Bench", "Compare<T>", "params (string name, Func<T> func)[] cases", "void"));

            members.Add(new ScriptApiMember("Llm", "Ask", "string system, string text", "string"));
            members.Add(new ScriptApiMember("Llm", "Ask", "string system, string text, params string[] tools", "string"));
            members.Add(new ScriptApiMember("Llm", "Ask", "string system, string text, LlmOptions options, params string[] tools", "string"));

            return members;
        }
    }
}
