using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting
{
    /// <summary>One saved script found in the configured folder.</summary>
    internal sealed class ScriptFileInfo
    {
        /// <summary>Path inside the scripts folder, with '/' as the separator.</summary>
        public string Name { get; set; }

        public long SizeBytes { get; set; }

        public DateTime ModifiedUtc { get; set; }

        /// <summary>First comment line of the file, so a listing often shows what the script does without opening it.</summary>
        public string Summary { get; set; }
    }

    /// <summary>The saved scripts folder: turns the configured setting into a real folder, opens a script only inside it (a junction cannot lead elsewhere) and lists the scripts without reading their bodies.</summary>
    internal static class ScriptLibrary
    {
        /// <summary>Scripts a listing returns; the rest is reported as truncated.</summary>
        internal const int MaxScripts = 200;

        /// <summary>File system entries a listing looks at, so a folder like <c>C:\</c> cannot hang the call.</summary>
        internal const int MaxScannedEntries = 2000;

        /// <summary>Longest summary kept, in characters.</summary>
        internal const int MaxSummaryChars = 160;

        private const string ScriptExtension = ".cs";
        private const int SummaryMaxLines = 16;
        private const int SummaryMaxBytes = 2048;

        /// <summary>The folder a configured setting points to: null when nothing is configured or nothing was found; an error only when the setting cannot be used (a solution folder without an open solution, an escape or an invalid path).</summary>
        internal static string ResolveFolder(string configuredFolder, string solutionDirectory, out string error)
        {
            error = null;
            string folder = (configuredFolder ?? string.Empty).Trim();

            if (folder.Length == 0)
                return null;

            if (string.Equals(folder, ScriptsFolderPresets.Auto, StringComparison.OrdinalIgnoreCase))
                return ResolveAutoFolder(solutionDirectory, out error);

            if (Path.IsPathRooted(folder))
            {
                try
                {
                    return TrimSeparator(Path.GetFullPath(folder));
                }
                catch (Exception ex) when (IsPathError(ex))
                {
                    error = $"'{folder}' is not a valid folder: {ex.Message}";
                    return null;
                }
            }

            if (string.IsNullOrEmpty(solutionDirectory))
            {
                error = $"The saved scripts folder '{folder}' is inside the solution; open the solution to use it.";
                return null;
            }

            string solutionFull;
            string full;
            try
            {
                solutionFull = TrimSeparator(Path.GetFullPath(solutionDirectory));
                full = TrimSeparator(Path.GetFullPath(Path.Combine(solutionFull, folder)));
            }
            catch (Exception ex) when (IsPathError(ex))
            {
                error = $"'{folder}' is not a valid folder: {ex.Message}";
                return null;
            }

            if (!IsInsideOrEqual(full, solutionFull))
            {
                error = $"The saved scripts folder '{folder}' is outside the solution folder.";
                return null;
            }

            if (!PassesJunctionCheck(NearestExistingDirectory(full), solutionFull, folder, out error))
                return null;

            return full;
        }

        /// <summary>The folder a script is saved to: as <see cref="ResolveFolder"/>, except that 'auto' with no folder found yet means the first preset folder.</summary>
        internal static string ResolveFolderForWrite(string configuredFolder, string solutionDirectory, out string error)
        {
            string folder = ResolveFolder(configuredFolder, solutionDirectory, out error);
            if (folder != null || error != null)
                return folder;

            if (!string.Equals((configuredFolder ?? string.Empty).Trim(), ScriptsFolderPresets.Auto, StringComparison.OrdinalIgnoreCase))
                return null;

            string preset = ScriptsFolderPresets.AutoFolders[0];
            string solutionFull = TrimSeparator(Path.GetFullPath(solutionDirectory));
            string target = TrimSeparator(Path.GetFullPath(Path.Combine(solutionFull, preset)));

            if (!PassesJunctionCheck(NearestExistingDirectory(target), solutionFull, preset, out error))
                return null;

            return target;
        }

        /// <summary>Opens a script of the folder; the opened file is checked against the real folder, so a junction inside the folder cannot point at another file. Returns null with <paramref name="error"/> set when it cannot be opened.</summary>
        internal static FileStream OpenScript(string folder, string relativePath, out string normalizedName, out string error)
        {
            normalizedName = null;
            error = null;

            if (string.IsNullOrWhiteSpace(folder))
            {
                error = "No saved scripts folder is configured in the C# Scripts settings.";
                return null;
            }

            string name = (relativePath ?? string.Empty).Trim().Replace('\\', '/');

            if (name.Length == 0)
            {
                error = "A script needs a path inside the saved scripts folder, such as 'count-errors.cs'.";
                return null;
            }

            if (!string.Equals(Path.GetExtension(name), ScriptExtension, StringComparison.OrdinalIgnoreCase))
            {
                error = $"'{name}' is not a .cs script.";
                return null;
            }

            string full;
            try
            {
                full = Path.GetFullPath(Path.Combine(folder, name));
            }
            catch (Exception ex) when (IsPathError(ex))
            {
                error = $"'{relativePath}' is not a valid path: {ex.Message}";
                return null;
            }

            if (!IsInside(full, folder))
            {
                error = $"'{name}' is outside the saved scripts folder.";
                return null;
            }

            if (!File.Exists(full))
            {
                error = $"Script file not found: '{name}'.";
                return null;
            }

            FileStream stream = null;
            try
            {
                stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

                string realFolder = RealPath.OfDirectory(folder);
                string realFile = RealPath.Of(stream.SafeFileHandle);

                if (realFolder == null || realFile == null || !IsInside(realFile, realFolder))
                {
                    stream.Dispose();
                    error = $"'{name}' is not a file inside the saved scripts folder: a junction or a symbolic link may lead outside it.";
                    return null;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                stream?.Dispose();
                error = $"'{name}' cannot be read: {ex.Message}";
                return null;
            }

            normalizedName = name;
            return stream;
        }

        /// <summary>
        /// The file a script may be saved to: a <c>.cs</c> path inside the folder whose nearest existing folder does not lead out of it through a
        /// junction. Returns the full path, or null with <paramref name="error"/> set.
        /// </summary>
        internal static string ResolveScriptForWrite(string folder, string relativePath, out string normalizedName, out bool exists, out string error)
        {
            normalizedName = null;
            exists = false;
            error = null;

            if (string.IsNullOrWhiteSpace(folder))
            {
                error = "No saved scripts folder is configured in the C# Scripts settings; 'save_as' needs one.";
                return null;
            }

            string name = (relativePath ?? string.Empty).Trim().Replace('\\', '/');

            if (name.Length == 0 || name.EndsWith("/", StringComparison.Ordinal))
            {
                error = "'save_as' needs a file name inside the saved scripts folder, such as 'count-errors.cs'.";
                return null;
            }

            if (!string.Equals(Path.GetExtension(name), ScriptExtension, StringComparison.OrdinalIgnoreCase))
            {
                error = $"'save_as' must name a .cs script: '{name}'.";
                return null;
            }

            if (Path.IsPathRooted(name))
            {
                error = $"'save_as' must be a path inside the saved scripts folder, not an absolute path: '{name}'.";
                return null;
            }

            string folderFull;
            string full;
            try
            {
                folderFull = TrimSeparator(Path.GetFullPath(folder));
                full = Path.GetFullPath(Path.Combine(folderFull, name));
            }
            catch (Exception ex) when (IsPathError(ex))
            {
                error = $"'{name}' is not a valid path: {ex.Message}";
                return null;
            }

            if (!IsInside(full, folderFull))
            {
                error = $"'{name}' is outside the saved scripts folder.";
                return null;
            }

            if (Directory.Exists(full))
            {
                error = $"'{name}' is a folder, not a script file.";
                return null;
            }

            if (Directory.Exists(folderFull))
            {
                string existing = Path.GetDirectoryName(full);
                while (existing != null && !Directory.Exists(existing))
                    existing = Path.GetDirectoryName(existing);

                string realFolder = RealPath.OfDirectory(folderFull);
                string realExisting = existing == null ? null : RealPath.OfDirectory(existing);

                if (realFolder == null || realExisting == null || !IsInsideOrEqual(realExisting, realFolder))
                {
                    error = $"'{name}' is not a path inside the saved scripts folder: a junction or a symbolic link may lead outside it.";
                    return null;
                }
            }

            exists = File.Exists(full);
            if (exists && (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            {
                error = $"'{name}' is a junction or a symbolic link; a saved script cannot replace it.";
                return null;
            }

            normalizedName = name;
            return full;
        }

        /// <summary>Scripts of the folder, recursively, skipping junctions, hidden and generated folders; sorted by name.</summary>
        internal static List<ScriptFileInfo> ListScripts(string folder, CancellationToken cancellationToken, out bool truncated)
        {
            var scripts = new List<ScriptFileInfo>();
            truncated = false;

            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                return scripts;

            var pending = new Stack<string>();
            pending.Push(folder);

            int scanned = 0;

            while (pending.Count > 0 && !truncated)
            {
                cancellationToken.ThrowIfCancellationRequested();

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
                    cancellationToken.ThrowIfCancellationRequested();

                    if (++scanned > MaxScannedEntries)
                    {
                        truncated = true;
                        break;
                    }

                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;

                    if (entry is DirectoryInfo)
                    {
                        if (!VsFileFilter.ExcludedDirectories.Contains(entry.Name) && !entry.Name.StartsWith(".", StringComparison.Ordinal))
                            pending.Push(entry.FullName);
                        continue;
                    }

                    if (!string.Equals(entry.Extension, ScriptExtension, StringComparison.OrdinalIgnoreCase) ||
                        entry.Name.StartsWith(".", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (scripts.Count >= MaxScripts)
                    {
                        truncated = true;
                        break;
                    }

                    var file = (FileInfo)entry;
                    scripts.Add(new ScriptFileInfo
                    {
                        Name = RelativeName(folder, file.FullName),
                        SizeBytes = file.Length,
                        ModifiedUtc = file.LastWriteTimeUtc,
                        Summary = ReadLeadingSummary(file.FullName)
                    });
                }
            }

            scripts.Sort((left, right) => string.Compare(left.Name, right.Name, StringComparison.OrdinalIgnoreCase));
            return scripts;
        }

        /// <summary>The first comment line of a file: read streaming, a few lines at most, and null as soon as the first real statement is reached, so a listing never loads a whole script.</summary>
        internal static string ReadLeadingSummary(string filePath)
        {
            try
            {
                using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(stream, Encoding.UTF8, true, 1024))
                {
                    int read = 0;

                    for (int line = 0; line < SummaryMaxLines; line++)
                    {
                        string text = reader.ReadLine();
                        if (text == null)
                            return null;

                        read += text.Length + 2;
                        if (read > SummaryMaxBytes)
                            return null;

                        string trimmed = text.Trim();
                        if (trimmed.Length == 0)
                            continue;

                        if (!trimmed.StartsWith("//", StringComparison.Ordinal))
                            return null;

                        string comment = trimmed.TrimStart('/').Trim();
                        if (comment.Length == 0)
                            continue;

                        return comment.Length > MaxSummaryChars ? comment.Substring(0, MaxSummaryChars) + "..." : comment;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return null;
            }

            return null;
        }

        /// <summary>True when the path lies below the folder; the two paths must be fully resolved and use the same separator.</summary>
        internal static bool IsInside(string path, string folder)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(folder))
                return false;

            string folderFull = TrimSeparator(Path.GetFullPath(folder));
            string pathFull = TrimSeparator(Path.GetFullPath(path));

            return pathFull.Length > folderFull.Length &&
                   pathFull.StartsWith(folderFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsInsideOrEqual(string path, string folder)
        {
            return string.Equals(TrimSeparator(Path.GetFullPath(path)), TrimSeparator(Path.GetFullPath(folder)), StringComparison.OrdinalIgnoreCase) ||
                   IsInside(path, folder);
        }

        /// <summary>The first existing preset folder of the solution that does not lead out of it through a junction.</summary>
        private static string ResolveAutoFolder(string solutionDirectory, out string error)
        {
            error = null;

            if (string.IsNullOrEmpty(solutionDirectory))
            {
                error = "The 'auto' saved scripts folder is inside the solution; open the solution to use it.";
                return null;
            }

            string solutionFull;
            try
            {
                solutionFull = TrimSeparator(Path.GetFullPath(solutionDirectory));
            }
            catch (Exception ex) when (IsPathError(ex))
            {
                error = $"The solution folder is not a valid path: {ex.Message}";
                return null;
            }

            foreach (string preset in ScriptsFolderPresets.AutoFolders)
            {
                string candidate = TrimSeparator(Path.GetFullPath(Path.Combine(solutionFull, preset)));

                if (Directory.Exists(candidate) && PassesJunctionCheck(candidate, solutionFull, preset, out _))
                    return candidate;
            }

            return null;
        }

        /// <summary>The path itself or its closest existing parent, so a folder that is still to be created is checked through what it will be created in.</summary>
        private static string NearestExistingDirectory(string path)
        {
            string existing = path;
            while (existing != null && !Directory.Exists(existing))
                existing = Path.GetDirectoryName(existing);
            return existing;
        }

        private static bool PassesJunctionCheck(string folder, string solutionFull, string displayName, out string error)
        {
            error = null;

            if (folder == null)
                return true;

            string realSolution = RealPath.OfDirectory(solutionFull);
            string realFolder = RealPath.OfDirectory(folder);

            if (realSolution == null || realFolder == null)
            {
                error = $"The saved scripts folder '{displayName}' cannot be resolved to a real folder inside the solution folder.";
                return false;
            }

            if (IsInsideOrEqual(realFolder, realSolution))
                return true;

            error = $"The saved scripts folder '{displayName}' leads outside the solution folder through a junction or a symbolic link.";
            return false;
        }

        private static string RelativeName(string folder, string filePath)
        {
            string root = TrimSeparator(folder) + Path.DirectorySeparatorChar;

            string name = filePath.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                ? filePath.Substring(root.Length)
                : Path.GetFileName(filePath);

            return name.Replace('\\', '/');
        }

        private static string TrimSeparator(string path)
        {
            return (path ?? string.Empty).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static bool IsPathError(Exception exception)
        {
            return exception is ArgumentException || exception is NotSupportedException || exception is PathTooLongException;
        }
    }
}
