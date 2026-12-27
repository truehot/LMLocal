using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing;
using Microsoft.Win32.SafeHandles;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting
{
    /// <summary>What one script run may read and write.</summary>
    internal sealed class ScriptBrokerOptions
    {
        /// <summary>Directory of the open solution; null when no solution is open, then <c>Solution.*</c> fails.</summary>
        public string SolutionDirectory { get; set; }

        /// <summary>Read-only folders by alias (<c>chathistory</c> → full path).</summary>
        public IReadOnlyDictionary<string, string> ReadFolders { get; set; } = new Dictionary<string, string>();

        /// <summary>The session's scratch folder, created on the first write.</summary>
        public string ScratchFolder { get; set; }

        /// <summary>The <c>LMLocalChat</c> folder: whatever the read folders say, only its log folders and Scratch are read.</summary>
        public string ProtectedFolder { get; set; }

        public long MaxFileBytes { get; set; } = 32L * 1024 * 1024;

        /// <summary>Text the run may receive in total; <c>ReadLines</c> spends it page by page.</summary>
        public long MaxTransferBytes { get; set; } = 128L * 1024 * 1024;

        public long MaxScratchFileBytes { get; set; } = 32L * 1024 * 1024;

        public int MaxScratchFiles { get; set; } = 500;

        public int MaxFoundFiles { get; set; } = 2000;

        public int MaxPageLines { get; set; } = 5000;

        /// <summary>Longest line a read returns; a longer one is refused, so it never becomes one huge string in Visual Studio.</summary>
        public int MaxLineChars { get; set; } = 1000000;

        /// <summary>Characters one <c>ReadLines</c> page carries at most; the script asks for the next page.</summary>
        public long MaxPageChars { get; set; } = 4L * 1024 * 1024;
    }

    /// <summary>
    /// The host side of <c>Solution</c>, <c>Files</c> and <c>Scratch</c>: every path is checked as text and again as the real
    /// path of the opened file, so a junction or symbolic link cannot lead a read outside its folder.
    /// </summary>
    internal sealed class ScriptBroker : IScriptCallHandler, IDisposable
    {
        private const string SolutionPrefix = "solution";
        private const string FilesPrefix = "files";
        private const string ScratchPrefix = "scratch";

        /// <summary>Files one run keeps open at once; the handle of the least recently read file is given up and reopened at the stored offset.</summary>
        internal const int MaxOpenCursors = 16;

        /// <summary>Directory entries one <c>find_files</c> looks at, so a huge folder cannot hang the run.</summary>
        private const int MaxScannedEntries = 50000;

        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        private readonly ScriptBrokerOptions _options;
        private readonly Dictionary<string, string> _realRoots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, LineCursor> _cursors = new Dictionary<string, LineCursor>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _scratchWritten = new List<string>();
        private long _transferred;
        private long _cursorClock;
        private CancellationToken _stop;

        public ScriptBroker(ScriptBrokerOptions options)
        {
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        /// <summary>Scratch files this run created or changed, as <c>scratch:name</c>.</summary>
        public IReadOnlyList<string> ScratchWritten => _scratchWritten;

        public long TransferredBytes => _transferred;

        /// <summary>Called at each cancellation checkpoint of a read, so a test can stop the run at an exact point after the file is open.</summary>
        internal Action ReadCheckpoint { get; set; }

        public ScriptReplyMessage Handle(ScriptCallMessage call) => Handle(call, CancellationToken.None);

        /// <summary>Answers one call for the sandbox; the file commands stay synchronous, so the answer is ready at once.</summary>
        public Task<ScriptReplyMessage> HandleAsync(ScriptCallMessage call, CancellationToken stop)
        {
            return Task.FromResult(Handle(call, stop));
        }

        /// <summary>Answers one call; <paramref name="stop"/> ends a long read when the run is stopped.</summary>
        public ScriptReplyMessage Handle(ScriptCallMessage call, CancellationToken stop)
        {
            _stop = stop;
            stop.ThrowIfCancellationRequested();
            if (call == null || string.IsNullOrEmpty(call.Call))
                return ScriptReplyMessage.Failure(call?.Id ?? 0, "Empty call.");

            int dot = call.Call.IndexOf('.');
            if (dot <= 0)
                return ScriptReplyMessage.Failure(call.Id, "Unknown call '" + call.Call + "'.");

            string prefix = call.Call.Substring(0, dot);
            string operation = call.Call.Substring(dot + 1);
            List<string> args = call.Arguments ?? new List<string>();

            if (prefix != SolutionPrefix && prefix != FilesPrefix && prefix != ScratchPrefix)
                return ScriptReplyMessage.Failure(call.Id, "Unknown call '" + call.Call + "'.");

            switch (operation)
            {
                case "read_all_text": return ReadAllText(call.Id, prefix, Arg(args, 0));
                case "read_lines": return ReadLines(call.Id, prefix, Arg(args, 0), IntArg(args, 1), IntArg(args, 2));
                case "read_tail_lines": return ReadTailLines(call.Id, prefix, Arg(args, 0), IntArg(args, 1));
                case "exists": return Exists(call.Id, prefix, Arg(args, 0));
                case "get_info": return GetInfo(call.Id, prefix, Arg(args, 0));
                case "find_files": return FindFiles(call.Id, prefix, Arg(args, 0));
                case "close_lines": return CloseLines(call.Id, prefix, Arg(args, 0));
            }

            if (prefix != ScratchPrefix)
                return ScriptReplyMessage.Failure(call.Id, "Only Scratch can be written: '" + call.Call + "' is not allowed.");

            switch (operation)
            {
                case "write_all_text": return WriteScratch(call.Id, Arg(args, 0), Arg(args, 1), append: false);
                case "append_all_text": return WriteScratch(call.Id, Arg(args, 0), Arg(args, 1), append: true);
                case "delete": return DeleteScratch(call.Id, Arg(args, 0));
            }

            return ScriptReplyMessage.Failure(call.Id, "Unknown call '" + call.Call + "'.");
        }

        public void Dispose()
        {
            foreach (LineCursor cursor in _cursors.Values)
                cursor.Dispose();
            _cursors.Clear();
        }

        /// <summary>Ends a read the script stopped on the way, so the host does not keep the file open until the end of the run.</summary>
        private ScriptReplyMessage CloseLines(int id, string prefix, string path)
        {
            ResolvedPath resolved = Resolve(prefix, path, mustExist: false);
            if (resolved.Error == null)
                CloseCursor(prefix, resolved.FullPath);

            return new ScriptReplyMessage { Id = id, Ok = true };
        }

        /// <summary>Closes the open handle of one file; the next page reopens it at the offset the script asks for.</summary>
        private void CloseCursor(string prefix, string fullPath)
        {
            string key = prefix + "|" + fullPath;
            if (!_cursors.TryGetValue(key, out LineCursor cursor))
                return;

            cursor.Dispose();
            _cursors.Remove(key);
        }

        /// <summary>Ends a read at the next checkpoint when the run was stopped.</summary>
        private void CheckStop()
        {
            ReadCheckpoint?.Invoke();
            _stop.ThrowIfCancellationRequested();
        }

        /// <summary>Closes a file that a failed or finished read left registered.</summary>
        private void DropCursor(string key, LineCursor cursor)
        {
            if (_cursors.TryGetValue(key, out LineCursor registered) && ReferenceEquals(registered, cursor))
                _cursors.Remove(key);

            cursor.Dispose();
        }

        /// <summary>Keeps at most <see cref="MaxOpenCursors"/> files open: the least recently read one gives up its descriptor.</summary>
        private void TrimCursors(string keepKey)
        {
            while (_cursors.Count > MaxOpenCursors)
            {
                string oldest = null;
                long oldestUse = long.MaxValue;

                foreach (KeyValuePair<string, LineCursor> pair in _cursors)
                {
                    if (string.Equals(pair.Key, keepKey, StringComparison.OrdinalIgnoreCase) || pair.Value.LastUsed >= oldestUse)
                        continue;

                    oldestUse = pair.Value.LastUsed;
                    oldest = pair.Key;
                }

                if (oldest == null)
                    return;

                _cursors[oldest].Dispose();
                _cursors.Remove(oldest);
            }
        }

        private ScriptReplyMessage ReadAllText(int id, string prefix, string path)
        {
            ResolvedPath resolved = Resolve(prefix, path, mustExist: true);
            if (resolved.Error != null)
                return ScriptReplyMessage.Failure(id, resolved.Error);

            using (FileStream stream = OpenChecked(resolved, out string error))
            {
                if (stream == null)
                    return ScriptReplyMessage.Failure(id, error);

                if (stream.Length > _options.MaxFileBytes)
                    return ScriptReplyMessage.Failure(id, $"'{path}' is {stream.Length} bytes, over the limit of {_options.MaxFileBytes} for one file; use ReadLines or ReadTailLines.");

                if (!Spend(stream.Length, out error))
                    return ScriptReplyMessage.Failure(id, error);

                using (var reader = new StreamReader(stream, Utf8, true))
                    return new ScriptReplyMessage { Id = id, Ok = true, Value = reader.ReadToEnd() };
            }
        }

        private ScriptReplyMessage ReadLines(int id, string prefix, string path, int offset, int count)
        {
            CheckStop();
            ResolvedPath resolved = Resolve(prefix, path, mustExist: true);
            if (resolved.Error != null)
                return ScriptReplyMessage.Failure(id, resolved.Error);

            int pageSize = Math.Max(1, Math.Min(count <= 0 ? 1000 : count, _options.MaxPageLines));
            string key = prefix + "|" + resolved.FullPath;

            if (!_cursors.TryGetValue(key, out LineCursor cursor) || cursor.Offset != offset)
            {
                if (cursor != null)
                {
                    _cursors.Remove(key);
                    cursor.Dispose();
                }

                cursor = OpenCursor(resolved, offset, out string openError);
                if (cursor == null)
                    return ScriptReplyMessage.Failure(id, openError);

                _cursors[key] = cursor;
            }

            cursor.LastUsed = ++_cursorClock;
            TrimCursors(key);

            var lines = new List<string>(Math.Min(pageSize, 1024));
            long bytes = 0;
            try
            {
                while (lines.Count < pageSize && bytes < _options.MaxPageChars)
                {
                    CheckStop();
                    BoundedLine line = cursor.Reader.ReadLine();
                    if (line == null)
                        break;

                    if (line.IsCut)
                    {
                        long number = cursor.Offset + lines.Count + 1;
                        DropCursor(key, cursor);
                        return ScriptReplyMessage.Failure(id, LineTooLong(path, number, line.Length));
                    }

                    lines.Add(line.Text);
                    bytes += line.Text.Length + 1;
                }

                cursor.Offset += lines.Count;

                if (!Spend(bytes, out string spendError))
                {
                    DropCursor(key, cursor);
                    return ScriptReplyMessage.Failure(id, spendError);
                }

                bool endOfStream = cursor.Reader.EndOfStream;
                if (endOfStream)
                    DropCursor(key, cursor);

                return new ScriptReplyMessage { Id = id, Ok = true, Lines = lines, EndOfStream = endOfStream };
            }
            catch
            {
                DropCursor(key, cursor);
                throw;
            }
        }

        /// <summary>Opens the file and skips to the requested line; the cursor is not registered yet, so a failed or cancelled skip closes the file at once.</summary>
        private LineCursor OpenCursor(ResolvedPath resolved, int offset, out string error)
        {
            FileStream stream = OpenChecked(resolved, out error);
            if (stream == null)
                return null;

            BoundedLineReader reader = null;
            try
            {
                reader = new BoundedLineReader(new StreamReader(stream, Utf8, true), _options.MaxLineChars, _stop);
                var cursor = new LineCursor(reader);
                while (cursor.Offset < offset && reader.ReadLine() != null)
                {
                    cursor.Offset++;
                    if ((cursor.Offset & 0x3FF) == 0)
                        CheckStop();
                }

                return cursor;
            }
            catch
            {
                if (reader != null)
                    reader.Dispose();
                else
                    stream.Dispose();
                throw;
            }
        }

        private ScriptReplyMessage ReadTailLines(int id, string prefix, string path, int count)
        {
            CheckStop();
            ResolvedPath resolved = Resolve(prefix, path, mustExist: true);
            if (resolved.Error != null)
                return ScriptReplyMessage.Failure(id, resolved.Error);

            int wanted = Math.Max(0, Math.Min(count, _options.MaxPageLines * 10));

            using (FileStream stream = OpenChecked(resolved, out string error))
            {
                if (stream == null)
                    return ScriptReplyMessage.Failure(id, error);

                var tail = new Queue<string>(Math.Min(wanted, 4096));
                if (wanted > 0)
                {
                    bool utf16 = HasUtf16Bom(stream);
                    long start = utf16 ? 0 : FindTailStart(stream, wanted, _stop);
                    long earliest = Math.Max(0, stream.Length - _options.MaxFileBytes);
                    bool cutStart = !utf16 && start < earliest;
                    stream.Position = cutStart ? earliest : start;

                    long chars = 0;
                    using (var reader = new BoundedLineReader(new StreamReader(stream, Utf8, !cutStart), _options.MaxLineChars, _stop))
                    {
                        if (cutStart)
                            reader.ReadLine();

                        BoundedLine line;
                        int read = 0;
                        while ((line = reader.ReadLine()) != null)
                        {
                            if (line.IsCut)
                                return ScriptReplyMessage.Failure(id, LineTooLong(path, null, line.Length));

                            tail.Enqueue(line.Text);
                            chars += line.Text.Length + 1;
                            while (tail.Count > wanted || (chars > _options.MaxFileBytes && tail.Count > 1))
                                chars -= tail.Dequeue().Length + 1;

                            if ((++read & 0x3FF) == 0)
                                CheckStop();
                        }
                    }
                }

                long total = 0;
                foreach (string item in tail)
                    total += item.Length + 1;

                if (!Spend(total, out error))
                    return ScriptReplyMessage.Failure(id, error);

                return new ScriptReplyMessage { Id = id, Ok = true, Lines = new List<string>(tail) };
            }
        }

        private string LineTooLong(string path, long? number, long length)
        {
            string which = number.HasValue ? "Line " + number.Value.ToString(CultureInfo.InvariantCulture) : "A line";
            return $"{which} of '{path}' has {length} characters, over the limit of {_options.MaxLineChars} for one line; read the file with ReadAllText if it is small enough.";
        }

        /// <summary>
        /// Byte offset where the last <paramref name="wanted"/> lines begin, found by reading backwards from the end, so a large
        /// log is not read whole; a line break that ends the file closes the last line instead of starting an empty one.
        /// </summary>
        internal static long FindTailStart(Stream stream, int wanted, CancellationToken stop = default)
        {
            const int ChunkSize = 64 * 1024;
            var buffer = new byte[ChunkSize];
            long length = stream.Length;
            long position = length;
            int breaks = 0;

            while (position > 0)
            {
                stop.ThrowIfCancellationRequested();
                int size = (int)Math.Min(ChunkSize, position);
                position -= size;
                stream.Position = position;

                int read = 0;
                while (read < size)
                {
                    int n = stream.Read(buffer, read, size - read);
                    if (n <= 0)
                        return 0;
                    read += n;
                }

                for (int i = size - 1; i >= 0; i--)
                {
                    if (buffer[i] != (byte)'\n' || position + i == length - 1)
                        continue;

                    if (++breaks == wanted)
                        return position + i + 1;
                }
            }

            return 0;
        }

        /// <summary>A UTF-16 file cannot be cut at a '\n' byte, so it is read from the start as before.</summary>
        private static bool HasUtf16Bom(Stream stream)
        {
            if (stream.Length < 2)
                return false;

            stream.Position = 0;
            int first = stream.ReadByte();
            int second = stream.ReadByte();
            return (first == 0xFF && second == 0xFE) || (first == 0xFE && second == 0xFF);
        }

        private ScriptReplyMessage Exists(int id, string prefix, string path)
        {
            ResolvedPath resolved = Resolve(prefix, path, mustExist: false);
            if (resolved.Error != null)
                return ScriptReplyMessage.Failure(id, resolved.Error);

            if (!File.Exists(resolved.FullPath))
                return new ScriptReplyMessage { Id = id, Ok = true, Found = false };

            using (FileStream stream = OpenChecked(resolved, out _))
                return new ScriptReplyMessage { Id = id, Ok = true, Found = stream != null };
        }

        private ScriptReplyMessage GetInfo(int id, string prefix, string path)
        {
            ResolvedPath resolved = Resolve(prefix, path, mustExist: true);
            if (resolved.Error != null)
                return ScriptReplyMessage.Failure(id, resolved.Error);

            using (FileStream stream = OpenChecked(resolved, out string error))
            {
                if (stream == null)
                    return ScriptReplyMessage.Failure(id, error);

                return new ScriptReplyMessage
                {
                    Id = id,
                    Ok = true,
                    Value = resolved.DisplayPath,
                    Size = stream.Length,
                    ModifiedUtc = FormatTime(File.GetLastWriteTimeUtc(resolved.FullPath))
                };
            }
        }

        private ScriptReplyMessage FindFiles(int id, string prefix, string glob)
        {
            string error = GetSearchRoots(prefix, glob, out List<FoundRoot> roots, out string pattern);
            if (error != null)
                return ScriptReplyMessage.Failure(id, error);

            Regex matcher = GlobToRegex(string.IsNullOrWhiteSpace(pattern) ? "*" : pattern.Trim());
            bool byName = pattern == null || (pattern.IndexOf('/') < 0 && pattern.IndexOf('\\') < 0);
            bool hideTemporaryFiles = prefix == ScratchPrefix;
            var found = new List<ScriptFileEntryMessage>();
            int scanned = 0;
            bool scanLimit = false;

            foreach (FoundRoot root in roots)
            {
                if (!Directory.Exists(root.Folder))
                    continue;

                string realRoot = GetRealRoot(root.Folder);
                if (realRoot == null || IsProtectedFolder(realRoot))
                    continue;

                foreach (FoundFile file in EnumerateEntries(realRoot, prefix == SolutionPrefix, hideTemporaryFiles, IsProtectedFolder))
                {
                    _stop.ThrowIfCancellationRequested();

                    if (scanned >= MaxScannedEntries)
                    {
                        scanLimit = true;
                        break;
                    }

                    scanned++;

                    if (IsProtected(file.Path))
                        continue;

                    string relative = file.Path.Substring(realRoot.Length).TrimStart('\\', '/').Replace('\\', '/');
                    string candidate = byName ? Path.GetFileName(relative) : relative;
                    if (!matcher.IsMatch(candidate))
                        continue;

                    found.Add(new ScriptFileEntryMessage
                    {
                        Path = root.DisplayPrefix + relative,
                        Size = file.SizeBytes,
                        ModifiedUtc = FormatTime(file.ModifiedUtc)
                    });
                }

                if (scanLimit)
                    break;
            }

            List<ScriptFileEntryMessage> newest = found
                .OrderByDescending(f => f.ModifiedUtc, StringComparer.Ordinal)
                .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
                .Take(_options.MaxFoundFiles)
                .ToList();

            return new ScriptReplyMessage { Id = id, Ok = true, Entries = newest };
        }

        private ScriptReplyMessage WriteScratch(int id, string name, string text, bool append)
        {
            ResolvedPath resolved = Resolve(ScratchPrefix, name, mustExist: false);
            if (resolved.Error != null)
                return ScriptReplyMessage.Failure(id, resolved.Error);

            text = text ?? string.Empty;
            Directory.CreateDirectory(_options.ScratchFolder);
            CloseCursor(ScratchPrefix, resolved.FullPath);

            bool exists = File.Exists(resolved.FullPath);
            if (!exists && CountScratchFiles() >= _options.MaxScratchFiles)
                return ScriptReplyMessage.Failure(id, $"Scratch holds {_options.MaxScratchFiles} files already; delete some with Scratch.Delete.");

            long existing = append && exists ? new FileInfo(resolved.FullPath).Length : 0;
            long size = existing + Utf8.GetByteCount(text);
            if (size > _options.MaxScratchFileBytes)
                return ScriptReplyMessage.Failure(id, $"A scratch file is limited to {_options.MaxScratchFileBytes} bytes; '{resolved.DisplayPath}' would have {size}.");

            if (append && exists)
            {
                File.AppendAllText(resolved.FullPath, text, Utf8);
            }
            else
            {
                string temporary = Path.Combine(_options.ScratchFolder, ScriptScratch.NewTemporaryName());
                try
                {
                    File.WriteAllText(temporary, text, Utf8);
                    ReplaceScratchFile(temporary, resolved.FullPath);
                }
                finally
                {
                    DeleteTemporary(temporary);
                }
            }

            string display = ScriptScratch.PathPrefix + resolved.DisplayPath;
            if (!_scratchWritten.Contains(display, StringComparer.OrdinalIgnoreCase))
                _scratchWritten.Add(display);

            return new ScriptReplyMessage { Id = id, Ok = true };
        }

        /// <summary>Puts the new content in place; a parallel script may have created the file in between, then the copy replaces its content.</summary>
        private static void ReplaceScratchFile(string temporary, string target)
        {
            if (File.Exists(target))
            {
                File.Replace(temporary, target, null);
                return;
            }

            try
            {
                File.Move(temporary, target);
            }
            catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && File.Exists(target))
            {
                File.Replace(temporary, target, null);
            }
        }

        /// <summary>Removes the temporary file of an atomic write; a failed removal must not hide the error of the write itself.</summary>
        private static void DeleteTemporary(string temporary)
        {
            try
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
            }
        }

        /// <summary>Scratch files counting against the limit: the temporary files of writes in progress are not among them.</summary>
        private int CountScratchFiles()
        {
            int count = 0;

            foreach (string path in Directory.GetFiles(_options.ScratchFolder))
            {
                if (!ScriptScratch.IsTemporaryName(Path.GetFileName(path)))
                    count++;
            }

            return count;
        }

        private ScriptReplyMessage DeleteScratch(int id, string name)
        {
            ResolvedPath resolved = Resolve(ScratchPrefix, name, mustExist: false);
            if (resolved.Error != null)
                return ScriptReplyMessage.Failure(id, resolved.Error);

            CloseCursor(ScratchPrefix, resolved.FullPath);

            if (File.Exists(resolved.FullPath))
                File.Delete(resolved.FullPath);

            string display = ScriptScratch.PathPrefix + resolved.DisplayPath;
            _scratchWritten.RemoveAll(p => string.Equals(p, display, StringComparison.OrdinalIgnoreCase));
            return new ScriptReplyMessage { Id = id, Ok = true };
        }

        /// <summary>Text check of a path: the folder it belongs to and whether it stays inside.</summary>
        private ResolvedPath Resolve(string prefix, string path, bool mustExist)
        {
            if (string.IsNullOrWhiteSpace(path))
                return ResolvedPath.Fail("A path is required.");

            string root;
            string relative;
            string displayPrefix;

            if (prefix == ScratchPrefix)
            {
                string name = ScriptScratch.TryGetName(path) ?? path;
                string problem = ScriptScratch.ValidateName(name);
                if (problem != null)
                    return ResolvedPath.Fail(problem);
                if (string.IsNullOrEmpty(_options.ScratchFolder))
                    return ResolvedPath.Fail("Scratch is not available in this run.");

                root = _options.ScratchFolder;
                relative = name;
                displayPrefix = string.Empty;
            }
            else if (prefix == FilesPrefix)
            {
                int colon = path.IndexOf(':');
                if (colon <= 0)
                    return ResolvedPath.Fail($"'{path}' has no alias; use \"alias:relative/path\" with one of: {DescribeAliases()}.");

                string alias = path.Substring(0, colon);
                if (!TryGetAlias(alias, out root))
                    return ResolvedPath.Fail($"Unknown alias '{alias}'; the read folders are: {DescribeAliases()}.");

                relative = path.Substring(colon + 1);
                displayPrefix = alias + ":";
            }
            else
            {
                if (string.IsNullOrEmpty(_options.SolutionDirectory))
                    return ResolvedPath.Fail("No solution or folder is open, so Solution.* cannot read files; Files.* and Scratch.* still work.");

                root = _options.SolutionDirectory;
                relative = path;
                displayPrefix = string.Empty;
            }

            string full;
            try
            {
                full = Path.GetFullPath(Path.IsPathRooted(relative) ? relative : Path.Combine(root, relative));
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return ResolvedPath.Fail($"'{path}' is not a valid path: {ex.Message}");
            }

            string rootFull = DirectoryPath.TrimTrailingSeparators(Path.GetFullPath(root));
            if (!IsInside(full, rootFull))
                return ResolvedPath.Fail($"'{path}' is outside the folder it may read.");

            if (mustExist && !File.Exists(full))
                return ResolvedPath.Fail($"File not found: '{path}'.");

            return new ResolvedPath
            {
                FullPath = full,
                Root = rootFull,
                DisplayPath = displayPrefix + full.Substring(rootFull.Length).TrimStart('\\', '/').Replace('\\', '/')
            };
        }

        /// <summary>Opens the file and checks its real path (junctions, symbolic links) against the real root.</summary>
        private FileStream OpenChecked(ResolvedPath resolved, out string error)
        {
            FileStream stream = null;
            try
            {
                stream = new FileStream(resolved.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                string realFile = RealPath.Of(stream.SafeFileHandle);
                string realRoot = GetRealRoot(resolved.Root);

                if (realFile == null || realRoot == null || !IsInside(realFile, realRoot))
                {
                    stream.Dispose();
                    error = $"'{resolved.DisplayPath}' leads outside its folder through a link.";
                    return null;
                }

                if (IsProtected(realFile))
                {
                    stream.Dispose();
                    error = $"'{resolved.DisplayPath}' is in the LMLocalChat folder, which holds provider and MCP keys; only its log folders can be read.";
                    return null;
                }

                error = null;
                return stream;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                stream?.Dispose();
                error = $"'{resolved.DisplayPath}' cannot be read: {ex.Message}";
                return null;
            }
        }

        /// <summary>True for a real path inside <c>LMLocalChat</c> but outside its log folders and Scratch.</summary>
        private bool IsProtected(string realFile)
        {
            string protectedRoot = GetProtectedRoot();
            if (protectedRoot == null || !IsInside(realFile, protectedRoot))
                return false;

            string relative = realFile.Substring(protectedRoot.Length).TrimStart('\\', '/');
            int separator = relative.IndexOfAny(new[] { '\\', '/' });
            string top = separator < 0 ? string.Empty : relative.Substring(0, separator);

            return !IsReadableChatTop(top);
        }

        /// <summary>True for a folder that must not be walked: a protected part of <c>LMLocalChat</c>, which holds the provider keys and the WebView profile.</summary>
        private bool IsProtectedFolder(string realFolder)
        {
            string protectedRoot = GetProtectedRoot();
            if (protectedRoot == null || !IsInsideOrEqual(realFolder, protectedRoot))
                return false;

            string relative = DirectoryPath.TrimTrailingSeparators(realFolder).Substring(protectedRoot.Length).TrimStart('\\', '/');
            if (relative.Length == 0)
                return false;

            int separator = relative.IndexOfAny(new[] { '\\', '/' });
            string top = separator < 0 ? relative : relative.Substring(0, separator);

            return !IsReadableChatTop(top);
        }

        /// <summary>The real path of <c>LMLocalChat</c>; null when this run reads nothing of it.</summary>
        private string GetProtectedRoot()
        {
            if (string.IsNullOrEmpty(_options.ProtectedFolder))
                return null;

            return GetRealRoot(DirectoryPath.TrimTrailingSeparators(Path.GetFullPath(_options.ProtectedFolder)));
        }

        /// <summary>True for the top folders of <c>LMLocalChat</c> a script may read: its logs and Scratch, but not the folder itself.</summary>
        private static bool IsReadableChatTop(string top)
        {
            if (string.IsNullOrEmpty(top))
                return false;

            return ScriptsConfigFile.ReadableChatFolders.Contains(top, StringComparer.OrdinalIgnoreCase) ||
                   string.Equals(top, ScriptScratch.FolderName, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The real path of a folder, kept once found; a folder not resolved yet, such as one created later in the run, is asked again next time.</summary>
        private string GetRealRoot(string root)
        {
            if (!_realRoots.TryGetValue(root, out string real))
            {
                real = RealPath.OfDirectory(root);
                if (real != null)
                    _realRoots[root] = real;
            }

            return real;
        }

        private string GetSearchRoots(string prefix, string glob, out List<FoundRoot> roots, out string pattern)
        {
            roots = new List<FoundRoot>();
            pattern = glob;

            if (prefix == ScratchPrefix)
            {
                if (!string.IsNullOrEmpty(_options.ScratchFolder))
                    roots.Add(new FoundRoot(_options.ScratchFolder, string.Empty));
                return null;
            }

            if (prefix == SolutionPrefix)
            {
                if (string.IsNullOrEmpty(_options.SolutionDirectory))
                    return "No solution or folder is open, so Solution.FindFiles has nothing to search; Files.* and Scratch.* still work.";
                roots.Add(new FoundRoot(DirectoryPath.TrimTrailingSeparators(Path.GetFullPath(_options.SolutionDirectory)), string.Empty));
                return null;
            }

            int colon = glob == null ? -1 : glob.IndexOf(':');
            if (colon > 0)
            {
                string alias = glob.Substring(0, colon);
                if (!TryGetAlias(alias, out string folder))
                    return $"Unknown alias '{alias}'; the read folders are: {DescribeAliases()}.";
                roots.Add(new FoundRoot(DirectoryPath.TrimTrailingSeparators(Path.GetFullPath(folder)), alias + ":"));
                pattern = glob.Substring(colon + 1);
                return null;
            }

            foreach (KeyValuePair<string, string> folder in _options.ReadFolders)
                roots.Add(new FoundRoot(DirectoryPath.TrimTrailingSeparators(Path.GetFullPath(folder.Value)), folder.Key + ":"));
            return null;
        }

        /// <summary>Files under the folder without following junctions or symbolic links; the solution skips bin, obj, .git and the like.</summary>
        internal static IEnumerable<string> EnumerateFiles(string folder, bool skipServiceFolders)
        {
            foreach (FoundFile file in EnumerateEntries(folder, skipServiceFolders, hideTemporaryFiles: false, skipFolder: null))
                yield return file.Path;
        }

        /// <summary>
        /// Files under the folder with the size and time of the same directory listing, so a file that rotation removed between the steps costs
        /// nothing; junctions are never followed and a folder <paramref name="skipFolder"/> refuses is not entered.
        /// </summary>
        private static IEnumerable<FoundFile> EnumerateEntries(string folder, bool skipServiceFolders, bool hideTemporaryFiles, Func<string, bool> skipFolder)
        {
            var pending = new Stack<string>();
            pending.Push(folder);

            while (pending.Count > 0)
            {
                string current = pending.Pop();
                FileSystemInfo[] entries;

                try
                {
                    entries = new DirectoryInfo(current).GetFileSystemInfos();
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    continue;
                }

                foreach (FileSystemInfo entry in entries)
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;

                    if (entry is DirectoryInfo)
                    {
                        if (skipServiceFolders && VsFileFilter.ExcludedDirectories.Contains(entry.Name))
                            continue;
                        if (skipFolder != null && skipFolder(entry.FullName))
                            continue;

                        pending.Push(entry.FullName);
                        continue;
                    }

                    if (hideTemporaryFiles && ScriptScratch.IsTemporaryName(entry.Name))
                        continue;

                    var file = (FileInfo)entry;
                    long size;
                    DateTime modifiedUtc;

                    try
                    {
                        size = file.Length;
                        modifiedUtc = file.LastWriteTimeUtc;
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        continue;
                    }

                    yield return new FoundFile(file.FullName, size, modifiedUtc);
                }
            }
        }

        /// <summary><c>*</c> and <c>?</c> stay inside one folder, <c>**</c> crosses folders; matching ignores case.</summary>
        internal static Regex GlobToRegex(string glob)
        {
            string normalized = glob.Replace('\\', '/');
            var pattern = new StringBuilder("^");

            for (int i = 0; i < normalized.Length; i++)
            {
                char c = normalized[i];
                if (c == '*' && i + 1 < normalized.Length && normalized[i + 1] == '*')
                {
                    bool slashAfter = i + 2 < normalized.Length && normalized[i + 2] == '/';
                    pattern.Append(slashAfter ? "(?:.*/)?" : ".*");
                    i += slashAfter ? 2 : 1;
                }
                else if (c == '*')
                {
                    pattern.Append("[^/]*");
                }
                else if (c == '?')
                {
                    pattern.Append("[^/]");
                }
                else
                {
                    pattern.Append(Regex.Escape(c.ToString()));
                }
            }

            pattern.Append('$');
            return new Regex(pattern.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        private bool Spend(long bytes, out string error)
        {
            if (_transferred + bytes > _options.MaxTransferBytes)
            {
                error = $"The run has read {_transferred} bytes; {bytes} more would exceed the limit of {_options.MaxTransferBytes}. Read less, or summarize while streaming with ReadLines.";
                return false;
            }

            _transferred += bytes;
            error = null;
            return true;
        }

        private bool TryGetAlias(string alias, out string folder)
        {
            foreach (KeyValuePair<string, string> pair in _options.ReadFolders)
            {
                if (string.Equals(pair.Key, alias, StringComparison.OrdinalIgnoreCase))
                {
                    folder = pair.Value;
                    return true;
                }
            }

            folder = null;
            return false;
        }

        private string DescribeAliases()
        {
            return _options.ReadFolders.Count == 0 ? "(none configured)" : string.Join(", ", _options.ReadFolders.Keys);
        }

        private static bool IsInside(string path, string root)
        {
            string trimmedRoot = TrimSeparator(root);
            return path.StartsWith(trimmedRoot + "\\", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsInsideOrEqual(string path, string root)
        {
            string trimmedPath = TrimSeparator(path);
            return string.Equals(trimmedPath, TrimSeparator(root), StringComparison.OrdinalIgnoreCase) || IsInside(trimmedPath, root);
        }

        /// <summary>For comparisons only: a drive root becomes "D:", which as a path means the current folder of that drive.</summary>
        private static string TrimSeparator(string path) => path.TrimEnd('\\', '/');

        private static string Arg(List<string> args, int index) => index < args.Count ? args[index] : null;

        private static int IntArg(List<string> args, int index)
        {
            return int.TryParse(Arg(args, index), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : 0;
        }

        private static string FormatTime(DateTime utc) => utc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

        private sealed class ResolvedPath
        {
            public string FullPath { get; set; }
            public string Root { get; set; }
            public string DisplayPath { get; set; }
            public string Error { get; set; }

            public static ResolvedPath Fail(string error) => new ResolvedPath { Error = error };
        }

        private sealed class FoundRoot
        {
            public FoundRoot(string folder, string displayPrefix)
            {
                Folder = folder;
                DisplayPrefix = displayPrefix;
            }

            public string Folder { get; }
            public string DisplayPrefix { get; }
        }

        /// <summary>One file of a walk, with the size and time of the listing it came from.</summary>
        private sealed class FoundFile
        {
            public FoundFile(string path, long sizeBytes, DateTime modifiedUtc)
            {
                Path = path;
                SizeBytes = sizeBytes;
                ModifiedUtc = modifiedUtc;
            }

            public string Path { get; }
            public long SizeBytes { get; }
            public DateTime ModifiedUtc { get; }
        }

        private sealed class LineCursor : IDisposable
        {
            public LineCursor(BoundedLineReader reader)
            {
                Reader = reader;
            }

            public BoundedLineReader Reader { get; }

            public int Offset { get; set; }

            /// <summary>Order of the last read through this cursor, so the least recently read one is closed first.</summary>
            public long LastUsed { get; set; }

            public void Dispose() => Reader.Dispose();
        }
    }

    /// <summary>The path Windows resolves an open handle to, after every junction and symbolic link.</summary>
    internal static class RealPath
    {
        private const uint FileReadAttributes = 0x80;
        private const uint FileShareAll = 0x7;
        private const uint OpenExisting = 3;
        private const uint FileFlagBackupSemantics = 0x02000000;

        internal static string Of(SafeFileHandle handle)
        {
            var buffer = new StringBuilder(1024);
            uint length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);

            if (length > buffer.Capacity)
            {
                buffer = new StringBuilder((int)length + 1);
                length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
            }

            return length == 0 ? null : Normalize(buffer.ToString(0, (int)length));
        }

        internal static string OfDirectory(string directory)
        {
            using (SafeFileHandle handle = CreateFile(directory, FileReadAttributes, FileShareAll, IntPtr.Zero, OpenExisting, FileFlagBackupSemantics, IntPtr.Zero))
            {
                return handle.IsInvalid ? null : DirectoryPath.TrimTrailingSeparators(Of(handle));
            }
        }

        /// <summary><c>\\?\C:\x</c> → <c>C:\x</c>, <c>\\?\UNC\server\share</c> → <c>\\server\share</c>.</summary>
        internal static string Normalize(string path)
        {
            if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                return @"\\" + path.Substring(8);
            if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
                return path.Substring(4);
            return path;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetFinalPathNameByHandleW")]
        private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, StringBuilder path, uint length, uint flags);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
        private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    }
}
