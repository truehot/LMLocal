using System;
using System.IO;
using LMLocal.Core.Common;

namespace LMLocal.Core.Models
{
    /// <summary>What is open right now: always exactly one of the values.</summary>
    internal enum WorkspaceKind
    {
        None,
        Solution,
        Folder
    }

    /// <summary>
    /// Immutable snapshot of the open workspace: kind, root directory and solution file always belong to the same moment.
    /// Every opening creates a new object, so the object of an open workspace is also its version; <see cref="None"/> is shared.
    /// </summary>
    internal sealed class WorkspaceInfo
    {
        /// <summary>Nothing is open; never null wherever a workspace is expected.</summary>
        public static readonly WorkspaceInfo None = new WorkspaceInfo(WorkspaceKind.None, null, null);

        private WorkspaceInfo(WorkspaceKind kind, string rootDirectory, string solutionFile)
        {
            Kind = kind;
            RootDirectory = DirectoryPath.TrimTrailingSeparators(rootDirectory);
            SolutionFile = solutionFile;
            SolutionDirectory = SolutionDirectoryOf(kind, RootDirectory, solutionFile);
        }

        public WorkspaceKind Kind { get; }

        /// <summary>Root directory without a trailing separator, except for a drive root; null when nothing is open.</summary>
        public string RootDirectory { get; }

        /// <summary>Folder of the solution file, which can differ from the root: a CMake solution sits in the build folder of its sources. The root itself for an open folder; null when nothing is open.</summary>
        public string SolutionDirectory { get; }

        /// <summary>Solution file; null for a folder and when nothing is open.</summary>
        public string SolutionFile { get; }

        public bool IsOpen => Kind != WorkspaceKind.None;

        /// <summary>Workspace of an open solution.</summary>
        public static WorkspaceInfo Solution(string rootDirectory, string solutionFile)
        {
            return new WorkspaceInfo(WorkspaceKind.Solution, rootDirectory, solutionFile);
        }

        /// <summary>Workspace of a folder opened in the IDE.</summary>
        public static WorkspaceInfo Folder(string rootDirectory)
        {
            return new WorkspaceInfo(WorkspaceKind.Folder, rootDirectory, null);
        }

        public override string ToString()
        {
            return Kind == WorkspaceKind.None ? "none" : Kind + ": " + RootDirectory;
        }

        /// <summary>Folder of the solution file; the root when the file path gives no folder, as for an open folder.</summary>
        private static string SolutionDirectoryOf(WorkspaceKind kind, string rootDirectory, string solutionFile)
        {
            if (kind == WorkspaceKind.None)
                return null;

            if (kind == WorkspaceKind.Folder)
                return rootDirectory;

            try
            {
                string directory = Path.GetDirectoryName(solutionFile);
                if (!string.IsNullOrEmpty(directory))
                    return DirectoryPath.TrimTrailingSeparators(directory);
            }
            catch (ArgumentException)
            {
            }

            return rootDirectory;
        }
    }
}
