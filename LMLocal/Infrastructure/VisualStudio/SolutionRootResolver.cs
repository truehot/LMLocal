using System;
using System.IO;
using System.Text;
using LMLocal.Core.Common;

namespace LMLocal.Infrastructure.VisualStudio
{
    /// <summary>Chooses the workspace root of a solution that CMake generated inside its source tree.</summary>
    internal static class SolutionRootResolver
    {
        private const string CacheFileName = "CMakeCache.txt";
        private const string HomeDirectoryKey = "CMAKE_HOME_DIRECTORY";
        private const string ProjectListFileName = "CMakeLists.txt";

        /// <summary>Source folder the CMakeCache.txt beside the solution points at, or the given solution folder when the cache is absent, unreadable or names no folder that encloses the solution.</summary>
        public static string Resolve(string solutionDirectory)
        {
            if (string.IsNullOrWhiteSpace(solutionDirectory))
                return solutionDirectory;

            try
            {
                string cachePath = Path.Combine(solutionDirectory, CacheFileName);
                if (!File.Exists(cachePath))
                    return solutionDirectory;

                string home = ReadHomeDirectory(cachePath);
                if (home == null)
                    return solutionDirectory;

                string homeDirectory = NormalizeDirectory(home);
                if (homeDirectory == null || IsRootDirectory(homeDirectory))
                    return solutionDirectory;

                string solution = NormalizeDirectory(solutionDirectory);
                if (solution == null || !IsSameOrInside(solution, homeDirectory))
                    return solutionDirectory;

                if (!File.Exists(Path.Combine(homeDirectory, ProjectListFileName)))
                    return solutionDirectory;

                return solution.Substring(0, homeDirectory.Length);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"SolutionRootResolver: cannot resolve the root of '{solutionDirectory}'", ex);
                return solutionDirectory;
            }
        }

        /// <summary>Value of CMAKE_HOME_DIRECTORY, read line by line with the file still open for writing by CMake and Visual Studio.</summary>
        private static string ReadHomeDirectory(string cachePath)
        {
            using (var stream = new FileStream(cachePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream, Encoding.UTF8, true))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (!line.StartsWith(HomeDirectoryKey + ":", StringComparison.Ordinal))
                        continue;

                    int equals = line.IndexOf('=');
                    if (equals < 0)
                        continue;

                    string value = line.Substring(equals + 1).Trim();
                    if (value.Length > 0)
                        return value;
                }
            }

            return null;
        }

        /// <summary>Full folder path with backslashes and without a trailing separator; null for a relative path.</summary>
        private static string NormalizeDirectory(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return null;

            string normalized = DirectoryPath.TrimTrailingSeparators(path.Trim().Replace('/', '\\'));
            try
            {
                string full = DirectoryPath.TrimTrailingSeparators(Path.GetFullPath(normalized));
                return string.Equals(full, normalized, StringComparison.OrdinalIgnoreCase) ? normalized : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>True for a drive root or the root of a network share, which is never a source folder of its own.</summary>
        internal static bool IsRootDirectory(string directory)
        {
            try
            {
                string root = DirectoryPath.TrimTrailingSeparators(Path.GetPathRoot(directory));
                return string.Equals(root, directory, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return true;
            }
        }

        /// <summary>True when the directory is the candidate folder or inside it by a folder boundary, so that "project2" is not inside "project".</summary>
        private static bool IsSameOrInside(string directory, string candidate)
        {
            if (directory.Length < candidate.Length)
                return false;

            if (!string.Equals(directory.Substring(0, candidate.Length), candidate, StringComparison.OrdinalIgnoreCase))
                return false;

            return directory.Length == candidate.Length || directory[candidate.Length] == Path.DirectorySeparatorChar;
        }
    }
}
