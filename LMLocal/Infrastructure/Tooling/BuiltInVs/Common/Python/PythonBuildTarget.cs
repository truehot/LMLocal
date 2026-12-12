using System;
using System.Collections.Generic;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Python
{
    /// <summary>
    /// Folder (and optional .pyproj) that the Python build check verifies, with the labels the response shows.
    /// </summary>
    internal sealed class PythonBuildTarget
    {
        public PythonBuildTarget(string directory, string pyProjectPath, string projectLabel, string projectUniqueName = null)
        {
            Directory = directory;
            PyProjectPath = pyProjectPath;
            ProjectLabel = projectLabel;
            ProjectUniqueName = projectUniqueName;
        }

        /// <summary>Folder whose .py files are compiled.</summary>
        public string Directory { get; }

        /// <summary>Project file whose interpreter setting is honoured; null for a folder target.</summary>
        public string PyProjectPath { get; }

        /// <summary>Project name shown on every message and in the response.</summary>
        public string ProjectLabel { get; }

        /// <summary>Unique name of the project in the solution; null when it is not a solution project.</summary>
        public string ProjectUniqueName { get; }
    }

    /// <summary>
    /// Outcome of the Python check of one target: messages, whether ruff ran, and a tool-level error that is not a
    /// message of a file (a missing interpreter, a broken ruff configuration).
    /// </summary>
    internal sealed class PythonCheckResult
    {
        public bool Success { get; set; } = true;

        /// <summary>What was checked, for the response (<c>Python 3.13.15 (compile + ruff)</c>).</summary>
        public string Configuration { get; set; }

        /// <summary>Failure that is not a message of a file; null when the check ran.</summary>
        public string ErrorMessage { get; set; }

        /// <summary>Limit notice that does not fail the check (file limit reached); null when nothing was skipped.</summary>
        public string Note { get; set; }

        /// <summary>Number of issues found, including those left out of <see cref="Messages"/>.</summary>
        public int TotalMessages { get; set; }

        /// <summary>Issues to show, capped at the response limit; the response adds the project label.</summary>
        public List<PythonCheckIssue> Messages { get; } = new List<PythonCheckIssue>();
    }

    /// <summary>
    /// One issue of the Python check: a compile or ruff finding, before it becomes a build message of the response.
    /// </summary>
    internal sealed class PythonCheckIssue
    {
        /// <summary>Tool code of the issue (<c>PY-SYNTAX</c>, <c>F821</c>).</summary>
        public string Code { get; set; }

        /// <summary>Path of the file, relative to the solution when it is inside it.</summary>
        public string File { get; set; }

        public int Line { get; set; }

        public int Column { get; set; }

        public string Message { get; set; }
    }
}
