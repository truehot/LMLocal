using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using LMLocal.ScriptHost.Protocol;

namespace LMLocal.ScriptHost.Api
{
    /// <summary>
    /// Size and last write time of a file the host allowed the script to see.
    /// </summary>
    public sealed class FileEntry
    {
        public FileEntry(string path, long size, string modifiedUtc)
        {
            Path = path;
            Size = size;
            ModifiedUtc = modifiedUtc;
        }

        /// <summary>Path as the host resolved it: solution-relative, alias-prefixed or a scratch name.</summary>
        public string Path { get; private set; }

        /// <summary>Size in bytes.</summary>
        public long Size { get; private set; }

        /// <summary>Last write time (UTC) as a sortable string, <c>yyyy-MM-dd HH:mm:ss</c>.</summary>
        public string ModifiedUtc { get; private set; }

        public override string ToString()
        {
            return Path + " (" + Size.ToString(CultureInfo.InvariantCulture) + " bytes, " + ModifiedUtc + ")";
        }
    }

    /// <summary>
    /// Shared implementation of the read calls: the host resolves the path, reads the bytes and answers one call at a time.
    /// </summary>
    internal static class BrokerFileReader
    {
        private const int DefaultPageSize = 1000;

        internal static string ReadAllText(string prefix, string path)
        {
            return BrokerChannel.CallText(prefix + ".read_all_text", path ?? string.Empty);
        }

        internal static string[] ReadAllLines(string prefix, string path)
        {
            return LineSplitter.Split(ReadAllText(prefix, path));
        }

        internal static IEnumerable<string> ReadLines(string prefix, string path)
        {
            return new PagedLines(prefix, path ?? string.Empty, DefaultPageSize, null);
        }

        /// <summary>The first lines only: the host is never asked for more than <paramref name="count"/> lines.</summary>
        internal static IEnumerable<string> ReadLines(string prefix, string path, int count)
        {
            return new PagedLines(prefix, path ?? string.Empty, DefaultPageSize, Math.Max(0, count));
        }

        internal static string[] ReadTailLines(string prefix, string path, int count)
        {
            int bounded = count < 0 ? 0 : count;
            BrokerReply reply = BrokerChannel.Send(prefix + ".read_tail_lines", path ?? string.Empty, bounded.ToString(CultureInfo.InvariantCulture));
            return reply.Lines == null ? new string[0] : reply.Lines.ToArray();
        }

        internal static bool Exists(string prefix, string path)
        {
            return BrokerChannel.Send(prefix + ".exists", path ?? string.Empty).Found == true;
        }

        internal static FileEntry GetInfo(string prefix, string path)
        {
            BrokerReply reply = BrokerChannel.Send(prefix + ".get_info", path ?? string.Empty);
            return ToEntry(reply.Value ?? path, reply);
        }

        internal static FileEntry[] FindFiles(string prefix, string glob)
        {
            BrokerReply reply = BrokerChannel.Send(prefix + ".find_files", glob ?? string.Empty);

            if (reply.Entries == null)
                return new FileEntry[0];

            var result = new FileEntry[reply.Entries.Count];
            for (int i = 0; i < reply.Entries.Count; i++)
            {
                BrokerFileEntry entry = reply.Entries[i];
                result[i] = new FileEntry(entry.Path, entry.Size, entry.ModifiedUtc);
            }

            return result;
        }

        private static FileEntry ToEntry(string path, BrokerReply reply)
        {
            return new FileEntry(path, reply.Size ?? 0, reply.ModifiedUtc);
        }

        /// <summary>
        /// Lazily requested pages of lines: the host sends one page per call, so a large file costs memory page by page.
        /// </summary>
        private sealed class PagedLines : IEnumerable<string>, IEnumerator<string>
        {
            private readonly string _prefix;
            private readonly string _path;
            private readonly int _pageSize;
            private readonly int? _limit;

            private List<string> _page;
            private int _indexOnPage;
            private int _offset;
            private bool _started;
            private bool _finished;

            internal PagedLines(string prefix, string path, int pageSize, int? limit)
            {
                _prefix = prefix;
                _path = path;
                _pageSize = pageSize;
                _limit = limit;
            }

            public string Current { get; private set; }

            object IEnumerator.Current => Current;

            public IEnumerator<string> GetEnumerator()
            {
                return new PagedLines(_prefix, _path, _pageSize, _limit);
            }

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

            public bool MoveNext()
            {
                while (true)
                {
                    if (_page != null && _indexOnPage < _page.Count)
                    {
                        Current = _page[_indexOnPage];
                        _indexOnPage++;
                        return true;
                    }

                    if (_finished || _offset >= _limit || !LoadNextPage())
                        return false;
                }
            }

            private bool LoadNextPage()
            {
                _started = true;
                int size = _limit.HasValue ? Math.Min(_pageSize, _limit.Value - _offset) : _pageSize;
                BrokerReply reply = BrokerChannel.Send(
                    _prefix + ".read_lines",
                    _path,
                    _offset.ToString(CultureInfo.InvariantCulture),
                    size.ToString(CultureInfo.InvariantCulture));

                _page = reply.Lines ?? new List<string>();
                _indexOnPage = 0;
                _offset += _page.Count;

                if (_page.Count == 0 || reply.EndOfStream == true)
                    _finished = true;

                return _page.Count > 0;
            }

            public void Reset()
            {
                throw new NotSupportedException("The line stream cannot be restarted; call ReadLines again.");
            }

            /// <summary>Tells the host that the rest of an unfinished read is not wanted, so its file handle does not wait for the end of the script.</summary>
            public void Dispose()
            {
                if (!_started || _finished)
                    return;

                _finished = true;

                try
                {
                    BrokerChannel.Send(_prefix + ".close_lines", _path);
                }
                catch (Exception ex) when (ex is ScriptApiException || ex is IOException)
                {
                }
            }
        }
    }

    /// <summary>
    /// Splits host text into lines without copying the whole file again for every line.
    /// </summary>
    internal static class LineSplitter
    {
        internal static string[] Split(string text)
        {
            if (string.IsNullOrEmpty(text))
                return new string[0];

            var lines = new List<string>();
            int start = 0;

            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c != '\r' && c != '\n')
                    continue;

                lines.Add(text.Substring(start, i - start));

                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                    i++;

                start = i + 1;
            }

            if (start <= text.Length - 1)
                lines.Add(text.Substring(start));

            return lines.ToArray();
        }
    }
}
