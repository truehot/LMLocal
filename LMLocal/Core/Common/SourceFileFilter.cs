using System;
using System.Collections.Generic;
using System.IO;

namespace LMLocal.Core.Common
{
    /// <summary>
    /// Policy for deciding which files and directories are irrelevant for LLM context: build outputs, dependency folders, binaries, images, fonts, archives, documents, media, minified and junk files.
    /// </summary>
    internal static class SourceFileFilter
    {
        private static readonly HashSet<string> _excludedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            // Build / runtime outputs
            "bin", "obj", ".vs", "dist", "build", "out", "artifacts", "TestResults", "CopilotBaseline",
            // C++ build caches and package restores
            "ipch", "CMakeFiles", "vcpkg_installed", ".cache",
            // Version control
            ".git", ".svn", ".hg",
            // Package managers / dependencies
            "node_modules", "packages", ".nuget", "bower_components",
            // Language / framework caches and generated folders
            "__pycache__", ".venv", "venv", ".idea", ".next", ".angular", ".pytest_cache", "coverage",
            ".mypy_cache", ".ruff_cache", ".tox", ".nox"
        };

        // Excluded names grouped by length; a snapshot of _excludedDirectories, which is never modified after load.
        private static readonly string[][] _excludedByLength = GroupByLength(_excludedDirectories);

