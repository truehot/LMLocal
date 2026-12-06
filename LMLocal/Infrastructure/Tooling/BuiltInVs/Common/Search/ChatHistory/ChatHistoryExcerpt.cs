using System.Collections.Generic;
using System.Text;
using LMLocal.Core.Common;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.ChatHistory
{
    /// <summary>
    /// Shortens the question and the answer of a matched turn to the part worth showing.
    /// </summary>
    internal static class ChatHistoryExcerpt
    {
        /// <summary>Longest text of one field, in characters; "..." follows a text cut at it.</summary>
        public const int MaxLength = 300;

        /// <summary>Longest first or last line of a long question, in characters.</summary>
        public const int MaxLineLength = 150;

        /// <summary>Shortest text worth keeping under a heading: with less room the heading is dropped together with its lines.</summary>
        public const int MinTailLength = 40;

        /// <summary>Lines kept under one heading.</summary>
        private const int LinesUnderHeading = 2;

        /// <summary>Highest heading level of Markdown.</summary>
        private const int MaxHeadingLevel = 6;

        /// <summary>
        /// The question as the result shows it: the whole text when it is short, otherwise its first and last line.
        /// </summary>
        public static string Question(string question)
        {
            string text = PromptText.Excerpt(question, MaxLength, MaxLineLength);

            return text.Length == 0 ? null : text;
        }

        /// <summary>
        /// The answer as the result shows it: the text before the first heading plus every heading with the lines under it.
        /// </summary>
        public static string Answer(string answer)
        {
            string text = PromptText.NormalizeText(answer);
            if (text.Length == 0)
                return null;

            if (text.Length <= MaxLength)
                return text;

            List<Block> blocks = SplitIntoBlocks(text);
            if (blocks.Count == 0)
                return PromptText.Truncate(text, MaxLength);

            var excerpt = new StringBuilder(MaxLength);
            int textEnd = 0;

            foreach (Block block in blocks)
            {
                if (block.Heading == null)
                {
                    AppendLines(excerpt, block.Lines);
                }
                else if (!AppendHeadingBlock(excerpt, block))
                {
                    excerpt.Length = textEnd;
                    break;
                }

                if (block.Lines.Count > 0)
                    textEnd = excerpt.Length;
            }

            return excerpt.Length > 0 ? excerpt.ToString() : PromptText.Truncate(text, MaxLength);
        }

        /// <summary>
        /// Splits the answer into the text before the first heading and one block per heading; an empty list when there is no heading.
        /// </summary>
        private static List<Block> SplitIntoBlocks(string text)
        {
            var blocks = new List<Block>();
            var lead = new List<string>();
            Block current = null;
            int contentLines = 0;

            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.Trim();

                if (IsHeading(line))
                {
                    if (current != null)
                        blocks.Add(current);

                    current = new Block(line, new List<string>());
                    contentLines = 0;
                    continue;
                }

                if (line.Length == 0 || PromptText.IsSeparatorLine(line))
                    continue;

                if (current == null)
                {
                    lead.Add(line);
                    continue;
                }

                if (contentLines < LinesUnderHeading)
                {
                    current.Lines.Add(line);
                    contentLines++;
                }
            }

            if (current != null)
                blocks.Add(current);

            if (blocks.Count > 0 && lead.Count > 0)
                blocks.Insert(0, new Block(null, lead));

            return blocks;
        }

        /// <summary>
        /// Appends a heading with the lines under it, cutting the last one; false when the heading is not worth adding at all.
        /// </summary>
        private static bool AppendHeadingBlock(StringBuilder excerpt, Block block)
        {
            int room = MaxLength - excerpt.Length - (excerpt.Length > 0 ? 1 : 0);
            if (block.Heading.Length > room)
                return false;

            int tailRoom = room - block.Heading.Length - 1;
            if (block.Lines.Count > 0 && tailRoom < MinTailLength)
                return false;

            TryAppendLine(excerpt, block.Heading);
            AppendLines(excerpt, block.Lines);
            return true;
        }

        /// <summary>
        /// Appends one line, cutting it at the budget; false when the line did not fit whole.
        /// </summary>
        private static bool TryAppendLine(StringBuilder excerpt, string line)
        {
            int separator = excerpt.Length > 0 ? 1 : 0;
            int room = MaxLength - excerpt.Length - separator;
            if (room <= 0)
                return false;

            if (separator == 1)
                excerpt.Append('\n');

            if (line.Length <= room)
            {
                excerpt.Append(line);
                return true;
            }

            excerpt.Append(PromptText.Truncate(line, room));
            return false;
        }

        private static void AppendLines(StringBuilder excerpt, List<string> lines)
        {
            foreach (string line in lines)
            {
                if (!TryAppendLine(excerpt, line))
                    return;
            }
        }

        /// <summary>
        /// True for a Markdown ATX heading: one to six '#' followed by a space and some text.
        /// </summary>
        private static bool IsHeading(string line)
        {
            int level = 0;
            while (level < line.Length && line[level] == '#')
                level++;

            return level > 0 && level <= MaxHeadingLevel
                && level < line.Length && line[level] == ' '
                && line.Length > level + 1;
        }

        /// <summary>One piece of the answer: the text before the first heading, or a heading with the lines kept under it.</summary>
        private sealed class Block
        {
            public Block(string heading, List<string> lines)
            {
                Heading = heading;
                Lines = lines;
            }

            /// <summary>Heading line; null for the text before the first heading.</summary>
            public string Heading { get; }

            /// <summary>Content lines: everything before the first heading, or the lines under it.</summary>
            public List<string> Lines { get; }
        }
    }
}
