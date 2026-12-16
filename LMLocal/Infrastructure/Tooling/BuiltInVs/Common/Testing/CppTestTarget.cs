using System.IO;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Cpp;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing
{
    /// <summary>Test framework of a C++ test project.</summary>
    internal enum CppTestFrameworkKind
    {
        /// <summary>Nothing in the project confirms a test framework; the project must not be run.</summary>
        Unknown,

        /// <summary>Native Unit Test project (<c>UseNativeUnitTest</c>), run through Visual Studio's vstest.console.exe.</summary>
        VsTestNative,

        GoogleTest,

        Catch2,

        Doctest,

        BoostTest
    }

    /// <summary>Everything one C++ test run needs, without DTE objects.</summary>
    internal sealed class CppTestTarget
    {
        public CppTestTarget(
            string projectPath,
            string displayPath,
            string solutionDirectory,
            string configuration,
            string platform,
            VcxprojMetadata metadata,
            string testBinaryPath)
        {
            ProjectPath = projectPath;
            DisplayPath = displayPath;
            SolutionDirectory = solutionDirectory;
            Configuration = configuration;
            Platform = platform;
            Metadata = metadata;
            TestBinaryPath = testBinaryPath;
        }

        /// <summary>Absolute path of the <c>.vcxproj</c>.</summary>
        public string ProjectPath { get; }

        /// <summary>Path shown in messages, relative to the solution folder.</summary>
        public string DisplayPath { get; }

        public string SolutionDirectory { get; }

        /// <summary>Project configuration the active solution configuration maps the project to.</summary>
        public string Configuration { get; }

        /// <summary>Project platform as the <c>.vcxproj</c> names it (<c>Win32</c>, <c>x64</c>).</summary>
        public string Platform { get; }

        public VcxprojMetadata Metadata { get; }

        /// <summary>Built test binary that is about to run.</summary>
        public string TestBinaryPath { get; }

        public string ProjectDirectory
        {
            get
            {
                try { return Path.GetDirectoryName(Path.GetFullPath(ProjectPath)) ?? SolutionDirectory; }
                catch (System.Exception) { return SolutionDirectory; }
            }
        }
    }

    /// <summary>Outcome of the framework detection: the framework, or the reason the project must not be run.</summary>
    internal sealed class CppTestFrameworkDetection
    {
        private CppTestFrameworkDetection(CppTestFrameworkKind kind, string error)
        {
            Kind = kind;
            Error = error;
        }

        public CppTestFrameworkKind Kind { get; }

        /// <summary>Why the project cannot be run; null when <see cref="Kind"/> is known.</summary>
        public string Error { get; }

        public bool Success => Error == null;

        public static CppTestFrameworkDetection Detected(CppTestFrameworkKind kind)
        {
            return new CppTestFrameworkDetection(kind, null);
        }

        public static CppTestFrameworkDetection Rejected(string error)
        {
            return new CppTestFrameworkDetection(CppTestFrameworkKind.Unknown, error);
        }
    }
}
