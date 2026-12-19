using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting
{
    /// <summary>One line read by <see cref="BoundedLineReader"/>: its first characters and its real length.</summary>
    internal sealed class BoundedLine
    {
        public BoundedLine(string text, long length)
        {
            Text = text;
            Length = length;
        }

        /// <summary>The line, cut to the reader's limit.</summary>
        public string Text { get; }

        /// <summary>Characters the line really has, without its line break.</summary>
        public long Length { get; }

        public bool IsCut => Length > Text.Length;
    }

    /// <summary>
    /// Reads lines like <see cref="TextReader.ReadLine"/>, but keeps at most <see cref="MaxLineChars"/> characters of each, so
    /// one huge line in a file or a pipe never becomes one huge string in Visual Studio; the rest of a long line is skipped.
    /// </summary>
    internal sealed class BoundedLineReader : IDisposable
    {
        private readonly TextReader _reader;
        private readonly CancellationToken _stop;
        private readonly char[] _buffer = new char[8192];
        private int _position;
        private int _length;
        private bool _skipLineFeed;

        public BoundedLineReader(TextReader reader, int maxLineChars, CancellationToken stop = default)
        {
            _reader = reader ?? throw new ArgumentNullException(nameof(reader));
            if (maxLineChars <= 0)
                throw new ArgumentOutOfRangeException(nameof(maxLineChars));
            MaxLineChars = maxLineChars;
            _stop = stop;
        }

        public int MaxLineChars { get; }

        /// <summary>The next line, or null at the end.</summary>
        public BoundedLine ReadLine()
        {
            var text = new StringBuilder();
            long length = 0;
            bool any = false;

            while (true)
            {
                if (_position == _length)
                {
                    if (!Fill())
                        return any ? new BoundedLine(text.ToString(), length) : null;
                    continue;
                }

                any = true;
                if (Scan(text, ref length))
                    return new BoundedLine(text.ToString(), length);
            }
        }

        /// <summary>The next line, or null at the end.</summary>
        public async Task<BoundedLine> ReadLineAsync()
        {
            var text = new StringBuilder();
            long length = 0;
            bool any = false;

            while (true)
            {
                if (_position == _length)
                {
                    if (!await FillAsync().ConfigureAwait(false))
                        return any ? new BoundedLine(text.ToString(), length) : null;
                    continue;
                }

                any = true;
                if (Scan(text, ref length))
                    return new BoundedLine(text.ToString(), length);
            }
        }

        /// <summary>True when no line is left.</summary>
        public bool EndOfStream
        {
            get
            {
                while (_position == _length)
                {
                    if (!Fill())
                        return true;
                }
                return false;
            }
        }

        public void Dispose() => _reader.Dispose();

        /// <summary>Takes characters of the buffer up to a line break; true when the line ended.</summary>
        private bool Scan(StringBuilder text, ref long length)
        {
            int start = _position;
            while (_position < _length)
            {
                char c = _buffer[_position];
                if (c == '\n' || c == '\r')
                {
                    Append(text, start, _position - start, ref length);
                    _position++;
                    _skipLineFeed = c == '\r';
                    SkipPendingLineFeed();
                    return true;
                }

                _position++;
            }

            Append(text, start, _position - start, ref length);
            return false;
        }

        private void Append(StringBuilder text, int start, int count, ref long length)
        {
            int room = MaxLineChars - text.Length;
            if (room > 0)
                text.Append(_buffer, start, Math.Min(room, count));
            length += count;
        }

        private void SkipPendingLineFeed()
        {
            if (!_skipLineFeed || _position == _length)
                return;
            if (_buffer[_position] == '\n')
                _position++;
            _skipLineFeed = false;
        }

        private bool Fill()
        {
            _stop.ThrowIfCancellationRequested();
            _position = 0;
            _length = _reader.Read(_buffer, 0, _buffer.Length);
            return AfterFill();
        }

        private async Task<bool> FillAsync()
        {
            _stop.ThrowIfCancellationRequested();
            _position = 0;
            _length = await _reader.ReadAsync(_buffer, 0, _buffer.Length).ConfigureAwait(false);
            return AfterFill();
        }

        /// <summary>Skips the "\n" of a "\r\n" split between two reads.</summary>
        private bool AfterFill()
        {
            if (_length <= 0)
            {
                _length = 0;
                return false;
            }

            SkipPendingLineFeed();
            return true;
        }
    }
}
