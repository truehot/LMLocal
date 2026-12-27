using System;
using System.IO;

namespace LMLocal.Core.Common
{
    /// <summary>Text operations on folder paths.</summary>
    internal static class DirectoryPath
    {
        /// <summary>Removes trailing separators but keeps the one of a drive root: "D:" without it means the current folder of that drive.</summary>
        internal static string TrimTrailingSeparators(string path)
        {
            if (string.IsNullOrEmpty(path))
                return path;

            string trimmed = path.TrimEnd('\\', '/');

            return trimmed.EndsWith(":", StringComparison.Ordinal) ? trimmed + "\\" : trimmed;
        }

        /// <summary>Name of a folder; a drive root has none, so its path is returned.</summary>
        internal static string GetName(string path)
        {
            string trimmed = TrimTrailingSeparators(path);
            string name = Path.GetFileName(trimmed);

            return string.IsNullOrEmpty(name) ? trimmed : name;
        }
    }
}
