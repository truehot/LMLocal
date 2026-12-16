using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Cpp;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing
{
    internal interface ICppTestFrameworkDetector
    {
        /// <summary>Decides the framework from the project metadata; the <c>--help</c> probe runs only when the references are ambiguous.</summary>
        Task<CppTestFrameworkDetection> DetectAsync(CppTestTarget target, TimeSpan probeTimeout, CancellationToken cancellationToken);
    }

    /// <summary>Recognizes the test framework of a <c>.vcxproj</c>; a project without test metadata is never executed.</summary>
    internal sealed class CppTestFrameworkDetector : ICppTestFrameworkDetector
    {
        private const int ProbeMaxOutputChars = 16 * 1024;

        private static readonly TimeSpan MaxProbeTimeout = TimeSpan.FromSeconds(3);

        private static readonly string[] HintExtensions = { ".lib", ".a", ".targets", ".props", ".vcxproj" };

        private static readonly HashSet<string> GoogleTestNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "googletest", "gtest", "gtestd", "gtest_main", "gtest_maind", "gmock", "gmockd", "gmock_main", "gmock_maind"
        };

        private static readonly HashSet<string> Catch2Names = new HashSet<string>(StringComparer.Ordinal)
        {
            "catch2", "catch2d", "catch2main", "catch2maind", "catch2withmain", "catch2withmaind"
        };

        /// <summary>Probe results by binary path and write time.</summary>
        private static readonly ConcurrentDictionary<string, CppTestFrameworkKind> ProbeCache =
            new ConcurrentDictionary<string, CppTestFrameworkKind>(StringComparer.OrdinalIgnoreCase);

        private readonly ICppProcessRunner _processRunner;

        internal CppTestFrameworkDetector(ICppProcessRunner processRunner)
        {
            _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        }

        public async Task<CppTestFrameworkDetection> DetectAsync(CppTestTarget target, TimeSpan probeTimeout, CancellationToken cancellationToken)
        {
            if (target == null)
                throw new ArgumentNullException(nameof(target));

            VcxprojMetadata metadata = target.Metadata;
            bool producesDll = metadata.ProducesDynamicLibrary;

            if (metadata.UsesNativeUnitTest)
                return producesDll
                    ? CppTestFrameworkDetection.Detected(CppTestFrameworkKind.VsTestNative)
                    : CppTestFrameworkDetection.Rejected(
                        $"'{target.DisplayPath}' declares the Native Unit Test framework but builds a '{metadata.TargetExt}' file; a Native Unit Test project must build a .dll.");

            CppTestFrameworkKind fromMetadata = ClassifyHints(metadata);
            if (fromMetadata == CppTestFrameworkKind.VsTestNative)
                return producesDll
                    ? CppTestFrameworkDetection.Detected(CppTestFrameworkKind.VsTestNative)
                    : CppTestFrameworkDetection.Rejected(
                        $"'{target.DisplayPath}' references CppUnitTestFramework but builds a '{metadata.TargetExt}' file; a Native Unit Test project must build a .dll.");

            if (!HasTestHints(metadata))
                return CppTestFrameworkDetection.Rejected(
                    $"Test framework was not recognized for '{target.DisplayPath}'; no executable was started. " +
                    "Only a C++ project with the Native Unit Test framework or with a GoogleTest, Catch2, doctest or Boost.Test reference can be run.");

            if (!metadata.ProducesExecutable)
                return CppTestFrameworkDetection.Rejected(
                    $"'{target.DisplayPath}' builds a '{metadata.TargetExt}' file; no executable was started. " +
                    "GoogleTest, Catch2, doctest and Boost.Test tests run from a test .exe, and a .dll runs only as a Native Unit Test project.");

            if (fromMetadata != CppTestFrameworkKind.Unknown)
                return CppTestFrameworkDetection.Detected(fromMetadata);

            (CppTestFrameworkKind Kind, bool TimedOut) probe = await ProbeAsync(target, probeTimeout, cancellationToken).ConfigureAwait(false);
            if (probe.Kind != CppTestFrameworkKind.Unknown)
                return CppTestFrameworkDetection.Detected(probe.Kind);

            if (probe.TimedOut)
            {
                TimeSpan limit = probeTimeout <= MaxProbeTimeout ? probeTimeout : MaxProbeTimeout;
                int seconds = Math.Max(1, (int)Math.Round(limit.TotalSeconds, MidpointRounding.AwayFromZero));
                return CppTestFrameworkDetection.Rejected(
                    $"The --help probe of '{Path.GetFileName(target.TestBinaryPath)}' did not finish within {seconds} s, so the test framework of '{target.DisplayPath}' could not be identified; no tests were run. " +
                    "The project names more than one test framework.");
            }

            return CppTestFrameworkDetection.Rejected(
                $"Test framework was not recognized for '{target.DisplayPath}'; no tests were run. " +
                "The project names more than one test framework, and the --help output of its binary did not identify one.");
        }

        /// <summary>Framework named by the project references; different ones give <see cref="CppTestFrameworkKind.Unknown"/>.</summary>
        private static CppTestFrameworkKind ClassifyHints(VcxprojMetadata metadata)
        {
            CppTestFrameworkKind found = CppTestFrameworkKind.Unknown;
            foreach (string hint in metadata.TestFrameworkHints)
            {
                CppTestFrameworkKind kind = ClassifyHint(hint);
                if (kind == CppTestFrameworkKind.Unknown)
                    continue;

                if (found != CppTestFrameworkKind.Unknown && found != kind)
                    return CppTestFrameworkKind.Unknown;

                found = kind;
            }

            return found;
        }

        /// <summary>True when a reference names a test framework.</summary>
        private static bool HasTestHints(VcxprojMetadata metadata)
        {
            foreach (string hint in metadata.TestFrameworkHints)
            {
                if (ClassifyHint(hint) != CppTestFrameworkKind.Unknown)
                    return true;
            }

            return false;
        }

        /// <summary>Framework named by one reference, compared by whole name parts so that <c>LoggingTestUtils</c> is not <c>gtest</c>.</summary>
        internal static CppTestFrameworkKind ClassifyHint(string hint)
        {
            string[] parts = HintName(hint).Split(new[] { '.', '-', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                if (GoogleTestNames.Contains(part))
                    return CppTestFrameworkKind.GoogleTest;

                if (part == "cppunittestframework")
                    return CppTestFrameworkKind.VsTestNative;

                if (Catch2Names.Contains(part))
                    return CppTestFrameworkKind.Catch2;

                if (part == "doctest")
                    return CppTestFrameworkKind.Doctest;

                if (part.StartsWith("boost_unit_test_framework", StringComparison.Ordinal)
                    || part.StartsWith("libboost_unit_test_framework", StringComparison.Ordinal)
                    || (part == "boost" && i + 1 < parts.Length && parts[i + 1] == "test"))
                {
                    return CppTestFrameworkKind.BoostTest;
                }
            }

            return CppTestFrameworkKind.Unknown;
        }

        private static string HintName(string hint)
        {
            string name = hint.Trim().ToLowerInvariant();
            int separator = name.LastIndexOfAny(new[] { '\\', '/' });
            if (separator >= 0)
                name = name.Substring(separator + 1);

            foreach (string extension in HintExtensions)
            {
                if (name.EndsWith(extension, StringComparison.Ordinal))
                    return name.Substring(0, name.Length - extension.Length);
            }

            return name;
        }

        /// <summary>Asks the binary for its options within <see cref="MaxProbeTimeout"/>; only a recognized answer is cached by path and write time.</summary>
        private async Task<(CppTestFrameworkKind Kind, bool TimedOut)> ProbeAsync(CppTestTarget target, TimeSpan probeTimeout, CancellationToken cancellationToken)
        {
            string binaryPath = target.TestBinaryPath;
            if (string.IsNullOrEmpty(binaryPath))
                return (CppTestFrameworkKind.Unknown, false);

            DateTime lastWriteTime;
            try
            {
                if (!File.Exists(binaryPath))
                    return (CppTestFrameworkKind.Unknown, false);

                lastWriteTime = File.GetLastWriteTimeUtc(binaryPath);
            }
            catch (Exception ex)
            {
                InternalLogger.Debug($"CppTestFrameworkDetector: cannot read '{binaryPath}': {ex.Message}");
                return (CppTestFrameworkKind.Unknown, false);
            }

            string cacheKey = binaryPath + "|" + lastWriteTime.Ticks;
            CppTestFrameworkKind cached;
            if (ProbeCache.TryGetValue(cacheKey, out cached))
                return (cached, false);

            TimeSpan timeout = probeTimeout <= MaxProbeTimeout ? probeTimeout : MaxProbeTimeout;
            if (timeout <= TimeSpan.Zero)
                return (CppTestFrameworkKind.Unknown, true);

            CppProcessResult run;
            try
            {
                run = await _processRunner
                    .RunAsync(binaryPath, new[] { "--help" }, target.ProjectDirectory, timeout, cancellationToken, null, ProbeMaxOutputChars)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                InternalLogger.Debug($"CppTestFrameworkDetector: the --help probe of '{binaryPath}' failed: {ex.Message}");
                return (CppTestFrameworkKind.Unknown, false);
            }

            if (run.TimedOut)
                return (CppTestFrameworkKind.Unknown, true);

            CppTestFrameworkKind kind = ClassifyHelpOutput(run.Combined);
            if (kind != CppTestFrameworkKind.Unknown)
                ProbeCache[cacheKey] = kind;

            return (kind, false);
        }

        /// <summary>Framework named by the options a test binary prints in its help.</summary>
        internal static CppTestFrameworkKind ClassifyHelpOutput(string output)
        {
            if (string.IsNullOrEmpty(output))
                return CppTestFrameworkKind.Unknown;

            if (Contains(output, "--gtest_filter") || Contains(output, "--gtest_output") || Contains(output, "--gtest_list_tests"))
                return CppTestFrameworkKind.GoogleTest;

            if (Contains(output, "--doctest-") || Contains(output, "--dt-test-case") || Contains(output, "--dt-reporters"))
                return CppTestFrameworkKind.Doctest;

            if (Contains(output, "--run_test") && Contains(output, "--log_format"))
                return CppTestFrameworkKind.BoostTest;

            if (Contains(output, "catch") && (Contains(output, "--reporter") || Contains(output, "--list-tests")))
                return CppTestFrameworkKind.Catch2;

            return CppTestFrameworkKind.Unknown;
        }

        private static bool Contains(string text, string value)
        {
            return text.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
        }
    }
}
