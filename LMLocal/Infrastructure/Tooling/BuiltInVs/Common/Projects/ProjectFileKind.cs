using System;
using System.IO;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Projects
{
    /// <summary>Class of a file edited by a tool: a project file, a solution file, or neither.</summary>
    internal enum ProjectFileKind
    {
        None,
        Project,
        Solution
    }

    /// <summary>Recognizes project and solution files by their extension.</summary>
    internal static class ProjectFileKinds
    {
        private const string SolutionExtension = ".sln";

        private static readonly string[] ProjectExtensions = { ".csproj", ".vbproj", ".fsproj", ".vcxproj", ".pyproj" };

        /// <summary>Classifies a path by its extension; the case of the extension does not matter.</summary>
        public static ProjectFileKind Resolve(string path)
        {
            if (string.IsNullOrEmpty(path))
                return ProjectFileKind.None;

            string extension = Path.GetExtension(path);

            if (string.Equals(extension, SolutionExtension, StringComparison.OrdinalIgnoreCase))
                return ProjectFileKind.Solution;

            foreach (string projectExtension in ProjectExtensions)
            {
                if (string.Equals(extension, projectExtension, StringComparison.OrdinalIgnoreCase))
                    return ProjectFileKind.Project;
            }

            return ProjectFileKind.None;
        }
    }
}
