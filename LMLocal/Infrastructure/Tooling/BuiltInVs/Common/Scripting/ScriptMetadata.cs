using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting
{
    /// <summary>The types a header may declare for an argument; a script always receives strings, the host checks and documents each value.</summary>
    internal static class ScriptParameterTypes
    {
        internal const string Text = "string";
        internal const string Integer = "integer";
        internal const string Boolean = "boolean";
        internal const string SolutionPath = "solution-path";
        internal const string FilesPath = "files-path";
        internal const string ScratchName = "scratch-name";
        internal const string Glob = "glob";

        /// <summary>Every type a <c>&lt;param type&gt;</c> may name.</summary>
        internal static readonly string[] All = { Text, Integer, Boolean, SolutionPath, FilesPath, ScratchName, Glob };

        /// <summary>The declared type: an empty one means <c>string</c>, and null means the type is not supported.</summary>
        internal static string Normalize(string type)
        {
            if (string.IsNullOrWhiteSpace(type))
                return Text;

            string trimmed = type.Trim();
            foreach (string candidate in All)
            {
                if (string.Equals(trimmed, candidate, StringComparison.OrdinalIgnoreCase))
                    return candidate;
            }

            return null;
        }
    }

    /// <summary>One positional argument the header of a saved script declares, in the order the script reads <c>args</c>.</summary>
    internal sealed class ScriptParameter
    {
        public int Index { get; set; }

        public string Name { get; set; }

        public string Type { get; set; }

        public bool Required { get; set; }

        public bool HasDefault { get; set; }

        /// <summary>The value a missing trailing position gets; null when the parameter has no default.</summary>
        public string Default { get; set; }

        public string Description { get; set; }
    }

    /// <summary>One ready call of a header example: the values of a single line of <c>&lt;arg&gt;</c> elements.</summary>
    internal sealed class ScriptExample
    {
        public List<string> Args { get; } = new List<string>();

        /// <summary>Line of the <c>&lt;example&gt;</c> element in the file, 1-based.</summary>
        public int Line { get; set; }
    }

    /// <summary>What a saved script says about itself in the initial <c>///</c> block: its purpose, its arguments, its result and ready calls.</summary>
    internal sealed class ScriptMetadata
    {
        /// <summary>Most parameters one header may declare, as many as one call may carry.</summary>
        internal const int MaxParameters = ScriptArguments.MaxCount;

        public string Summary { get; set; }

        public List<ScriptParameter> Parameters { get; } = new List<ScriptParameter>();

        public string Returns { get; set; }

        public List<ScriptExample> Examples { get; } = new List<ScriptExample>();

        /// <summary>First line of the header block in the file, 1-based.</summary>
        public int FirstLine { get; set; }

        /// <summary>The declared arguments as in <c>file: solution-path, text: string = TODO</c>; <c>no arguments</c> when there are none.</summary>
        public string DescribeSignature()
        {
            if (Parameters.Count == 0)
                return "no arguments";

            var parts = new List<string>(Parameters.Count);
            foreach (ScriptParameter parameter in Parameters)
            {
                string part = parameter.Name + ": " + parameter.Type;
                if (!parameter.Required)
                    part += " = " + (parameter.Default ?? string.Empty);

                parts.Add(part);
            }

            return string.Join(", ", parts);
        }
    }

    /// <summary>What was read from the top of a script: its metadata, the first <c>//</c> comment of a file without a header, or the problem of a damaged header.</summary>
    internal sealed class ScriptHeader
    {
        /// <summary>The parsed header; null for a file without one, which keeps running on plain <c>args</c>.</summary>
        public ScriptMetadata Metadata { get; set; }

        /// <summary>One-line description: the header summary, or the first <c>//</c> comment of a file without a header.</summary>
        public string Summary { get; set; }

        /// <summary>A header block was found but cannot be used; the file then has no schema and nothing may be saved over it.</summary>
        public string Error { get; set; }

        /// <summary>Line of the problem in the file, 1-based; 0 when it belongs to the file as a whole.</summary>
        public int ErrorLine { get; set; }

        public bool HasMetadata => Metadata != null;
    }

    /// <summary>
    /// Reads the initial <c>///</c> block of a script as the LM Local header. Only the text is read: the code is never rewritten,
    /// so a compile error still names its line of the file.
    /// </summary>
    internal static class ScriptMetadataParser
    {
        /// <summary>Longest header accepted, so one huge comment cannot fill an answer.</summary>
        internal const int MaxHeaderBytes = 8 * 1024;

        /// <summary>Characters read from a file to find its header; a longer comment is cut and reported as too long.</summary>
        internal const int MaxReadChars = 16 * 1024;

        /// <summary>Lines the first plain comment of a file without a header is looked for.</summary>
        internal const int LegacySummaryMaxLines = 16;

        /// <summary>Characters of the first plain comment scanned; a file without a comment in them has no summary.</summary>
        internal const int LegacySummaryMaxChars = 2048;

        private const string RootTag = "header";

        private static readonly string[] LineBreaks = { "\r\n", "\n", "\r" };

        /// <summary>
        /// The header of a script. A metadata block starts after the BOM and empty lines with a <c>///</c> line that opens
        /// <c>&lt;summary&gt;</c>; any other leading text leaves the file without a schema.
        /// </summary>
        internal static ScriptHeader Read(string text)
        {
            var header = new ScriptHeader();

            if (string.IsNullOrEmpty(text))
                return header;

            if (text[0] == '\uFEFF')
                text = text.Substring(1);

            string[] lines = text.Split(LineBreaks, StringSplitOptions.None);
            var body = new List<string>();
            int firstLine = 0;
            int lineNumber = 0;

            foreach (string line in lines)
            {
                lineNumber++;
                string trimmed = line.TrimStart(' ', '\t');

                if (trimmed.Length == 0)
                {
                    if (body.Count == 0)
                        continue;

                    break;
                }

                if (!trimmed.StartsWith("///", StringComparison.Ordinal))
                    break;

                if (body.Count == 0)
                    firstLine = lineNumber;

                body.Add(trimmed.Substring(3));
            }

            if (body.Count == 0 || !body[0].TrimStart().StartsWith("<summary", StringComparison.Ordinal))
            {
                header.Summary = ReadLegacySummary(lines);
                return header;
            }

            if (Encoding.UTF8.GetByteCount(string.Join("\n", body)) > MaxHeaderBytes)
            {
                header.Error = $"The header is longer than {MaxHeaderBytes / 1024} KiB; keep it to one <summary> and one <param> per argument.";
                header.ErrorLine = firstLine;
                return header;
            }

            XDocument document;
            try
            {
                document = XDocument.Load(CreateReader("<" + RootTag + ">" + string.Join("\n", body) + "</" + RootTag + ">"), LoadOptions.SetLineInfo);
            }
            catch (XmlException ex)
            {
                header.Error = "The header is not valid XML: " + ex.Message;
                header.ErrorLine = firstLine + Math.Max(0, ex.LineNumber - 1);
                return header;
            }

            if (!TryBuild(document.Root, firstLine, out ScriptMetadata metadata, out string error, out int errorLine))
            {
                header.Error = error;
                header.ErrorLine = errorLine;
                return header;
            }

            header.Metadata = metadata;
            header.Summary = metadata.Summary;
            return header;
        }

        /// <summary>A summary as one line of an answer: line breaks and repeated spaces become one space, and a long text is cut with an ellipsis inside the limit.</summary>
        internal static string CollapseSummary(string text, int maxChars)
        {
            string collapsed = CollapseWhitespace(text);

            if (collapsed.Length == 0)
                return null;

            if (maxChars > 3 && collapsed.Length > maxChars)
                collapsed = collapsed.Substring(0, maxChars - 3).TrimEnd() + "...";

            return collapsed;
        }

        /// <summary>One text line: a document must not carry line breaks of its own inside an attribute or a single-line note.</summary>
        internal static string CollapseWhitespace(string text)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;

            var builder = new StringBuilder(text.Length);
            bool pendingSpace = false;

            foreach (char c in text)
            {
                if (char.IsWhiteSpace(c))
                {
                    pendingSpace = builder.Length > 0;
                    continue;
                }

                if (pendingSpace)
                {
                    builder.Append(' ');
                    pendingSpace = false;
                }

                builder.Append(c);
            }

            return builder.ToString();
        }

        /// <summary>A reader that refuses DTDs and never resolves anything outside the text, so a header cannot pull in an external entity.</summary>
        private static XmlReader CreateReader(string xml)
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                CheckCharacters = true
            };

            return XmlReader.Create(new StringReader(xml), settings);
        }

        /// <summary>The first plain <c>//</c> comment of a file without a header, its <c>///</c> lines as before; null when the first statement comes before any comment.</summary>
        private static string ReadLegacySummary(string[] lines)
        {
            int read = 0;
            int limit = Math.Min(lines.Length, LegacySummaryMaxLines);

            for (int i = 0; i < limit; i++)
            {
                string trimmed = lines[i].Trim();
                read += trimmed.Length + 2;

                if (read > LegacySummaryMaxChars)
                    return null;

                if (trimmed.Length == 0)
                    continue;

                if (!trimmed.StartsWith("//", StringComparison.Ordinal))
                    return null;

                string comment = trimmed.TrimStart('/').Trim();
                if (comment.Length > 0)
                    return comment;
            }

            return null;
        }

        private static bool TryBuild(XElement root, int firstLine, out ScriptMetadata metadata, out string error, out int errorLine)
        {
            metadata = null;
            error = null;
            errorLine = firstLine;

            var summary = new StringBuilder();
            bool hasSummary = false;
            var parameters = new List<ScriptParameter>();
            var examples = new List<ScriptExample>();
            string returns = null;
            bool hasReturns = false;

            foreach (XElement element in root.Elements())
            {
                string name = element.Name.LocalName;
                int line = LineOf(element, firstLine);

                if (name == "summary")
                {
                    if (hasSummary)
                        return Fail("The header has more than one <summary>.", line, out error, out errorLine);

                    hasSummary = true;
                    summary.Append(element.Value);
                    continue;
                }

                if (name == "returns")
                {
                    if (hasReturns)
                        return Fail("The header has more than one <returns>.", line, out error, out errorLine);

                    hasReturns = true;
                    returns = CollapseWhitespace(element.Value);
                    continue;
                }

                if (name == "param")
                {
                    if (parameters.Count >= ScriptMetadata.MaxParameters)
                        return Fail($"The header declares more than {ScriptMetadata.MaxParameters} parameters.", line, out error, out errorLine);

                    if (!TryReadParameter(element, parameters, line, out ScriptParameter parameter, out error, out errorLine))
                        return false;

                    parameters.Add(parameter);
                    continue;
                }

                if (name == "example")
                {
                    if (!TryReadExample(element, line, out ScriptExample example, out error, out errorLine))
                        return false;

                    examples.Add(example);
                    continue;
                }

                return Fail($"Unknown element <{name}> in the header; allowed are <summary>, <param>, <returns> and <example>.", line, out error, out errorLine);
            }

            string summaryText = CollapseWhitespace(summary.ToString()).Trim();
            if (summaryText.Length == 0)
                return Fail("The header needs a <summary> saying what the script does.", firstLine, out error, out errorLine);

            foreach (ScriptExample example in examples)
            {
                var values = new List<string>();
                if (!ScriptArguments.TryBind(parameters, DescribeSignature(parameters), example.Args, out values, out string exampleError))
                    return Fail("Example: " + exampleError, example.Line, out error, out errorLine);
            }

            metadata = new ScriptMetadata
            {
                Summary = summaryText,
                Returns = string.IsNullOrEmpty(returns) ? null : returns,
                FirstLine = firstLine
            };

            metadata.Parameters.AddRange(parameters);
            metadata.Examples.AddRange(examples);
            return true;
        }

        private static bool TryReadParameter(XElement element, List<ScriptParameter> declared, int line, out ScriptParameter parameter, out string error, out int errorLine)
        {
            parameter = null;
            error = null;
            errorLine = line;

            string name = ((string)element.Attribute("name") ?? string.Empty).Trim();
            if (name.Length == 0)
                return Fail("A <param> needs a name attribute, such as <param name=\"file\">.", line, out error, out errorLine);

            if (!IsParameterName(name))
                return Fail($"Parameter name '{name}' is not valid; use letters, digits, '_' and '-'.", line, out error, out errorLine);

            foreach (ScriptParameter existing in declared)
            {
                if (string.Equals(existing.Name, name, StringComparison.Ordinal))
                    return Fail($"Parameter name '{name}' is declared twice.", line, out error, out errorLine);
            }

            string declaredType = (string)element.Attribute("type");
            string type = ScriptParameterTypes.Normalize(declaredType);
            if (type == null)
            {
                return Fail(
                    $"Parameter '{name}' has type '{declaredType}'; allowed are {string.Join(", ", ScriptParameterTypes.All)}.",
                    line, out error, out errorLine);
            }

            XAttribute defaultAttribute = element.Attribute("default");
            bool hasDefault = defaultAttribute != null;
            string defaultValue = hasDefault ? defaultAttribute.Value : null;

            bool required;
            XAttribute requiredAttribute = element.Attribute("required");
            if (requiredAttribute != null)
            {
                string text = (requiredAttribute.Value ?? string.Empty).Trim();
                if (string.Equals(text, "true", StringComparison.OrdinalIgnoreCase))
                    required = true;
                else if (string.Equals(text, "false", StringComparison.OrdinalIgnoreCase))
                    required = false;
                else
                    return Fail($"Parameter '{name}': required must be true or false.", line, out error, out errorLine);
            }
            else
            {
                required = !hasDefault;
            }

            if (!required && !hasDefault)
            {
                return Fail(
                    $"Parameter '{name}' is optional (required=\"false\") but has no default; write default=\"\" when an empty value is meant.",
                    line, out error, out errorLine);
            }

            if (required && hasDefault)
                return Fail($"Parameter '{name}' is required and also has a default; drop one of the two.", line, out error, out errorLine);

            if (required)
            {
                foreach (ScriptParameter earlier in declared)
                {
                    if (earlier.Required)
                        continue;

                    return Fail($"Parameter '{name}' is required but follows the optional '{earlier.Name}', so its position would depend on the call.", line, out error, out errorLine);
                }
            }

            string problem = ScriptArguments.ValidateValue(type, defaultValue);
            if (hasDefault && problem != null)
                return Fail($"Parameter '{name}' has a default that {problem}.", line, out error, out errorLine);

            parameter = new ScriptParameter
            {
                Index = declared.Count,
                Name = name,
                Type = type,
                Required = required,
                HasDefault = hasDefault,
                Default = defaultValue,
                Description = CollapseWhitespace(element.Value).Trim()
            };

            if (parameter.Description.Length == 0)
                parameter.Description = null;

            return true;
        }

        private static bool TryReadExample(XElement element, int line, out ScriptExample example, out string error, out int errorLine)
        {
            example = null;
            error = null;
            errorLine = line;

            var read = new ScriptExample { Line = line };

            foreach (XNode node in element.Nodes())
            {
                var child = node as XElement;
                if (child == null)
                    continue;

                if (child.Name.LocalName != "arg")
                    return Fail("<example> may contain only <arg> elements, one per argument.", line, out error, out errorLine);

                read.Args.Add(child.Value);
            }

            example = read;
            return true;
        }

        private static string DescribeSignature(List<ScriptParameter> parameters)
        {
            var metadata = new ScriptMetadata();
            metadata.Parameters.AddRange(parameters);
            return metadata.DescribeSignature();
        }

        private static bool IsParameterName(string name)
        {
            foreach (char c in name)
            {
                if (!char.IsLetterOrDigit(c) && c != '_' && c != '-')
                    return false;
            }

            return name.Length > 0;
        }

        private static int LineOf(XElement element, int firstLine)
        {
            var lineInfo = element as IXmlLineInfo;
            return lineInfo != null && lineInfo.HasLineInfo() ? firstLine + lineInfo.LineNumber - 1 : firstLine;
        }

        private static bool Fail(string message, int line, out string error, out int errorLine)
        {
            error = message;
            errorLine = line;
            return false;
        }
    }

    /// <summary>Checks the values a script runs with against its header and fills the defaults of the positions the model left out.</summary>
    internal static class ScriptArguments
    {
        /// <summary>Most arguments one call may carry and most parameters one header may declare.</summary>
        internal const int MaxCount = 32;

        internal static bool TryBind(ScriptMetadata metadata, IList<string> provided, out List<string> values, out string error)
        {
            values = new List<string>();

            if (metadata == null)
            {
                error = "The script has no header, so its arguments cannot be checked against a schema.";
                return false;
            }

            return TryBind(metadata.Parameters, metadata.DescribeSignature(), provided, out values, out error);
        }

        /// <summary>
        /// The values the script runs with: the given ones, then the defaults of the trailing positions. Every value is kept as
        /// sent, spaces and empty strings included, so positions never shift.
        /// </summary>
        internal static bool TryBind(IList<ScriptParameter> parameters, string signature, IList<string> provided, out List<string> values, out string error)
        {
            error = null;
            values = new List<string>();

            if (provided == null)
                provided = new string[0];

            if (provided.Count > parameters.Count)
            {
                error = parameters.Count == 0
                    ? $"The script takes no arguments, but {provided.Count} were passed; declared: {signature}."
                    : $"Argument {parameters.Count} ('{provided[parameters.Count]}') is not declared; the header declares: {signature}.";
                return false;
            }

            for (int i = 0; i < parameters.Count; i++)
            {
                ScriptParameter parameter = parameters[i];
                string value;

                if (i < provided.Count)
                {
                    value = provided[i];

                    if (value == null)
                    {
                        error = $"Argument {i} ('{parameter.Name}') is null; pass a string or leave the position out to use the default. Declared: {signature}.";
                        return false;
                    }
                }
                else if (parameter.HasDefault)
                {
                    value = parameter.Default ?? string.Empty;
                }
                else
                {
                    error = $"Argument {i} ('{parameter.Name}') is required and was not passed; expected {parameter.Type}. Declared: {signature}.";
                    return false;
                }

                string problem = ValidateValue(parameter.Type, value);
                if (problem != null)
                {
                    error = $"Argument {i} ('{parameter.Name}') {problem}; declared: {signature}.";
                    return false;
                }

                values.Add(value);
            }

            return true;
        }

        /// <summary>The problem of a value of the declared type as the rest of a sentence, or null when the value fits; formats are checked, access is checked by the broker at run time.</summary>
        internal static string ValidateValue(string type, string value)
        {
            if (value == null)
                return "is missing";

            switch (type)
            {
                case ScriptParameterTypes.Integer:
                    return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int _)
                        ? null
                        : "must be an integer, such as 42";

                case ScriptParameterTypes.Boolean:
                    return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) || string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)
                        ? null
                        : "must be true or false";

                case ScriptParameterTypes.SolutionPath:
                    return IsRelativePath(value)
                        ? null
                        : "must be a path relative to the solution root, such as 'src/Program.cs'";

                case ScriptParameterTypes.FilesPath:
                    return IsAliasPath(value)
                        ? null
                        : "must be an 'alias:relative/path' of a read folder, such as 'bench:results.csv'";

                case ScriptParameterTypes.ScratchName:
                    return ScriptScratch.ValidateName(value) == null
                        ? null
                        : "must be a plain scratch file name without folders, such as 'groups.txt'";

                case ScriptParameterTypes.Glob:
                    return (value != null && value.IndexOf(':') >= 0 ? IsAliasPath(value) : IsRelativePath(value))
                        ? null
                        : "must be a glob inside the solution or an 'alias:glob' of a read folder, such as 'src/**/*.cs' or 'bench:*.csv'";

                default:
                    return null;
            }
        }

        private static bool IsRelativePath(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return false;

            if (value.IndexOf(':') >= 0)
                return false;

            if (value[0] == '\\' || value[0] == '/')
                return false;

            return !HasParentSegment(value);
        }

        private static bool IsAliasPath(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return false;

            int colon = value.IndexOf(':');
            if (colon <= 0 || colon == value.Length - 1)
                return false;

            string alias = value.Substring(0, colon);
            if (alias.IndexOf('\\') >= 0 || alias.IndexOf('/') >= 0)
                return false;

            string relative = value.Substring(colon + 1);
            if (relative[0] == '\\' || relative[0] == '/')
                return false;

            return !HasParentSegment(relative);
        }

        private static bool HasParentSegment(string value)
        {
            foreach (string part in value.Split('/', '\\'))
            {
                if (part == "..")
                    return true;
            }

            return false;
        }
    }
}
