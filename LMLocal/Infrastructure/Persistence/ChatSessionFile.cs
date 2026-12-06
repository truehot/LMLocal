using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;

namespace LMLocal.Infrastructure.Persistence
{
    /// <summary>
    /// The session file of the current chat, held open for writing: the open handle is what keeps a second window from writing into the same conversation.
    /// </summary>
    internal sealed class ChatSessionFile : IDisposable
    {
        private FileStream _stream;

        private ChatSessionFile(string path, FileStream stream)
        {
            Path = path;
            _stream = stream;
        }

        /// <summary>Full path of the session file.</summary>
        internal string Path { get; }

        /// <summary>True while the file holds nothing yet, so its session_start line still has to be written.</summary>
        internal bool IsEmpty => _stream != null && _stream.Length == 0;

        /// <summary>
        /// True when another window (or another handle of this one) holds the file: an error while opening it the way <see cref="TryOpen"/> does means the session is taken, while a window that only reads it does not count.
        /// </summary>
        internal static bool IsTaken(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return false;

            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
                    return false;
            }
            catch (IOException)
            {
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
        }

        /// <summary>
        /// Opens the session file for appending, creating it and its folders when missing; the read-write access is what stops a second window: its own such request is denied while this handle lives. Null when the file is held by another window or cannot be opened.
        /// </summary>
        internal static ChatSessionFile TryOpen(string path, Action<Exception> onError = null)
        {
            if (string.IsNullOrEmpty(path))
                return null;

            try
            {
                string folder = System.IO.Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(folder))
                    Directory.CreateDirectory(folder);

                var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read, 4096, FileOptions.Asynchronous);
                stream.Seek(0, SeekOrigin.End);

                return new ChatSessionFile(path, stream);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                onError?.Invoke(ex);
                return null;
            }
        }

        /// <summary>
        /// Appends lines and flushes them at once, so other windows and the history search see them and a crash loses at most the last write. The write is asynchronous, so the calling thread is not held by the disk.
        /// </summary>
        internal async Task WriteLinesAsync(string lines, CancellationToken cancellationToken = default)
        {
            var stream = _stream;

            if (stream == null || string.IsNullOrEmpty(lines))
                return;

            byte[] data = Encoding.UTF8.GetBytes(lines);
            await stream.WriteAsync(data, 0, data.Length, cancellationToken).ConfigureAwait(false);
            await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        public void Dispose()
        {
            var stream = _stream;
            _stream = null;

            if (stream == null)
                return;

            try
            {
                stream.Dispose();
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"Failed to close the chat session file '{Path}'", ex);
            }
        }
    }
}
