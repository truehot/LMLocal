using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Tooling;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Python
{
    /// <summary>
    /// Finds a Python 3.8+ interpreter for a project and, for the same environment, the ruff linter.
    /// </summary>
    internal interface IPythonExecutableLocator
    {
        /// <summary>
        /// Interpreter of a project: a virtual environment of the project or the solution, then an interpreter named by
        /// the .pyproj, then the session-wide global one.
        /// </summary>
        bool TryLocate(string projectDir, string solutionDir, string pyprojPath, out PythonExecutable executable, out string error);

        /// <summary>
        /// Interpreter that does not depend on a project: PATH (skipping the Microsoft Store stub), standard install
        /// directories, then the py.exe launcher. Resolved once per instance.
        /// </summary>
        bool TryLocateGlobal(out PythonExecutable executable, out string error);

        /// <summary>
        /// ruff.exe of the interpreter's environment (its own folder or the sibling Scripts folder), otherwise one from PATH.
        /// </summary>
        bool TryLocateRuff(PythonExecutable python, out string ruffPath);
    }

    /// <summary>
    /// Locates python.exe without a setting: a virtual environment of the solution wins over PATH, because the PATH
    /// entry may be the Microsoft Store shim, which is skipped in favour of the real installation behind it.
    /// </summary>
    internal sealed class PythonExecutableLocator : IPythonExecutableLocator
    {
        /// <summary>Message an explicit Python target returns when the machine has no usable interpreter.</summary>
        public const string MissingPythonError =
            "Python 3.8 or newer was not found. Install Python 3.8+ (python.org) or add a virtual environment (.venv, venv or env) to the project, then try again.";

        internal static readonly Version MinimumVersion = new Version(3, 8);

        private const string PythonExecutableName = "python.exe";
        private const string LauncherExecutableName = "py.exe";
        private const string RuffExecutableName = "ruff.exe";
        private const string StoreAliasSegment = @"\Microsoft\WindowsApps\";

        private static readonly TimeSpan VersionProbeTimeout = TimeSpan.FromSeconds(2);

        private static readonly TimeSpan DefaultNegativeGlobalCacheTtl = TimeSpan.FromSeconds(45);

        private static readonly string[] VenvDirectoryNames = { ".venv", "venv", "env" };

        private static readonly string[] VersionArguments = { "--version" };

        private static readonly IReadOnlyList<string> LauncherArguments = new[] { "-3" };

        private static readonly IReadOnlyList<string> NoArguments = new string[0];

        private static readonly Regex VersionLine = new Regex(@"Python\s+(\d+)\.(\d+)(?:\.(\d+))?", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        private static readonly Lazy<PythonExecutableLocator> SharedInstance =
            new Lazy<PythonExecutableLocator>(() => new PythonExecutableLocator(), LazyThreadSafetyMode.ExecutionAndPublication);

        private readonly IPythonProcessRunner _runner;
        private readonly Func<string, IReadOnlyList<string>> _findAllInPath;
        private readonly Func<IReadOnlyList<string>> _standardInstallCandidates;
        private readonly Func<DateTime> _utcNow;
        private readonly TimeSpan _negativeGlobalCacheTtl;
        private readonly object _globalLock = new object();
        private readonly ConcurrentDictionary<string, CachedVersion> _probeVersionCache =
            new ConcurrentDictionary<string, CachedVersion>(StringComparer.OrdinalIgnoreCase);

        private PythonExecutable _global;
        private string _globalError;
        private DateTime _globalNegativeExpiresUtc = DateTime.MinValue;

        /// <summary>Optional arguments are test seams replacing process runs, PATH, standard dirs, and clock.</summary>
        internal PythonExecutableLocator(
            IPythonProcessRunner processRunner = null,
            Func<string, IReadOnlyList<string>> findAllInPath = null,
            Func<IReadOnlyList<string>> standardInstallCandidates = null,
            Func<DateTime> utcNow = null,
            TimeSpan? negativeGlobalCacheTtl = null)
        {
            _runner = processRunner ?? new PythonProcessRunner();
            _findAllInPath = findAllInPath ?? ExecutablePath.FindAllInPath;
            _standardInstallCandidates = standardInstallCandidates ?? FindStandardInstallCandidates;
            _utcNow = utcNow ?? (() => DateTime.UtcNow);
            _negativeGlobalCacheTtl = negativeGlobalCacheTtl ?? DefaultNegativeGlobalCacheTtl;
        }

        /// <summary>
        /// Locator shared by the syntax check and the tools, so the global search runs once per VS session.
        /// </summary>
        public static PythonExecutableLocator Shared => SharedInstance.Value;

        public bool TryLocate(string projectDir, string solutionDir, string pyprojPath, out PythonExecutable executable, out string error)
        {
            executable = null;
            error = null;

            if (TryLocateInVirtualEnvironment(projectDir, out executable))
                return true;

            if (!string.IsNullOrEmpty(solutionDir) && !string.Equals(solutionDir, projectDir, StringComparison.OrdinalIgnoreCase)
                && TryLocateInVirtualEnvironment(solutionDir, out executable))
            {
                return true;
            }

            if (TryLocateFromProjectFile(pyprojPath, out executable))
                return true;

            return TryLocateGlobal(out executable, out error);
        }

        public bool TryLocateGlobal(out PythonExecutable executable, out string error)
        {
            lock (_globalLock)
            {
                if (_global != null)
                {
                    executable = _global;
                    error = null;
                    return true;
                }

                DateTime now = _utcNow();
                if (now < _globalNegativeExpiresUtc)
                {
                    executable = null;
                    error = _globalError ?? MissingPythonError;
                    return false;
                }

                string probeError;
                _global = ProbeGlobal(out probeError);
                if (_global != null)
                {
                    _globalError = null;
                    _globalNegativeExpiresUtc = DateTime.MinValue;
                    executable = _global;
                    error = null;
                    return true;
                }

                _globalError = probeError ?? MissingPythonError;
                _globalNegativeExpiresUtc = now.Add(_negativeGlobalCacheTtl);
                executable = null;
                error = _globalError;
                return false;
            }
        }

        public bool TryLocateRuff(PythonExecutable python, out string ruffPath)
        {
            ruffPath = null;
            if (python == null || string.IsNullOrEmpty(python.ExecutablePath))
                return false;

            string executableDirectory = Path.GetDirectoryName(python.ExecutablePath);
            if (!string.IsNullOrEmpty(executableDirectory))
            {
                string candidate = Path.Combine(executableDirectory, RuffExecutableName);
                if (File.Exists(candidate))
                {
                    ruffPath = candidate;
                    return true;
                }

                // python.exe of a global installation keeps its console scripts in the sibling Scripts folder.
                string scriptsDirectory = Path.Combine(executableDirectory, "Scripts");
                candidate = Path.Combine(scriptsDirectory, RuffExecutableName);
                if (File.Exists(candidate))
                {
                    ruffPath = candidate;
                    return true;
                }
            }

            foreach (string candidate in _findAllInPath(RuffExecutableName) ?? NoPaths)
            {
                if (IsStoreAlias(candidate))
                    continue;

                ruffPath = candidate;
                return true;
            }

            return false;
        }

        /// <summary>
        /// Version from a <c>python --version</c> line (<c>Python 3.13.15</c>); null when the text has none.
        /// </summary>
        internal static Version ParseVersion(string text)
        {
            if (string.IsNullOrEmpty(text))
                return null;

            Match match = VersionLine.Match(text);
            if (!match.Success)
                return null;

            int major = int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture);
            int minor = int.Parse(match.Groups[2].Value, CultureInfo.InvariantCulture);
            if (!match.Groups[3].Success)
                return new Version(major, minor);

            int build = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
            return new Version(major, minor, build);
        }

        /// <summary>
        /// True for the Microsoft Store alias of python.exe, which opens the Store instead of running an interpreter.
        /// </summary>
        internal static bool IsStoreAlias(string path)
        {
            return !string.IsNullOrEmpty(path) && path.IndexOf(StoreAliasSegment, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static readonly IReadOnlyList<string> NoPaths = new string[0];

        private bool TryLocateInVirtualEnvironment(string directory, out PythonExecutable executable)
        {
            executable = null;
            if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
                return false;

            foreach (string venvName in VenvDirectoryNames)
            {
                string candidate = Path.Combine(directory, venvName, "Scripts", PythonExecutableName);
                if (TryProbe(candidate, PythonExecutable.VenvSource, NoArguments, out executable))
                    return true;
            }

            return false;
        }

        private bool TryLocateFromProjectFile(string pyprojPath, out PythonExecutable executable)
        {
            executable = null;
            string interpreterPath = ReadInterpreterPath(pyprojPath);
            if (interpreterPath == null)
                return false;

            return TryProbe(interpreterPath, PythonExecutable.PyProjectSource, NoArguments, out executable);
        }

        private PythonExecutable ProbeGlobal(out string error)
        {
            error = null;
            foreach (PythonCandidate candidate in EnumerateGlobalCandidates())
            {
                PythonExecutable executable;
                if (TryProbe(candidate.Path, candidate.Source, candidate.PrefixArgs, out executable))
                    return executable;
            }

            error = MissingPythonError;
            return null;
        }

        /// <summary>Global candidates in priority order: real PATH entries, standard folders, py.exe, then WindowsApps as a last resort.</summary>
        private IEnumerable<PythonCandidate> EnumerateGlobalCandidates()
        {
            var storeAliases = new List<PythonCandidate>();

            foreach (string path in _findAllInPath(PythonExecutableName) ?? NoPaths)
            {
                if (IsStoreAlias(path))
                    storeAliases.Add(new PythonCandidate(path, PythonExecutable.PathSource, NoArguments));
                else
                    yield return new PythonCandidate(path, PythonExecutable.PathSource, NoArguments);
            }

            foreach (string path in _standardInstallCandidates() ?? NoPaths)
            {
                if (!IsStoreAlias(path) && File.Exists(path))
                    yield return new PythonCandidate(path, PythonExecutable.StandardDirectorySource, NoArguments);
            }

            foreach (string path in _findAllInPath(LauncherExecutableName) ?? NoPaths)
            {
                if (IsStoreAlias(path))
                    storeAliases.Add(new PythonCandidate(path, PythonExecutable.PyLauncherSource, LauncherArguments));
                else
                    yield return new PythonCandidate(path, PythonExecutable.PyLauncherSource, LauncherArguments);
            }

            foreach (PythonCandidate alias in storeAliases)
                yield return alias;
        }

        private bool TryProbe(string executablePath, string source, IReadOnlyList<string> prefixArgs, out PythonExecutable executable)
        {
            executable = null;
            if (string.IsNullOrEmpty(executablePath) || !File.Exists(executablePath))
                return false;

            long writeTimeTicks = ReadWriteTimeTicks(executablePath);
            string cacheKey = BuildProbeCacheKey(executablePath, prefixArgs);
            CachedVersion cached;
            if (writeTimeTicks > 0 && _probeVersionCache.TryGetValue(cacheKey, out cached) && cached.WriteTimeTicks == writeTimeTicks)
            {
                executable = new PythonExecutable(executablePath, cached.Version, source, prefixArgs);
                return true;
            }

            var candidate = new PythonExecutable(executablePath, null, source, prefixArgs);

            PythonProcessResult result;
            try
            {
                result = _runner.RunSync(candidate, VersionArguments, Path.GetDirectoryName(executablePath), VersionProbeTimeout);
            }
            catch (Exception ex)
            {
                InternalLogger.Debug($"PythonExecutableLocator: '--version' of '{executablePath}' failed: {ex.Message}");
                return false;
            }

            if (result == null || result.Cancelled || result.TimedOut || result.ExitCode != 0)
                return false;

            Version version = ParseVersion(result.StdOut) ?? ParseVersion(result.StdErr);
            if (version == null || version < MinimumVersion)
            {
                InternalLogger.Debug($"PythonExecutableLocator: '{executablePath}' is not Python {MinimumVersion} or newer (reported: {version}).");
                return false;
            }

            if (writeTimeTicks > 0)
                _probeVersionCache[cacheKey] = new CachedVersion(writeTimeTicks, version);

            executable = new PythonExecutable(executablePath, version, source, prefixArgs);
            return true;
        }

        private static string BuildProbeCacheKey(string executablePath, IReadOnlyList<string> prefixArgs)
        {
            if (prefixArgs == null || prefixArgs.Count == 0)
                return executablePath;

            return executablePath + "|" + string.Join(" ", prefixArgs);
        }

        private static long ReadWriteTimeTicks(string path)
        {
            try
            {
                return File.GetLastWriteTimeUtc(path).Ticks;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        /// <summary>
        /// Interpreter named by a .pyproj: <c>&lt;InterpreterPath&gt;</c>, then a local <c>&lt;InterpreterId&gt;</c>. The file is
        /// parsed with DTD processing prohibited and no external resolution.
        /// </summary>
        private static string ReadInterpreterPath(string pyprojPath)
        {
            if (string.IsNullOrEmpty(pyprojPath) || !File.Exists(pyprojPath))
                return null;

            string baseDirectory = Path.GetDirectoryName(pyprojPath);
            string interpreterId = null;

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
                using (var reader = XmlReader.Create(pyprojPath, settings))
                    document = XDocument.Load(reader);

                foreach (XElement element in document.Descendants())
                {
                    if (string.Equals(element.Name.LocalName, "InterpreterPath", StringComparison.OrdinalIgnoreCase))
                    {
                        string rawPath = element.Value;
                        XElement parent = element.Parent;
                        string include = parent != null && string.Equals(parent.Name.LocalName, "Interpreter", StringComparison.OrdinalIgnoreCase)
                            ? (string)parent.Attribute("Include")
                            : null;
                        string itemDir = string.IsNullOrWhiteSpace(include)
                            ? null
                            : Path.Combine(baseDirectory ?? string.Empty, include.Trim());

                        string resolved = ResolveInterpreterPath(rawPath, itemDir ?? baseDirectory)
                            ?? (itemDir != null ? ResolveInterpreterPath(rawPath, baseDirectory) : null);
                        if (resolved != null)
                            return resolved;
                    }
                    else if (interpreterId == null && string.Equals(element.Name.LocalName, "InterpreterId", StringComparison.OrdinalIgnoreCase))
                    {
                        interpreterId = element.Value;
                    }
                }
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"PythonExecutableLocator: cannot read the interpreter of '{pyprojPath}'", ex);
                return null;
            }

            return ResolveInterpreterPath(interpreterId, baseDirectory);
        }

        private static string ResolveInterpreterPath(string value, string baseDirectory)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;

            string trimmed = value.Trim();

            // A global InterpreterId such as "Global|PythonCore|3.13-64" names an installation, not a file.
            if (trimmed.IndexOf('|') >= 0)
                return null;

            try
            {
                string resolved = Path.IsPathRooted(trimmed)
                    ? Path.GetFullPath(trimmed)
                    : Path.GetFullPath(Path.Combine(baseDirectory ?? string.Empty, trimmed));

                return File.Exists(resolved) ? resolved : null;
            }
            catch (Exception ex)
            {
                InternalLogger.Debug($"PythonExecutableLocator: cannot resolve the interpreter path '{value}': {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// python.exe candidates of the standard Windows installations, the newest version first.
        /// </summary>
        private static IReadOnlyList<string> FindStandardInstallCandidates()
        {
            var candidates = new List<string>();

            AddInstallRoot(candidates, Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Python"));

            AddInstallRoot(candidates, Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));

            AddInstallRoot(candidates, Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft", "Visual Studio", "Shared"));

            return candidates;
        }

        private static void AddInstallRoot(List<string> candidates, string root)
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
                return;

            string[] directories;
            try
            {
                directories = Directory.GetDirectories(root, "Python3*");
            }
            catch (Exception ex)
            {
                InternalLogger.Debug($"PythonExecutableLocator: cannot enumerate '{root}': {ex.Message}");
                return;
            }

            Array.Sort(directories, CompareInstallationsNewestFirst);
            foreach (string directory in directories)
            {
                string candidate = Path.Combine(directory, PythonExecutableName);
                if (File.Exists(candidate))
                    candidates.Add(candidate);
            }
        }

        /// <summary>
        /// Order of installation folders: a newer Python first, so a machine with 3.9 and 3.13 uses 3.13. A name that is
        /// not an installation folder keeps the ordinal order.
        /// </summary>
        internal static int CompareInstallationsNewestFirst(string left, string right)
        {
            Version leftVersion = ParseInstallationVersion(left);
            Version rightVersion = ParseInstallationVersion(right);
            if (leftVersion == null || rightVersion == null)
                return string.Compare(right, left, StringComparison.OrdinalIgnoreCase);

            return rightVersion.CompareTo(leftVersion);
        }

        /// <summary>
        /// Version of a "Python3xx" installation folder: the first digit is the major version, so Python313 is 3.13.
        /// </summary>
        internal static Version ParseInstallationVersion(string directory)
        {
            string name = Path.GetFileName(directory);
            const string prefix = "Python";
            if (string.IsNullOrEmpty(name) || name.Length <= prefix.Length ||
                !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string digits = name.Substring(prefix.Length);
            if (!char.IsDigit(digits[0]))
                return null;

            int major = digits[0] - '0';
            int minorLength = 0;
            while (1 + minorLength < digits.Length && char.IsDigit(digits[1 + minorLength]))
                minorLength++;

            if (minorLength == 0)
                return new Version(major, 0);

            int minor;
            return int.TryParse(digits.Substring(1, minorLength), NumberStyles.Integer, CultureInfo.InvariantCulture, out minor)
                ? new Version(major, minor)
                : new Version(major, 0);
        }

        private struct PythonCandidate
        {
            public PythonCandidate(string path, string source, IReadOnlyList<string> prefixArgs)
            {
                Path = path;
                Source = source;
                PrefixArgs = prefixArgs;
            }

            public string Path { get; }

            public string Source { get; }

            public IReadOnlyList<string> PrefixArgs { get; }
        }

        private struct CachedVersion
        {
            public CachedVersion(long writeTimeTicks, Version version)
            {
                WriteTimeTicks = writeTimeTicks;
                Version = version;
            }

            public long WriteTimeTicks { get; }

            public Version Version { get; }
        }
    }
}
