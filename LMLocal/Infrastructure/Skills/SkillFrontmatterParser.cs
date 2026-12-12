using System;
using System.Collections.Generic;
using System.Globalization;
using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace LMLocal.Infrastructure.Skills
{
    /// <summary>Frontmatter of a SKILL.md file: the two fields the catalog uses, the body below it and a parse error.</summary>
    internal sealed class SkillFrontmatter
    {
        /// <summary>Creates the parsed file; <paramref name="error"/> is set instead of the fields when the YAML is broken.</summary>
        public SkillFrontmatter(string name, string description, string body, string error = null)
        {
            Name = name;
            Description = description;
            Body = body ?? string.Empty;
            Error = error;
        }

        /// <summary>Value of the "name" key; null when the file has no frontmatter or no name.</summary>
        public string Name { get; }

        /// <summary>Value of the "description" key; null when absent.</summary>
        public string Description { get; }

        /// <summary>Text of the file below the frontmatter, or the whole file when it has none.</summary>
        public string Body { get; }

        /// <summary>Why the frontmatter cannot be used, with the line of a YAML error; null when it was parsed.</summary>
        public string Error { get; }
    }

    /// <summary>Reads the frontmatter of SKILL.md with YamlDotNet.</summary>
    internal static class SkillFrontmatterParser
    {
        /// <summary>Line that opens and closes the frontmatter.</summary>
        internal const string Delimiter = "---";

        /// <summary>Longest YAML error message kept, in characters.</summary>
        private const int MaxErrorLength = 300;

        /// <summary>Parses the file text; a file without frontmatter is a body without name and description.</summary>
        public static SkillFrontmatter Parse(string text)
        {
            if (text == null)
                return new SkillFrontmatter(null, null, string.Empty);

            if (text.Length > 0 && text[0] == '\uFEFF')
                text = text.Substring(1);

            int firstBreak = text.IndexOf('\n');
            string firstLine = (firstBreak < 0 ? text : text.Substring(0, firstBreak)).Trim();

            if (!string.Equals(firstLine, Delimiter, StringComparison.Ordinal))
                return new SkillFrontmatter(null, null, text.Trim());

            int yamlStart = firstBreak < 0 ? text.Length : firstBreak + 1;
            int closingStart = FindDelimiterLine(text, yamlStart);

            if (closingStart < 0)
                return new SkillFrontmatter(null, null, string.Empty, "frontmatter is not closed by '---'");

            string yaml = text.Substring(yamlStart, closingStart - yamlStart);
            int bodyStart = text.IndexOf('\n', closingStart);
            string body = bodyStart < 0 ? string.Empty : text.Substring(bodyStart + 1);

            Dictionary<string, object> values;
            try
            {
                values = new DeserializerBuilder().Build().Deserialize<Dictionary<string, object>>(yaml);
            }
            catch (YamlException ex)
            {
                return new SkillFrontmatter(null, null, string.Empty, FormatYamlError(ex, yaml));
            }
            catch (Exception ex)
            {
                return new SkillFrontmatter(null, null, string.Empty, "YAML error: " + FirstLine(ex.Message));
            }

            return new SkillFrontmatter(ReadString(values, "name"), ReadString(values, "description"), body.Trim());
        }

        /// <summary>Index of the first line that is exactly the delimiter, or -1 when the frontmatter is not closed.</summary>
        private static int FindDelimiterLine(string text, int start)
        {
            int index = start;

            while (index <= text.Length)
            {
                int lineEnd = text.IndexOf('\n', index);
                string line = (lineEnd < 0 ? text.Substring(index) : text.Substring(index, lineEnd - index)).Trim();

                if (string.Equals(line, Delimiter, StringComparison.Ordinal))
                    return index;

                if (lineEnd < 0)
                    return -1;

                index = lineEnd + 1;
            }

            return -1;
        }

        /// <summary>Reads the name and description keys; every other key, including the "who may call it" ones, is ignored.</summary>
        private static string ReadString(Dictionary<string, object> values, string key)
        {
            if (values == null || !values.TryGetValue(key, out object value) || value == null)
                return null;

            string text = Convert.ToString(value, CultureInfo.InvariantCulture);
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }

        /// <summary>Message of a YAML error with the line of the file; an error at the end of the stream gets the last line read.</summary>
        private static string FormatYamlError(YamlException ex, string yaml)
        {
            long line = ex.Start.Line;
            int lastContentLine = LastContentLine(yaml);

            if (lastContentLine > 0 && line > lastContentLine)
                line = lastContentLine;

            string message = FirstLine(ex.Message);

            return line > 0
                ? $"YAML error at line {line + 1}: {message}"
                : "YAML error: " + message;
        }

        /// <summary>Number (from 1) of the last line of the frontmatter that holds anything, or 0 when it is empty.</summary>
        private static int LastContentLine(string yaml)
        {
            if (string.IsNullOrEmpty(yaml))
                return 0;

            string[] lines = yaml.Replace("\r\n", "\n").Split('\n');
            int last = 0;

            for (int index = 0; index < lines.Length; index++)
            {
                if (lines[index].Trim().Length > 0)
                    last = index + 1;
            }

            return last;
        }

        /// <summary>First line of a message, shortened, so the tip line and the log keep one row.</summary>
        private static string FirstLine(string message)
        {
            if (string.IsNullOrEmpty(message))
                return string.Empty;

            int end = message.IndexOfAny(new[] { '\r', '\n' });
            string line = (end < 0 ? message : message.Substring(0, end)).Trim();

            return line.Length > MaxErrorLength ? line.Substring(0, MaxErrorLength) : line;
        }
    }
}
