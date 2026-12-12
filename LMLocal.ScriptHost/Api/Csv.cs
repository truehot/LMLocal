using System.Collections.Generic;
using System.Text;

namespace LMLocal.ScriptHost.Api
{
    /// <summary>
    /// CSV reading of the script: quotes, doubled quotes inside a field and line breaks inside a quoted field.
    /// </summary>
    public static class Csv
    {
        /// <summary>
        /// Parses CSV text into rows of fields; a quoted field keeps its delimiters and line breaks, <c>""</c> becomes one quote.
        /// </summary>
        public static List<string[]> Parse(string text, char delimiter = ',')
        {
            var rows = new List<string[]>();

            if (string.IsNullOrEmpty(text))
                return rows;

            var fields = new List<string>();
            var field = new StringBuilder();
            bool inQuotes = false;
            bool fieldStarted = false;

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];

                if (inQuotes)
                {
                    if (c == '"')
                    {
                        bool isEscapedQuote = i + 1 < text.Length && text[i + 1] == '"';
                        if (isEscapedQuote)
                        {
                            field.Append('"');
                            i++;
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        field.Append(c);
                    }

                    continue;
                }

                if (c == '"' && !fieldStarted)
                {
                    inQuotes = true;
                    fieldStarted = true;
                    continue;
                }

                if (c == delimiter)
                {
                    fields.Add(field.ToString());
                    field.Length = 0;
                    fieldStarted = false;
                    continue;
                }

                if (c == '\r' || c == '\n')
                {
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                        i++;

                    fields.Add(field.ToString());
                    field.Length = 0;
                    fieldStarted = false;
                    rows.Add(fields.ToArray());
                    fields.Clear();
                    continue;
                }

                field.Append(c);
                fieldStarted = true;
            }

            if (fieldStarted || field.Length > 0 || fields.Count > 0)
            {
                fields.Add(field.ToString());
                rows.Add(fields.ToArray());
            }

            return rows;
        }
    }
}
