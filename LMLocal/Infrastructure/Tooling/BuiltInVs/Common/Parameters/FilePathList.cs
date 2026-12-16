using System;
using System.Collections;
using System.Collections.Generic;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Parameters
{
    /// <summary>
    /// Reads the file list of a tool that accepts several files in one call: <c>file_path</c> as one path or comma-separated paths,
    /// and/or <c>file_paths</c> as an array (a comma-separated string is accepted there too).
    /// </summary>
    internal static class FilePathList
    {
        public const string SingleParameter = "file_path";
        public const string ArrayParameter = "file_paths";

        /// <summary>
        /// Upper bound on files in one call.
        /// </summary>
        public const int MaxFiles = 50;

        /// <summary>
        /// Collects the requested paths in order, trimmed, without empty entries and without duplicates (case-insensitive).
        /// </summary>
        public static bool TryParse(
            IDictionary<string, object> parameters, out List<string> paths, out string error, Func<string, bool> isExistingFile = null)
        {
            paths = new List<string>();
            error = null;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (parameters != null)
            {
                parameters.TryGetValue(SingleParameter, out object single);
                parameters.TryGetValue(ArrayParameter, out object many);

                error = ToolPathResolver.ValidateListValue(single, SingleParameter) ?? ToolPathResolver.ValidateListValue(many, ArrayParameter);
                if (error != null)
                    return false;

                AddAll(single, paths, seen, isExistingFile);
                AddAll(many, paths, seen, isExistingFile);
            }

            if (paths.Count == 0)
            {
                error = $"Parameter '{SingleParameter}' (or '{ArrayParameter}') is required.";
                return false;
            }

            if (paths.Count > MaxFiles)
            {
                error = $"At most {MaxFiles} files per call (got {paths.Count}).";
                paths = new List<string>();
                return false;
            }

            return true;
        }

        private static void AddAll(object value, List<string> paths, HashSet<string> seen, Func<string, bool> isExistingFile)
        {
            value = ToolParameter.Unwrap(value);
            if (value == null)
                return;

            if (value is string text)
            {
                foreach (string part in ToolPathResolver.SplitList(text, path => IsExistingFile(isExistingFile, path)))
                    AddOne(part, paths, seen);
                return;
            }

            if (value is IEnumerable items)
            {
                foreach (string item in ToolPathResolver.SplitList(items, null))
                    AddOne(item, paths, seen);
            }
        }

        private static void AddOne(string raw, List<string> paths, HashSet<string> seen)
        {
            string path = ToolPathResolver.Normalize(raw);
            if (string.IsNullOrEmpty(path))
                return;

            if (seen.Add(path))
                paths.Add(path);
        }

        private static bool IsExistingFile(Func<string, bool> isExistingFile, string path)
        {
            if (isExistingFile == null)
                return false;

            try
            {
                return isExistingFile(ToolPathResolver.Normalize(path));
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