        private static readonly HashSet<string> _binaryExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".dll", ".exe", ".pdb", ".obj", ".o", ".lib", ".a", ".dylib", ".so",
            ".pch", ".ilk", ".exp", ".nupkg", ".snupkg", ".cache", ".pyc", ".pyo",
            // Visual C++ intermediate files that are neither sources nor build settings
            ".ipch", ".iobj", ".ipdb", ".tlog", ".idb", ".res", ".sbr", ".bsc",
            ".class", ".jar", ".war", ".dex", ".apk", ".msi", ".msp", ".cab",
            ".deps.json", ".runtimeconfig.json", ".rsp", ".suo", ".user",
            ".snk", ".pfx", ".cer", ".p12", ".key", ".pem"
        };

        private static readonly HashSet<string> _imageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".ico", ".svg", ".webp", ".tiff", ".tif",
            ".jfif", ".avif", ".heic", ".heif", ".psd", ".ai", ".eps", ".raw", ".cr2"
        };

        private static readonly HashSet<string> _fontExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".ttf", ".otf", ".woff", ".woff2", ".eot", ".fnt"
        };

        private static readonly HashSet<string> _archiveExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".zip", ".rar", ".7z", ".tar", ".gz", ".bz2", ".xz", ".tgz", ".iso"
        };

        private static readonly HashSet<string> _documentExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".pdf", ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".odt", ".ods", ".odp"
        };

        private static readonly HashSet<string> _mediaExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp3", ".mp4", ".wav", ".avi", ".mov", ".mkv", ".flv", ".webm", ".aac", ".flac", ".ogg", ".m4a", ".m4v", ".wmv"
        };

        private static readonly HashSet<string> _junkFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".ds_store", "thumbs.db", "desktop.ini"
        };

        private static readonly string[] _minifiedSuffixes = { ".min.js", ".min.css", ".udm.js" };

        /// <summary>
        /// Directory names that are pruned wherever they appear as a path component.
        /// </summary>
        public static HashSet<string> ExcludedDirectories => _excludedDirectories;

        /// <summary>
        /// Returns true when any path component (directory) is an excluded / generated directory.
        /// </summary>
        public static bool ShouldExcludePath(string path)
        {
            if (string.IsNullOrEmpty(path))
                return false;

            int start = 0;
            while (start <= path.Length)
            {
                int end = start;
                while (end < path.Length && path[end] != '\\' && path[end] != '/')
                    end++;

                if (end > start && IsExcludedComponent(path, start, end - start))
                    return true;

                if (end >= path.Length)
                    break;

                start = end + 1;
            }

            return false;
        }

        /// <summary>
        /// Returns true when an excluded directory is a path component below <paramref name="rootDirectory"/>: a project
        /// that itself lives under a folder with an excluded name keeps its files. A path outside the root is checked as a whole.
        /// </summary>
        public static bool ShouldExcludePath(string path, string rootDirectory)
        {
            if (string.IsNullOrEmpty(path))
                return false;

            string belowRoot = PathBelowRoot(path, rootDirectory);
            return ShouldExcludePath(belowRoot ?? path);
        }

        /// <summary>
        /// Returns true when the file name refers to a binary, image, font, archive, document, media, minified or junk file.
        /// </summary>
        public static bool IsExcludedFile(string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
                return false;

            if (_junkFileNames.Contains(fileName))
                return true;

            string ext = Path.GetExtension(fileName);
            return _binaryExtensions.Contains(ext)
                || _imageExtensions.Contains(ext)
                || _fontExtensions.Contains(ext)
                || _archiveExtensions.Contains(ext)
                || _documentExtensions.Contains(ext)
                || _mediaExtensions.Contains(ext)
                || IsMinifiedFile(fileName);
        }

        /// <summary>
        /// Combined path + file filter.
        /// </summary>
        public static bool ShouldExclude(string path)
        {
            if (string.IsNullOrEmpty(path))
                return false;

            return ShouldExcludePath(path) || IsExcludedFile(Path.GetFileName(path));
        }

        /// <summary>
        /// Combined path + file filter where excluded directories are looked for only below <paramref name="rootDirectory"/>; the file name itself is always checked.
        /// </summary>
        public static bool ShouldExclude(string path, string rootDirectory)
        {
            if (string.IsNullOrEmpty(path))
                return false;

            return ShouldExcludePath(path, rootDirectory) || IsExcludedFile(Path.GetFileName(path));
        }

        /// <summary>
        /// The part of <paramref name="path"/> below <paramref name="rootDirectory"/>; an empty string for the root itself and null when the path is not inside that root.
        /// </summary>
        private static string PathBelowRoot(string path, string rootDirectory)
        {
            if (string.IsNullOrEmpty(rootDirectory))
                return null;

            int rootLength = rootDirectory.Length;
            while (rootLength > 0 && (rootDirectory[rootLength - 1] == '\\' || rootDirectory[rootLength - 1] == '/'))
                rootLength--;

            if (rootLength == 0)
                return null;

            if (string.Compare(path, 0, rootDirectory, 0, Math.Min(rootLength, path.Length), StringComparison.OrdinalIgnoreCase) != 0)
                return null;

            if (path.Length == rootLength)
                return string.Empty;

            if (path.Length < rootLength)
                return null;

            char next = path[rootLength];
            if (next != '\\' && next != '/')
                return null;

            return path.Substring(rootLength + 1);
        }

        /// <summary>
        /// Matches one path component against the excluded names of the same length only, so checking a whole path allocates nothing.
        /// </summary>
        private static bool IsExcludedComponent(string path, int start, int length)
        {
            if (length >= _excludedByLength.Length)
                return false;

            string[] candidates = _excludedByLength[length];
            if (candidates == null)
                return false;

            for (int i = 0; i < candidates.Length; i++)
            {
                if (string.Compare(path, start, candidates[i], 0, length, StringComparison.OrdinalIgnoreCase) == 0)
                    return true;
            }

            return false;
        }

        private static string[][] GroupByLength(IEnumerable<string> names)
        {
            int maxLength = 0;
            foreach (string name in names)
                maxLength = Math.Max(maxLength, name.Length);

            var lists = new List<string>[maxLength + 1];
            foreach (string name in names)
                (lists[name.Length] ?? (lists[name.Length] = new List<string>())).Add(name);

            var table = new string[maxLength + 1][];
            for (int i = 0; i < lists.Length; i++)
                table[i] = lists[i]?.ToArray();
            return table;
        }

        private static bool IsMinifiedFile(string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
                return false;

            foreach (string suffix in _minifiedSuffixes)
            {
                if (fileName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }
    }
}
