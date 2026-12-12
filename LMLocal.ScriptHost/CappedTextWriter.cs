using System;
using System.IO;
using System.Text;

namespace LMLocal.ScriptHost
{
    /// <summary>
    /// Console writer of the script that keeps its text in memory up to a hard cap, so a script that prints in a loop cannot exhaust the process.
    /// </summary>
    internal sealed class CappedTextWriter : TextWriter
    {
        private readonly StringBuilder _buffer = new StringBuilder();
        private readonly int _capacity;

        internal CappedTextWriter(int capacity)
        {
            _capacity = Math.Max(0, capacity);
        }

        /// <summary>True when the script printed more than the cap and the tail was dropped.</summary>
        internal bool Truncated { get; private set; }

        public override Encoding Encoding => Encoding.UTF8;

        internal string GetText() => _buffer.ToString();

        public override void Write(char value)
        {
            if (_buffer.Length >= _capacity)
            {
                Truncated = true;
                return;
            }

            _buffer.Append(value);
        }

        public override void Write(string value)
        {
            if (string.IsNullOrEmpty(value))
                return;

            Append(value, 0, value.Length);
        }

        public override void Write(char[] buffer, int index, int count)
        {
            if (buffer == null || count <= 0)
                return;

            Append(buffer, index, count);
        }

        public override void Flush()
        {
        }

        private void Append(string value, int index, int count)
        {
            int free = _capacity - _buffer.Length;
            if (free <= 0)
            {
                Truncated = true;
                return;
            }

            if (count > free)
            {
                count = free;
                Truncated = true;
            }

            _buffer.Append(value, index, count);
        }

        private void Append(char[] value, int index, int count)
        {
            int free = _capacity - _buffer.Length;
            if (free <= 0)
            {
                Truncated = true;
                return;
            }

            if (count > free)
            {
                count = free;
                Truncated = true;
            }

            _buffer.Append(value, index, count);
        }
    }
}
