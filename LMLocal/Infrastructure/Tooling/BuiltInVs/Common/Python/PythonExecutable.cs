using System;
using System.Collections.Generic;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Python
{
    /// <summary>
    /// Python interpreter chosen for a check or a test run: its executable, the arguments that must precede the script
    /// (only the py.exe launcher needs one), the version and how it was found.
    /// </summary>
    internal sealed class PythonExecutable
    {
        /// <summary>Found in a virtual environment of the solution.</summary>
        public const string VenvSource = "venv";

        /// <summary>Configured by a .pyproj project file.</summary>
        public const string PyProjectSource = "pyproj";

        /// <summary>Found in PATH.</summary>
        public const string PathSource = "path";

        /// <summary>Found in a standard installation directory.</summary>
        public const string StandardDirectorySource = "standard-dir";

        /// <summary>Found through the py.exe launcher.</summary>
        public const string PyLauncherSource = "py-launcher";

        private static readonly IReadOnlyList<string> NoArguments = new string[0];

        public PythonExecutable(string executablePath, Version version, string source, IReadOnlyList<string> prefixArgs = null)
        {
            ExecutablePath = executablePath;
            Version = version;
            Source = source;
            PrefixArgs = prefixArgs ?? NoArguments;
        }

        /// <summary>Absolute path of python.exe or py.exe.</summary>
        public string ExecutablePath { get; }

        /// <summary>Version read from <c>python --version</c>; null until it was probed.</summary>
        public Version Version { get; }

        /// <summary>How the interpreter was found (<see cref="VenvSource"/>, <see cref="PathSource"/>, ...).</summary>
        public string Source { get; }

        /// <summary>Arguments placed before the script, <c>-3</c> for the py.exe launcher.</summary>
        public IReadOnlyList<string> PrefixArgs { get; }

        /// <summary>Version as a tool response shows it (<c>3.13.15</c>); "unknown" when it was never read.</summary>
        public string DisplayVersion
        {
            get
            {
                if (Version == null)
                    return "unknown";

                return Version.Build >= 0 ? Version.ToString(3) : Version.ToString(2);
            }
        }

        /// <summary>Label for a build or test response: <c>Python 3.13.15</c>.</summary>
        public string Description => "Python " + DisplayVersion;
    }
}
