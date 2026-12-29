using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Cpp
{
    /// <summary>One CMake error: a location in a CMake script, or no location at all.</summary>
    internal sealed class CMakeDiagnostic
    {
        /// <summary>Path of the script, relative to the open folder when it is inside it; null when the error has no location.</summary>
        public string File { get; set; }

        /// <summary>Line of the error; 0 when the error has no location.</summary>
        public int Line { get; set; }

        /// <summary>Text of the error: the header text and the explanation lines it introduced.</summary>
        public string Message { get; set; }

        /// <summary>One-line form for a tool error: <c>CMakeLists.txt:16: Unknown CMake command "x".</c></summary>
        public override string ToString()
        {
            string location = string.IsNullOrEmpty(File)
                ? string.Empty
                : Line > 0 ? File + ":" + Line + ": " : File + ": ";

            string text = Message ?? string.Empty;
            return location + text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ');
        }
    }

    /// <summary>Parses CMake errors out of build output: <c>CMake Error at file:line (command):</c> or <c>CMake Error in file:</c> with its explanation, and <c>CMake Error: text</c>, whose text may also start on the next line.</summary>
    internal static class CMakeDiagnosticParser
    {
        /// <summary>Code reported for every CMake error.</summary>
        public const string ErrorCode = "CMAKE";

        /// <summary>Errors with a location in a script: a parse error has no command and an error found while generating has no line. CMake writes them with any indentation and behind the <c>1&gt; [CMake]</c> pane prefix.</summary>
        private static readonly Regex LocatedHeader = new Regex(
            @"^CMake (?<kind>Error|Warning|Deprecation Warning|Deprecation Error)(?: \(dev\))? (?:at (?<file>.+?):(?<line>\d+)(?: \([^)]*\))?|in (?<file>.+?)):\s*$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <summary>Errors without a location (<c>CMake Error: The source directory ... does not exist.</c>).</summary>
        private static readonly Regex BareHeader = new Regex(
            @"^CMake (?<kind>Error|Warning|Deprecation Warning|Deprecation Error)(?: \(dev\))?:\s*(?<text>.*)$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <summary>Errors of the output lines in their order, a repeated one once; warnings and other output are skipped. A path inside <paramref name="folderDirectory"/> becomes relative to it; CMake prints its own relative paths from <paramref name="projectDirectory"/>, the folder of the built CMakeLists.txt.</summary>
        public static List<CMakeDiagnostic> Parse(IEnumerable<string> lines, string folderDirectory, string projectDirectory)
        {
            var diagnostics = new List<CMakeDiagnostic>();
            var reported = new HashSet<string>(StringComparer.Ordinal);
            if (lines == null)
                return diagnostics;

            CMakeDiagnostic pending = null;
            int pendingIndent = 0;
            var explanation = new List<string>();

            void Add(CMakeDiagnostic diagnostic)
            {
                if (reported.Add(diagnostic.ToString()))
                    diagnostics.Add(diagnostic);
            }

            void FlushPending()
            {
                if (pending == null)
                    return;

                string message = JoinMessage(pending.Message, explanation);
                if (message.Length == 0)
                {
                    pending = null;
                    explanation.Clear();
                    return;
                }

                pending.Message = message;
                Add(pending);
                pending = null;
                explanation.Clear();
            }

            foreach (string rawLine in lines)
            {
                if (rawLine == null)
                    continue;

                string content = StripLine(rawLine, out int indent);
                if (content.Length == 0)
                    continue;

                Match located = LocatedHeader.Match(content);
                if (located.Success)
                {
                    FlushPending();
                    if (IsErrorKind(located.Groups["kind"].Value))
                    {
                        int.TryParse(located.Groups["line"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int line);
                        pending = new CMakeDiagnostic
                        {
                            File = NormalizeFile(located.Groups["file"].Value, folderDirectory, projectDirectory),
                            Line = line
                        };
                        pendingIndent = indent;
                    }
                    continue;
                }

                Match bare = BareHeader.Match(content);
                if (bare.Success)
                {
                    FlushPending();
                    if (IsErrorKind(bare.Groups["kind"].Value))
                    {
                        string text = bare.Groups["text"].Value.Trim();
                        if (text.Length > 0)
                        {
                            Add(new CMakeDiagnostic { Message = text });
                        }
                        else
                        {
                            pending = new CMakeDiagnostic();
                            pendingIndent = indent;
                        }
                    }
                    continue;
                }

                if (pending == null)
                    continue;

                if (indent > pendingIndent)
                {
                    explanation.Add(content);
                    continue;
                }

                // A foreign line can sit between the error header and its explanation, which is indented deeper and still belongs to the error.
                if (explanation.Count > 0)
                    FlushPending();
            }

            FlushPending();
            return diagnostics;
        }

        private static bool IsErrorKind(string kind)
        {
            return kind.EndsWith("Error", StringComparison.Ordinal);
        }

        /// <summary>Text of a build line without its <c>1&gt; [CMake] </c> or <c>1&gt;</c> prefix, and the indentation that follows the prefix.</summary>
        private static string StripLine(string line, out int indent)
        {
            string text = line.TrimEnd();
            int index = 0;

            int digits = 0;
            while (index < text.Length && char.IsDigit(text[index]))
            {
                index++;
                digits++;
            }

            if (digits > 0 && index < text.Length && text[index] == '>')
            {
                index++;
                if (index < text.Length && text[index] == ' ')
                    index++;
            }
            else
            {
                index = 0;
            }

            const string PanePrefix = "[CMake]";
            if (index + PanePrefix.Length <= text.Length && string.CompareOrdinal(text, index, PanePrefix, 0, PanePrefix.Length) == 0)
            {
                index += PanePrefix.Length;
                if (index < text.Length && text[index] == ' ')
                    index++;
            }

            indent = 0;
            while (index + indent < text.Length && (text[index + indent] == ' ' || text[index + indent] == '\t'))
                indent++;

            return text.Substring(index + indent);
        }

        private static string JoinMessage(string headerText, List<string> explanation)
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(headerText))
                parts.Add(headerText.Trim());

            foreach (string line in explanation)
            {
                string trimmed = line.Trim();
                if (trimmed.Length > 0)
                    parts.Add(trimmed);
            }

            return string.Join("\n", parts);
        }

        /// <summary>Path relative to the open folder when CMake printed a path inside it, otherwise the path as CMake printed it with Windows separators.</summary>
        private static string NormalizeFile(string file, string folderDirectory, string projectDirectory)
        {
            string trimmed = file == null ? null : file.Trim().Replace('/', '\\');
            if (string.IsNullOrEmpty(trimmed))
                return null;

            if (string.IsNullOrEmpty(folderDirectory) || string.IsNullOrEmpty(projectDirectory))
                return trimmed;

            try
            {
                string folder = Path.GetFullPath(folderDirectory).TrimEnd('\\');
                string full = Path.GetFullPath(Path.Combine(projectDirectory, trimmed));
                if (full.StartsWith(folder + "\\", StringComparison.OrdinalIgnoreCase))
                    return full.Substring(folder.Length + 1);

                return full;
            }
            catch (Exception)
            {
                return trimmed;
            }
        }
    }
}
