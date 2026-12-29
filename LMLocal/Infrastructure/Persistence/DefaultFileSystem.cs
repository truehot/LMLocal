using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
namespace LMLocal.Infrastructure.Persistence
{
    /// <summary>
    /// Default filesystem implementation that delegates to the .NET
    /// </summary>
    public interface IFileSystem
    {
        void CreateDirectory(string path);
        bool FileExists(string path);
        (long Length, DateTime LastWriteTimeUtc) GetFileInfo(string path);
        string ReadAllText(string path);
        Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default);
        Task WriteAllBytesAsync(string path, byte[] data, CancellationToken cancellationToken = default);
        Task AppendAllBytesAsync(string path, byte[] data, CancellationToken cancellationToken = default);
        void EnsureDirectoryExistsForFile(string filePath);
        void ValidateFilePath(string filePath);
        void Replace(string sourceFileName, string destinationFileName);
        void Move(string sourceFileName, string destinationFileName);
        void Delete(string path);
        Task CopyFileAsync(string sourcePath, string destPath, CancellationToken cancellationToken = default);

        /// <summary>
        /// True when both files hold the same bytes; read errors are thrown.
        /// </summary>
        Task<bool> HasSameContentAsync(string firstPath, string secondPath, CancellationToken cancellationToken = default);

        Task<string> ReadAllTextWithSharedReadAsync(string path, CancellationToken cancellationToken = default);

        /// <summary>
        /// Reads the full file content and detects its encoding and whether a BOM was present; read errors are thrown, because the edit tools write the content back.
        /// </summary>
        Task<(string content, Encoding encoding, bool hasBom)> ReadAllTextWithDetectedEncodingAsync(string path, CancellationToken cancellationToken = default);

        /// <summary>
        /// Writes text content to a file using the specified encoding, preserving the original BOM (preamble) if hasBom is true.
        /// </summary>
        Task WriteAllBytesWithEncodingAsync(string path, string content, Encoding encoding, bool hasBom, CancellationToken cancellationToken = default);

        Task<List<string>> ReadLinesRangeAsync(string path, int startLine, int endLine, CancellationToken cancellationToken = default);

        /// <summary>
        /// Same read as <see cref="ReadLinesRangeAsync"/>, plus the file's line count: always when the range reaches the end of the file;
        /// past <paramref name="endLine"/> the rest of the file is read only to count lines, up to <paramref name="countTotalUpTo"/>
        /// (0 = do not read past the range). Null when the count was not reached.
        /// </summary>
        Task<(List<string> Lines, int? TotalLines)> ReadLinesRangeWithTotalAsync(string path, int startLine, int endLine, CancellationToken cancellationToken = default, int countTotalUpTo = 0);

        /// <summary>Reads the file line by line synchronously on the calling thread and returns a completed task; call it from a pool thread, never from the UI thread.</summary>
        Task ReadLinesAsync(string path, Action<int, string> lineHandler, CancellationToken cancellationToken = default);

        /// <summary>
        /// Reads the first line of the file without touching the rest of it, so the header of a large log costs one buffer.
        /// </summary>
        Task<string> ReadFirstLineAsync(string path, CancellationToken cancellationToken = default);

        void ReplaceOrCreate(string sourceFileName, string destinationFileName);

        /// <summary>
        /// Returns the names of files (including their paths) that match the specified search pattern in the given directory.
        /// </summary>
        string[] GetFiles(string path, string searchPattern);

        /// <summary>
        /// Returns the paths of the immediate subdirectories of the given directory.
        /// </summary>
        string[] GetDirectories(string path);

        string GetFileExtension(string filePath);

        /// <summary>
        /// Returns true if the directory exists at the given path.
        /// </summary>
        bool DirectoryExists(string path);

