using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Cpp
{
    /// <summary>Outcome of the <c>vstest.console.exe</c> search.</summary>
    internal sealed class CppToolchainLocateResult
    {
        public CppToolchainLocateResult(string path, string error)
        {
            Path = path;
            Error = error;
        }

        /// <summary>Full path of <c>vstest.console.exe</c>; null when it was not found.</summary>
        public string Path { get; }

        /// <summary>Why the tool was not found; null when <see cref="Path"/> is set.</summary>
        public string Error { get; }

        public bool Success => !string.IsNullOrEmpty(Path);
    }

    internal interface ICppToolchainLocator
    {
        /// <summary>Finds Visual Studio's <c>vstest.console.exe</c>; a found path is cached, a cancelled or timed-out search is not.</summary>
        Task<CppToolchainLocateResult> TryLocateVsTestAsync(TimeSpan timeout, CancellationToken cancellationToken);
    }

    /// <summary>Locates <c>vstest.console.exe</c> next to the running IDE, through vswhere.exe, then on PATH.</summary>
    internal sealed class CppToolchainLocator : ICppToolchainLocator
    {
        internal const string MissingVsTestError =
            "vstest.console.exe was not found. Install Visual Studio with the C++ test tools; the native test adapter of Visual Studio is required to run a C++ test project.";

        private const string VsTestRelativePath = @"CommonExtensions\Microsoft\TestWindow\vstest.console.exe";
        private const string VsTestFindArgument = @"Common7\IDE\" + VsTestRelativePath;
        private const string WindowsAppsDirectory = @"\Microsoft\WindowsApps\";

        private const int VsWhereMaxOutputChars = 64 * 1024;

        private static readonly Lazy<CppToolchainLocator> LazyShared =
            new Lazy<CppToolchainLocator>(() => new CppToolchainLocator(new CppProcessRunner()));

        /// <summary>Process-wide instance for callers without dependency injection.</summary>
        public static CppToolchainLocator Shared => LazyShared.Value;

        private readonly ICppProcessRunner _processRunner;
        private readonly Func<IReadOnlyList<string>> _visualStudioDirectories;
        private readonly Func<string> _vsWherePath;
        private readonly Func<IReadOnlyList<string>> _pathCandidates;
        private readonly object _cacheGate = new object();

        private string _cachedPath;

        /// <param name="processRunner">Runner used for <c>vswhere.exe</c>; the search never starts a process on its own.</param>
        /// <param name="visualStudioDirectories">Directories that may hold <c>CommonExtensions\Microsoft\TestWindow</c>; the running IDE's own folder by default.</param>
        /// <param name="vsWherePath">Full path of <c>vswhere.exe</c>; the installer's own location by default.</param>
        /// <param name="pathCandidates">Files named <c>vstest.console.exe</c> on <c>PATH</c>; the real <c>PATH</c> by default.</param>
        internal CppToolchainLocator(
            ICppProcessRunner processRunner,
            Func<IReadOnlyList<string>> visualStudioDirectories = null,
            Func<string> vsWherePath = null,
            Func<IReadOnlyList<string>> pathCandidates = null)
        {
            _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
            _visualStudioDirectories = visualStudioDirectories ?? FindVisualStudioDirectories;
            _vsWherePath = vsWherePath ?? FindVsWhere;
            _pathCandidates = pathCandidates ?? (() => ExecutablePath.FindAllInPath("vstest.console.exe"));
        }

        public async Task<CppToolchainLocateResult> TryLocateVsTestAsync(TimeSpan timeout, CancellationToken cancellationToken)
        {
            string cached = GetCachedPath();
            if (cached != null)
                return new CppToolchainLocateResult(cached, null);

            cancellationToken.ThrowIfCancellationRequested();
            if (timeout <= TimeSpan.Zero)
                return new CppToolchainLocateResult(null, MissingVsTestError);

            var stopwatch = Stopwatch.StartNew();

            string besideVisualStudio = FindBesideVisualStudio();
            if (besideVisualStudio != null)
                return Remember(besideVisualStudio);

            CppToolchainLocateResult fromVsWhere = await LocateWithVsWhereAsync(timeout, stopwatch, cancellationToken).ConfigureAwait(false);
            if (fromVsWhere != null)
                return fromVsWhere;

            CppToolchainLocateResult fromPath = LocateOnPath(timeout, stopwatch);
            return fromPath ?? new CppToolchainLocateResult(null, MissingVsTestError);
        }

        /// <summary><c>vstest.console.exe</c> of the running IDE, when it has one.</summary>
        private string FindBesideVisualStudio()
        {
            foreach (string directory in _visualStudioDirectories() ?? new string[0])
            {
                if (string.IsNullOrWhiteSpace(directory))
                    continue;

                string candidate = CombineQuietly(directory, VsTestRelativePath);
                if (IsUsableFile(candidate))
                    return candidate;
            }

            return null;
        }

        /// <summary>Asks vswhere.exe for the newest installation; null means keep looking.</summary>
        private async Task<CppToolchainLocateResult> LocateWithVsWhereAsync(TimeSpan timeout, Stopwatch stopwatch, CancellationToken cancellationToken)
        {
            string vsWhere = _vsWherePath();
            if (string.IsNullOrEmpty(vsWhere) || !IsUsableFile(vsWhere))
                return null;

            TimeSpan remaining = RemainingTimeout(timeout, stopwatch);
            if (remaining <= TimeSpan.Zero)
                return TimedOutResult();

            var arguments = new[] { "-latest", "-products", "*", "-find", VsTestFindArgument };
            CppProcessResult run = await _processRunner
                .RunAsync(vsWhere, arguments, Path.GetDirectoryName(vsWhere), remaining, cancellationToken, null, VsWhereMaxOutputChars)
                .ConfigureAwait(false);

            if (run.TimedOut)
                return TimedOutResult();

            if (run.ExitCode != 0 || run.OutputTruncated)
            {
                InternalLogger.Debug($"CppToolchainLocator: vswhere did not return a usable path (exit code {run.ExitCode}).");
                return null;
            }

            foreach (string line in SplitLines(run.StdOut))
            {
                string candidate = line.Trim();
                if (IsUsableFile(candidate))
                    return Remember(candidate);
            }

            return null;
        }

        /// <summary>Last resort: PATH, without the WindowsApps Store alias.</summary>
        private CppToolchainLocateResult LocateOnPath(TimeSpan timeout, Stopwatch stopwatch)
        {
            if (RemainingTimeout(timeout, stopwatch) <= TimeSpan.Zero)
                return TimedOutResult();

            foreach (string candidate in _pathCandidates() ?? new string[0])
            {
                if (string.IsNullOrWhiteSpace(candidate) || candidate.IndexOf(WindowsAppsDirectory, StringComparison.OrdinalIgnoreCase) >= 0)
                    continue;

                if (IsUsableFile(candidate))
                    return Remember(candidate);
            }

            return null;
        }

        private CppToolchainLocateResult Remember(string path)
        {
            lock (_cacheGate)
                _cachedPath = path;

            return new CppToolchainLocateResult(path, null);
        }

        private string GetCachedPath()
        {
            lock (_cacheGate)
            {
                if (_cachedPath != null && File.Exists(_cachedPath))
                    return _cachedPath;

                return null;
            }
        }

        /// <summary>A timeout is reported as such and never cached.</summary>
        private static CppToolchainLocateResult TimedOutResult()
        {
            return new CppToolchainLocateResult(null,
                "The search for vstest.console.exe ran out of time before it finished. Try again, or run the tests from Visual Studio Test Explorer.");
        }

        private static TimeSpan RemainingTimeout(TimeSpan timeout, Stopwatch stopwatch)
        {
            TimeSpan remaining = timeout - stopwatch.Elapsed;
            return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }

        private static bool IsUsableFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return false;

            try
            {
                return File.Exists(path);
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string CombineQuietly(string directory, string relativePath)
        {
            try
            {
                return Path.Combine(directory, relativePath);
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static IEnumerable<string> SplitLines(string text)
        {
            if (string.IsNullOrEmpty(text))
                return new string[0];

            return text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>Folders of the running IDE (<c>...\Common7\IDE\</c>), shared with the locators of other tools shipped with Visual Studio.</summary>
        internal static IReadOnlyList<string> FindVisualStudioDirectories()
        {
            var directories = new List<string>();

            AddDirectory(directories, AppDomain.CurrentDomain.BaseDirectory);
            try
            {
                AddDirectory(directories, Path.GetDirectoryName(Process.GetCurrentProcess().MainModule?.FileName));
            }
            catch (Exception ex)
            {
                InternalLogger.Debug($"CppToolchainLocator: cannot read the folder of the current process: {ex.Message}");
            }

            return directories;
        }

        private static void AddDirectory(List<string> directories, string directory)
        {
            if (string.IsNullOrWhiteSpace(directory))
                return;

            foreach (string existing in directories)
            {
                if (string.Equals(existing, directory, StringComparison.OrdinalIgnoreCase))
                    return;
            }

            directories.Add(directory);
        }

        private static string FindVsWhere()
        {
            string programFilesX86 = Environment.GetEnvironmentVariable("ProgramFiles(x86)");
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            foreach (string root in new[] { programFilesX86, programFiles })
            {
                if (string.IsNullOrEmpty(root))
                    continue;

                string candidate = Path.Combine(root, @"Microsoft Visual Studio\Installer\vswhere.exe");
                if (IsUsableFile(candidate))
                    return candidate;
            }

            return ExecutablePath.FindInPath("vswhere.exe");
        }
    }
}
