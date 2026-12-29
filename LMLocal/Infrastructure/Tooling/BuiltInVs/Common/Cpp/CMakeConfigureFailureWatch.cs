using System;
using System.IO;
using System.Linq;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Cpp
{
    /// <summary>
    /// Tells from the text of the CMake output pane that configuring a project has failed, so waiting for its build is pointless. The text must stay
    /// the same for a while: right after an edit the pane still shows the error of the previous run.
    /// </summary>
    internal sealed class CMakeConfigureFailureWatch
    {
        /// <summary>How long a failure must stay unchanged; Visual Studio clears the pane about 0.2 seconds after an edit.</summary>
        internal static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(3);

        /// <summary>Last lines CMake prints when a run failed; an error without them may belong to a run that still goes on.</summary>
        private static readonly string[] FailureEndings = { "Configuring incomplete, errors occurred!", "CMake Generate step failed." };

        private readonly string _folderDirectory;
        private readonly string _projectDirectory;
        private string _text;
        private TimeSpan _since;

        public CMakeConfigureFailureWatch(string folderDirectory, string projectDirectory)
        {
            _folderDirectory = folderDirectory;
            _projectDirectory = projectDirectory;
        }

        /// <summary>Takes the current pane text and the time since the wait began; true once the same failure has stayed for <see cref="SettleTime"/>.</summary>
        public bool IsSettled(string paneText, TimeSpan elapsed)
        {
            if (_text != null && string.Equals(_text, paneText, StringComparison.Ordinal))
                return elapsed - _since >= SettleTime;

            _text = IsFailureOfTheProject(paneText) ? paneText : null;
            _since = elapsed;
            return false;
        }

        private bool IsFailureOfTheProject(string paneText)
        {
            if (string.IsNullOrEmpty(paneText) || !FailureEndings.Any(ending => paneText.IndexOf(ending, StringComparison.Ordinal) >= 0))
                return false;

            return CMakeDiagnosticParser
                .Parse(paneText.Split('\r', '\n'), _folderDirectory, _projectDirectory)
                .Any(error => !IsInAnotherProject(error.File));
        }

        /// <summary>True for a file of the open folder outside the built project; a CMake module outside the folder may serve any project.</summary>
        private bool IsInAnotherProject(string file)
        {
            if (string.IsNullOrEmpty(file) || Path.IsPathRooted(file))
                return false;

            string project = Path.GetFullPath(_projectDirectory).TrimEnd('\\') + "\\";
            return !Path.GetFullPath(Path.Combine(_folderDirectory, file)).StartsWith(project, StringComparison.OrdinalIgnoreCase);
        }
    }
}