        /// <summary>
        /// Enumerates files and subdirectories in the given directory.
        /// </summary>
        Task<List<FileSystemEntry>> EnumerateDirectoryAsync(string path, HashSet<string> excludedDirectoryNames, CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Represents a file or directory entry returned by <see cref="IFileSystem.EnumerateDirectoryAsync"/>.
    /// </summary>
    public class FileSystemEntry
    {
        public string Name { get; set; }
        public string FullPath { get; set; }
        public bool IsDirectory { get; set; }

        /// <summary>True for a symbolic link or junction; a recursive walk must skip it to avoid a loop. A OneDrive folder is not a link.</summary>
        public bool IsLink { get; set; }
    }

    internal class DefaultFileSystem : IFileSystem
    {
        private static readonly char[] InvalidPathChars = Path.GetInvalidPathChars();
        private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

        public void CreateDirectory(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            Directory.CreateDirectory(path);
        }

        public bool FileExists(string path)
        {
            return File.Exists(path);
        }

        public (long Length, DateTime LastWriteTimeUtc) GetFileInfo(string path)
        {
            var fi = new FileInfo(path);
            return (fi.Length, fi.LastWriteTimeUtc);
        }

        public string ReadAllText(string path)
        {
            return File.ReadAllText(path);
        }

        public async Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default)
        {
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true))
            using (var reader = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
            {
                var sb = new StringBuilder();
                var buffer = new char[4096];
                int read;
                while ((read = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    sb.Append(buffer, 0, read);
                }
                return sb.ToString();
            }
        }

        public async Task<string> ReadAllTextWithSharedReadAsync(string path, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(path))
                return string.Empty;

            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, useAsync: true))
                using (var sr = new StreamReader(fs))
                {
                    var sb = new StringBuilder();
                    char[] buffer = new char[8192];
                    int charsRead;
                    while ((charsRead = await sr.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        sb.Append(buffer, 0, charsRead);
                    }
                    return sb.ToString();
                }
            }
            catch (OperationCanceledException)
            {
                InternalLogger.Warn($"File read operation for '{path}' was canceled.");
                throw;
            }
            catch (Exception ex)
            {
                InternalLogger.Error($"Error reading file '{path}'", ex);
                return string.Empty;
            }
        }

        public async Task<(string content, Encoding encoding, bool hasBom)> ReadAllTextWithDetectedEncodingAsync(string path, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(path))
                return (string.Empty, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), false);

            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, useAsync: true))
                {
                    var detection = FileEncodingDetector.Detect(fs);

                    using (var sr = new StreamReader(fs, detection.Encoding, detectEncodingFromByteOrderMarks: false))
                    {
                        string content = await sr.ReadToEndAsync().ConfigureAwait(false);
                        cancellationToken.ThrowIfCancellationRequested();
                        return (content, detection.Encoding, detection.HasBom);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                InternalLogger.Warn($"File read operation for '{path}' was canceled.");
                throw;
            }
            catch (Exception ex)
            {
                InternalLogger.Error($"Error reading file '{path}'", ex);
                // An empty result here would let an edit tool overwrite the file with only its own lines.
                throw;
            }
        }

        public async Task WriteAllBytesAsync(string path, byte[] data, CancellationToken cancellationToken = default)
        {
            using (var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 4096, useAsync: true))
            {
                await fs.WriteAsync(data, 0, data.Length, cancellationToken).ConfigureAwait(false);
            }
        }

        public async Task AppendAllBytesAsync(string path, byte[] data, CancellationToken cancellationToken = default)
        {
            using (var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.None, 4096, useAsync: true))
            {
                await fs.WriteAsync(data, 0, data.Length, cancellationToken).ConfigureAwait(false);
            }
        }

        public async Task WriteAllBytesWithEncodingAsync(string path, string content, Encoding encoding, bool hasBom, CancellationToken cancellationToken = default)
        {
            byte[] contentBytes = encoding.GetBytes(content);
            byte[] data;
            if (hasBom)
            {
                byte[] preamble = encoding.GetPreamble();
                data = new byte[preamble.Length + contentBytes.Length];
                Buffer.BlockCopy(preamble, 0, data, 0, preamble.Length);
                Buffer.BlockCopy(contentBytes, 0, data, preamble.Length, contentBytes.Length);
            }
            else
            {
                data = contentBytes;
            }
            await WriteAllBytesAsync(path, data, cancellationToken).ConfigureAwait(false);
        }

        public void Replace(string sourceFileName, string destinationFileName)
        {
            File.Replace(sourceFileName, destinationFileName, null);
        }

        public void ReplaceOrCreate(string sourceFileName, string destinationFileName)
        {
            if (File.Exists(destinationFileName))
            {
                File.Replace(sourceFileName, destinationFileName, null);
            }
            else
            {
                File.Move(sourceFileName, destinationFileName);
            }
        }

        public void Move(string sourceFileName, string destinationFileName)
        {
            File.Move(sourceFileName, destinationFileName);
        }

        public void Delete(string path)
        {
            if (File.Exists(path)) File.Delete(path);
        }

        public void ValidateFilePath(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) throw new ArgumentNullException(nameof(filePath));

            if (filePath.IndexOfAny(InvalidPathChars) >= 0)
                throw new ArgumentException("File path contains invalid characters.", nameof(filePath));

            string fileName = Path.GetFileName(filePath);
            if (string.IsNullOrEmpty(fileName))
                throw new ArgumentException("File path must contain a file name.", nameof(filePath));
            if (fileName.IndexOfAny(InvalidFileNameChars) >= 0)
                throw new ArgumentException("File name contains invalid characters.", nameof(filePath));
        }

        public void EnsureDirectoryExistsForFile(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return;

            var dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        }

        public async Task CopyFileAsync(string sourcePath, string destPath, CancellationToken cancellationToken = default)
        {
            using (var sourceStream = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 8192, useAsync: true))
            using (var destStream = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 8192, useAsync: true))
            {
                await sourceStream.CopyToAsync(destStream, 8192, cancellationToken).ConfigureAwait(false);
            }
        }

        public async Task<bool> HasSameContentAsync(string firstPath, string secondPath, CancellationToken cancellationToken = default)
        {
            using (var first = new FileStream(firstPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 8192, useAsync: true))
            using (var second = new FileStream(secondPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 8192, useAsync: true))
            {
                if (first.Length != second.Length)
                    return false;

                var firstBuffer = new byte[8192];
                var secondBuffer = new byte[8192];

                while (true)
                {
                    int firstRead = await ReadBlockAsync(first, firstBuffer, cancellationToken).ConfigureAwait(false);
                    int secondRead = await ReadBlockAsync(second, secondBuffer, cancellationToken).ConfigureAwait(false);

                    if (firstRead != secondRead)
                        return false;
                    if (firstRead == 0)
                        return true;

                    for (int i = 0; i < firstRead; i++)
                    {
                        if (firstBuffer[i] != secondBuffer[i])
                            return false;
                    }
                }
            }
        }

        /// <summary>
        /// Fills the buffer from the stream; fewer bytes are returned only at the end of the file.
        /// </summary>
        private static async Task<int> ReadBlockAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
        {
            int total = 0;
            while (total < buffer.Length)
            {
                int read = await stream.ReadAsync(buffer, total, buffer.Length - total, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                    break;
                total += read;
            }

            return total;
        }

        /// <summary>
        /// Reads the file line by line with a synchronous read: callers run it on a pool thread, where per-line async reads only add overhead.
        /// </summary>
        public Task ReadLinesAsync(string path, Action<int, string> lineHandler, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentNullException(nameof(path));
            if (lineHandler == null) throw new ArgumentNullException(nameof(lineHandler));

            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 16384, useAsync: false))
                {
                    var detection = FileEncodingDetector.Detect(fs);

                    using (var sr = new StreamReader(fs, detection.Encoding, detectEncodingFromByteOrderMarks: false))
                    {
                        int lineNumber = 0;
                        string line;
                        // Sync on purpose: ReadLineAsync costs several times the wall time and CPU per file here.
#pragma warning disable VSTHRD103
                        while ((line = sr.ReadLine()) != null)
#pragma warning restore VSTHRD103
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            lineNumber++;
                            lineHandler(lineNumber, line);
                        }
                    }
                }

                return Task.CompletedTask;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return Task.FromCanceled(cancellationToken);
            }
            catch (Exception ex)
            {
                return Task.FromException(ex);
            }
        }

        public async Task<List<string>> ReadLinesRangeAsync(string path, int startLine, int endLine, CancellationToken cancellationToken = default)
        {
            var (lines, _) = await ReadLinesRangeWithTotalAsync(path, startLine, endLine, cancellationToken).ConfigureAwait(false);
            return lines;
        }

        public async Task<(List<string> Lines, int? TotalLines)> ReadLinesRangeWithTotalAsync(string path, int startLine, int endLine, CancellationToken cancellationToken = default, int countTotalUpTo = 0)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentNullException(nameof(path));
            if (startLine < 1) throw new ArgumentOutOfRangeException(nameof(startLine), "startLine must be >= 1");
            if (endLine < startLine) throw new ArgumentOutOfRangeException(nameof(endLine), "endLine must be >= startLine");

            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, useAsync: true))
            {
                var detection = FileEncodingDetector.Detect(fs);

                using (var sr = new StreamReader(fs, detection.Encoding, detectEncodingFromByteOrderMarks: false))
                {
                    var result = new List<string>();
                    int currentLine = 0;
                    bool counted = true;
                    string line;
                    while ((line = await sr.ReadLineAsync().ConfigureAwait(false)) != null)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        currentLine++;
                        if (currentLine < startLine) continue;
                        if (currentLine <= endLine)
                        {
                            result.Add(line);
                            continue;
                        }

                        // Past the range: keep counting only while the file stays within countTotalUpTo lines.
                        if (currentLine > countTotalUpTo)
                        {
                            counted = false;
                            break;
                        }
                    }

                    return (result, counted ? currentLine : (int?)null);
                }
            }
        }

        public string[] GetFiles(string path, string searchPattern)
        {
            if (string.IsNullOrEmpty(path)) return Array.Empty<string>();
            if (!Directory.Exists(path)) return Array.Empty<string>();
            return Directory.GetFiles(path, searchPattern);
        }

        public string[] GetDirectories(string path)
        {
            if (string.IsNullOrEmpty(path)) return Array.Empty<string>();
            if (!Directory.Exists(path)) return Array.Empty<string>();
            return Directory.GetDirectories(path);
        }

        public async Task<string> ReadFirstLineAsync(string path, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(path)) throw new ArgumentNullException(nameof(path));

            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096, useAsync: false))
            {
                var detection = FileEncodingDetector.Detect(fs);

                using (var sr = new StreamReader(fs, detection.Encoding, detectEncodingFromByteOrderMarks: false))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return await sr.ReadLineAsync().ConfigureAwait(false);
                }
            }
        }

        public string GetFileExtension(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) return string.Empty;
            return Path.GetExtension(filePath);
        }

        public bool DirectoryExists(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            return Directory.Exists(path);
        }

        public Task<List<FileSystemEntry>> EnumerateDirectoryAsync(string path, HashSet<string> excludedDirectoryNames, CancellationToken cancellationToken = default)
        {
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                var result = new List<FileSystemEntry>();

                try
                {
                    var dirInfo = new DirectoryInfo(path);
                    if (!dirInfo.Exists)
                        return result;

                    foreach (var dir in dirInfo.EnumerateDirectories()
                        .Where(d => !IsExcludedDirectory(d, excludedDirectoryNames))
                        .OrderBy(d => d.Name))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        result.Add(new FileSystemEntry
                        {
                            Name = dir.Name,
                            FullPath = dir.FullName,
                            IsDirectory = true,
                            IsLink = IsLink(dir)
                        });
                    }

                    foreach (var file in dirInfo.EnumerateFiles().OrderBy(f => f.Name))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        result.Add(new FileSystemEntry
                        {
                            Name = file.Name,
                            FullPath = file.FullName,
                            IsDirectory = false
                        });
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (UnauthorizedAccessException)
                {
                    throw;
                }
                catch (IOException)
                {
                    throw;
                }

                return result;
            }, cancellationToken);
        }

        /// <summary>A directory named in the excluded set is skipped, except packages: it is skipped only when it is a NuGet cache, so source code of a folder named packages stays visible.</summary>
        private static bool IsExcludedDirectory(DirectoryInfo directory, HashSet<string> excludedDirectoryNames)
        {
            if (excludedDirectoryNames == null || !excludedDirectoryNames.Contains(directory.Name))
                return false;

            if (string.Equals(directory.Name, "packages", StringComparison.OrdinalIgnoreCase))
                return IsNuGetPackageCache(directory);

            return true;
        }

        /// <summary>True when the folder holds NuGet package files (*.nupkg) at most two levels below it.</summary>
        private static bool IsNuGetPackageCache(DirectoryInfo packages)
        {
            try
            {
                if (HasPackageFile(packages))
                    return true;

                foreach (DirectoryInfo child in packages.EnumerateDirectories())
                {
                    if (HasPackageFile(child))
                        return true;

                    foreach (DirectoryInfo grandChild in child.EnumerateDirectories())
                    {
                        if (HasPackageFile(grandChild))
                            return true;
                    }
                }
            }
            catch (Exception)
            {
                return false;
            }

            return false;
        }

        private static bool HasPackageFile(DirectoryInfo directory)
        {
            try
            {
                return directory.EnumerateFiles("*.nupkg", SearchOption.TopDirectoryOnly).Any();
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>The attribute alone is not enough: folders synchronized by OneDrive carry it too, so the reparse tag decides.</summary>
        private static bool IsLink(DirectoryInfo directory)
        {
            try
            {
                if ((directory.Attributes & FileAttributes.ReparsePoint) == 0)
                    return false;
            }
            catch (Exception)
            {
                return true;
            }

            IntPtr handle = FindFirstFileW(directory.FullName, out WIN32_FIND_DATA data);
            if (handle == InvalidHandle)
                return true;

            FindClose(handle);
            return IsLinkTag(data.dwReserved0);
        }

        /// <summary>True when the reparse tag stands for another path (symbolic link, junction): the name surrogate bit of the tag.</summary>
        internal static bool IsLinkTag(uint reparseTag)
        {
            const uint NameSurrogateBit = 0x20000000;
            return (reparseTag & NameSurrogateBit) != 0;
        }

        private static readonly IntPtr InvalidHandle = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WIN32_FIND_DATA
        {
            public uint dwFileAttributes;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftCreationTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftLastAccessTime;
            public System.Runtime.InteropServices.ComTypes.FILETIME ftLastWriteTime;
            public uint nFileSizeHigh;
            public uint nFileSizeLow;

            /// <summary>Reparse tag when the entry is a reparse point.</summary>
            public uint dwReserved0;
            public uint dwReserved1;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string cFileName;

            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)]
            public string cAlternateFileName;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr FindFirstFileW(string lpFileName, out WIN32_FIND_DATA lpFindFileData);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool FindClose(IntPtr hFindFile);
    }
}
