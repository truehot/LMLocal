using System;
using System.Collections.Generic;
using System.Text;

namespace LMLocal.Application.SubAgents
{
    /// <summary>
    /// Watches the answer of one SubAgent round and reports a loop: the tail of the answer keeps repeating the same block of lines.
    /// </summary>
    internal sealed class RepeatedAnswerDetector
    {
        /// <summary>Number of identical blocks in a row that makes a loop.</summary>
        internal const int Repeats = 3;

        /// <summary>Shortest text the repeated blocks must add up to, in characters.</summary>
        internal const int MinRepeatedChars = 1500;

        /// <summary>Longest block, in lines, the detector looks for.</summary>
        internal const int MaxBlockLines = 300;

        private readonly StringBuilder _pendingText = new StringBuilder();
        private readonly List<string> _lines = new List<string>();
        private readonly List<int> _charsBefore = new List<int> { 0 };
        private readonly int[] _trailingMatches = new int[MaxBlockLines + 1];

        /// <summary>True once the rule has fired.</summary>
        internal bool Fired { get; private set; }

        /// <summary>Length of the repeating block in lines; meaningful once the rule has fired.</summary>
        internal int BlockLines { get; private set; }

        /// <summary>First line of the repeating block; meaningful once the rule has fired.</summary>
        internal string FirstLine { get; private set; }

        /// <summary>
        /// Adds the next piece of the answer and returns true once the rule has fired. Pieces may end mid-line, so an
        /// unfinished line waits for the piece that closes it.
        /// </summary>
        internal bool Add(string text)
        {
            if (Fired)
                return true;

            if (string.IsNullOrEmpty(text))
                return false;

            int scanStart = _pendingText.Length;
            _pendingText.Append(text);

            int lineStart = 0;
            for (int i = scanStart; i < _pendingText.Length && !Fired; i++)
            {
                if (_pendingText[i] != '\n')
                    continue;

                AddLine(_pendingText.ToString(lineStart, i - lineStart));
                lineStart = i + 1;
            }

            if (lineStart > 0)
                _pendingText.Remove(0, lineStart);

            return Fired;
        }

        /// <summary>
        /// Stores one finished line and compares it with the line one, two, ... blocks before it, so a new line costs
        /// one comparison per block length and the text is never scanned again.
        /// </summary>
        private void AddLine(string rawLine)
        {
            string line = rawLine.TrimEnd();
            if (line.Length == 0)
                return;

            _lines.Add(line);
            _charsBefore.Add(_charsBefore[_charsBefore.Count - 1] + line.Length);

            int last = _lines.Count - 1;
            int longestBlock = Math.Min(MaxBlockLines, last);

            for (int block = 1; block <= longestBlock; block++)
            {
                _trailingMatches[block] = string.Equals(_lines[last], _lines[last - block], StringComparison.Ordinal)
                    ? _trailingMatches[block] + 1
                    : 0;
            }

            for (int block = 1; block <= longestBlock; block++)
            {
                if (_trailingMatches[block] < (Repeats - 1) * block)
                    continue;

                int firstRepeatedLine = last - _trailingMatches[block] - block + 1;
                if (_charsBefore[last + 1] - _charsBefore[firstRepeatedLine] < MinRepeatedChars)
                    continue;

                Fired = true;
                BlockLines = block;
                FirstLine = _lines[last - block + 1];
                return;
            }
        }
    }
}
