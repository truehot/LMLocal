using System;

namespace LMLocal.Core.Common
{
    /// <summary>Decides whether a project is a test project: by its native test project metadata, or by "test" in its name.</summary>
    internal static class TestProjectDetector
    {
        /// <summary>A native test project is one by its project metadata; any other one only by "test" in its name.</summary>
        public static bool IsTestProject(string projectName, bool isNativeTestProject)
        {
            if (isNativeTestProject)
                return true;

            if (string.IsNullOrEmpty(projectName))
                return false;

            return projectName.IndexOf("test", StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
