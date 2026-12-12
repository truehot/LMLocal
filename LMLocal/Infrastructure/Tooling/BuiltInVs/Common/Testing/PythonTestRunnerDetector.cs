using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Python;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing
{
    /// <summary>
    /// Test framework a Python project uses.
    /// </summary>
    internal enum PythonTestRunnerKind
    {
        Pytest,
        Unittest
    }

    /// <summary>
    /// Decides whether a Python project runs on pytest or on the standard library unittest.
    /// </summary>
    internal interface IPythonTestRunnerDetector
    {
        /// <summary>
        /// Runner of the project: the framework named by the .pyproj, then a pytest.exe next to the interpreter, then a
        /// short <c>import pytest</c> probe (cached per interpreter).
        /// </summary>
        Task<PythonTestRunnerKind> DetectAsync(
            PythonExecutable python,
            string workingDirectory,
            string pyProjectPath,
            CancellationToken cancellationToken);
    }

    internal sealed class PythonTestRunnerDetector : IPythonTestRunnerDetector
    {
        private const string PytestExecutableName = "pytest.exe";

        private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);

        // Runs without -I so user site-packages (pip install --user) are visible, just like the real pytest run.
        private static readonly IReadOnlyList<string> ImportPytestArguments = new[] { "-B", "-X", "utf8", "-c", "import pytest" };

        private readonly IPythonProcessRunner _runner;
        private readonly Dictionary<string, PythonTestRunnerKind> _cache =
            new Dictionary<string, PythonTestRunnerKind>(StringComparer.OrdinalIgnoreCase);
        private readonly object _cacheLock = new object();

        internal PythonTestRunnerDetector(IPythonProcessRunner runner = null)
        {
            _runner = runner ?? new PythonProcessRunner();
        }

        public async Task<PythonTestRunnerKind> DetectAsync(
            PythonExecutable python, string workingDirectory, string pyProjectPath, CancellationToken cancellationToken)
        {
            PythonTestRunnerKind fromProject;
            if (TryReadProjectTestFramework(pyProjectPath, out fromProject))
                return fromProject;

            if (FindPytestExecutable(python) != null)
                return PythonTestRunnerKind.Pytest;

            string key = BuildCacheKey(python);
            lock (_cacheLock)
            {
                PythonTestRunnerKind cached;
                if (_cache.TryGetValue(key, out cached))
                    return cached;
            }

            PythonProcessResult probe = await _runner
                .RunAsync(python, ImportPytestArguments, Path.GetTempPath(), ProbeTimeout, cancellationToken)
                .ConfigureAwait(false);

            if (probe != null && probe.Cancelled)
                throw new OperationCanceledException("Python test runner detection was cancelled.", cancellationToken);

            if (probe == null || probe.TimedOut)
                return PythonTestRunnerKind.Unittest;

            PythonTestRunnerKind kind = probe.ExitCode == 0
                ? PythonTestRunnerKind.Pytest
                : PythonTestRunnerKind.Unittest;

            lock (_cacheLock)
                _cache[key] = kind;

            return kind;
        }

        /// <summary>
        /// pytest.exe either in the interpreter's folder or in the Scripts folder of a global installation.
        /// </summary>
        internal static string FindPytestExecutable(PythonExecutable python)
        {
            if (python == null || string.IsNullOrEmpty(python.ExecutablePath))
                return null;

            string directory = Path.GetDirectoryName(python.ExecutablePath);
            if (string.IsNullOrEmpty(directory))
                return null;

            string candidate = Path.Combine(directory, PytestExecutableName);
            if (File.Exists(candidate))
                return candidate;

            candidate = Path.Combine(Path.Combine(directory, "Scripts"), PytestExecutableName);
            return File.Exists(candidate) ? candidate : null;
        }

        /// <summary>
        /// <c>&lt;TestFramework&gt;</c> of a .pyproj: <c>Pytest</c> or <c>unittest</c>. Any other value leaves the detection to
        /// the probe, because the project template writes the value that is configured, not always one this code knows.
        /// </summary>
        internal static bool TryReadProjectTestFramework(string pyProjectPath, out PythonTestRunnerKind kind)
        {
            kind = PythonTestRunnerKind.Unittest;
            if (string.IsNullOrEmpty(pyProjectPath) || !File.Exists(pyProjectPath))
                return false;

            try
            {
                var settings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    IgnoreComments = true,
                    IgnoreWhitespace = true
                };

                using (var reader = XmlReader.Create(pyProjectPath, settings))
                {
                    while (reader.Read())
                    {
                        if (reader.NodeType != XmlNodeType.Element ||
                            !string.Equals(reader.LocalName, "TestFramework", StringComparison.OrdinalIgnoreCase))
                            continue;

                        string value = reader.ReadElementContentAsString();
                        if (string.Equals(value, "pytest", StringComparison.OrdinalIgnoreCase))
                        {
                            kind = PythonTestRunnerKind.Pytest;
                            return true;
                        }

                        if (string.Equals(value, "unittest", StringComparison.OrdinalIgnoreCase))
                        {
                            kind = PythonTestRunnerKind.Unittest;
                            return true;
                        }

                        return false;
                    }
                }
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"PythonTestRunnerDetector: cannot read the test framework of '{pyProjectPath}'", ex);
            }

            return false;
        }

        /// <summary>Reads <c>&lt;UnitTestRootDirectory&gt;</c> and <c>&lt;UnitTestPattern&gt;</c> from a .pyproj when configured.</summary>
        internal static void ReadProjectUnittestSettings(string pyProjectPath, out string rootDirectory, out string pattern)
        {
            rootDirectory = null;
            pattern = null;
            if (string.IsNullOrEmpty(pyProjectPath) || !File.Exists(pyProjectPath))
                return;

            try
            {
                var settings = new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    IgnoreComments = true,
                    IgnoreWhitespace = true
                };

                XDocument document;
                using (var reader = XmlReader.Create(pyProjectPath, settings))
                    document = XDocument.Load(reader);

                foreach (XElement element in document.Descendants())
                {
                    if (rootDirectory == null && string.Equals(element.Name.LocalName, "UnitTestRootDirectory", StringComparison.OrdinalIgnoreCase))
                    {
                        string value = element.Value?.Trim();
                        if (!string.IsNullOrEmpty(value))
                            rootDirectory = value;
                    }
                    else if (pattern == null && string.Equals(element.Name.LocalName, "UnitTestPattern", StringComparison.OrdinalIgnoreCase))
                    {
                        string value = element.Value?.Trim();
                        if (!string.IsNullOrEmpty(value))
                            pattern = value;
                    }
                }
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"PythonTestRunnerDetector: cannot read unittest settings of '{pyProjectPath}'", ex);
            }
        }

        /// <summary>
        /// Cache key of the probe: the interpreter and its write time, so replacing the .venv reruns the probe.
        /// </summary>
        private static string BuildCacheKey(PythonExecutable python)
        {
            string path = python.ExecutablePath;
            try
            {
                return path + "|" + File.GetLastWriteTimeUtc(path).Ticks;
            }
            catch (Exception ex)
            {
                InternalLogger.Debug($"PythonTestRunnerDetector: cannot read the write time of '{path}': {ex.Message}");
                return path;
            }
        }
    }
}
