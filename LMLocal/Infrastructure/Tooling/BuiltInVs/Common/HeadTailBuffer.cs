using System;
using System.Text;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common
{
    /// <summary>
    /// Text buffer capped at a number of chars: a stream within the cap is kept whole; a longer one keeps its first
    /// chars and its last <see cref="TailSize"/> chars, so the run summary printed last survives a huge log. It can be read
    /// while a child process that outlived the command still writes to it.
    /// </summary>
    internal sealed class HeadTailBuffer
    {
        /// <summary>
        /// Start of the line that replaces the dropped middle of a stream; the lines on either side are not adjacent.
        /// </summary>
        public const string TruncationMarkerPrefix = "[output truncated:";

        /// <summary>
        /// Part of the cap kept for the end of a truncated stream, where the run summary is printed.
        /// </summary>
        private const int TailSize = 64 * 1024;

        private readonly object _sync = new object();
        private readonly StringBuilder _head = new StringBuilder();
        private readonly StringBuilder _tail = new StringBuilder();
        private readonly int _headSize;
        private readonly int _tailSize;
        private long _droppedChars;

        public HeadTailBuffer(int maxSize)
        {
            _tailSize = Math.Min(TailSize, maxSize / 4);
            _headSize = maxSize - _tailSize;
        }

        /// <summary>
        /// True when the stream was longer than the cap and its middle is not kept.
        /// </summary>
        public bool Truncated
        {
            get
            {
                lock (_sync)
                    return SkippedChars > 0;
            }
        }

        private long SkippedChars => _droppedChars + Math.Max(0, _tail.Length - _tailSize);

        public void AppendLine(string data)
        {
            if (string.IsNullOrEmpty(data))
                return;

            Append(data);
            Append(Environment.NewLine);
        }

        /// <summary>
        /// Appends a chunk of the stream; the middle of a chunk beyond the cap is dropped.
        /// </summary>
        public void Append(string text)
        {
            if (string.IsNullOrEmpty(text))
                return;

            lock (_sync)
            {
                int toHead = Math.Min(text.Length, _headSize - _head.Length);
                if (toHead > 0)
                    _head.Append(text, 0, toHead);
                if (toHead == text.Length)
                    return;

                _tail.Append(text, toHead, text.Length - toHead);

                // Trimmed in batches: removing from the front of a StringBuilder on every line would be quadratic.
                if (_tail.Length > 2 * _tailSize)
                {
                    int excess = _tail.Length - _tailSize;
                    _tail.Remove(0, excess);
                    _droppedChars += excess;
                }
            }
        }

        public override string ToString()
        {
            lock (_sync)
                return BuildText();
        }

        private string BuildText()
        {
            long skipped = SkippedChars;
            if (skipped == 0)
                return _head.ToString() + _tail.ToString();

            string tail = _tail.ToString(_tail.Length - _tailSize, _tailSize);

            // Start the kept end at a line boundary, unless the whole end is one line.
            int lineEnd = tail.IndexOf('\n');
            if (lineEnd >= 0 && lineEnd < tail.Length - 1)
            {
                skipped += lineEnd + 1;
                tail = tail.Substring(lineEnd + 1);
            }

            var sb = new StringBuilder(_head.Length + tail.Length + 80);
            sb.Append(_head);
            if (_head.Length > 0 && _head[_head.Length - 1] != '\n')
                sb.AppendLine();
            sb.AppendLine($"{TruncationMarkerPrefix} {skipped} chars skipped]");
            sb.Append(tail);
            return sb.ToString();
        }
    }
}
