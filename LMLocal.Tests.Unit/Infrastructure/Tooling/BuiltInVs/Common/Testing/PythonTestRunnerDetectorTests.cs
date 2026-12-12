using System;
using System.IO;
using System.Threading;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Python;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing;
using LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Python;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Testing
{
    /// <summary>
    /// The runner is chosen without a build step: the project file wins, then a pytest.exe next to the interpreter, then
    /// a short import probe that is cached per interpreter.
    /// </summary>
    [TestFixture]
    public class PythonTestRunnerDetectorTests
    {
        private TempFolder _folder;
        private FakePythonProcessRunner _runner;
        private string _pythonPath;

        [SetUp]
        public void SetUp()
        {
            _folder = new TempFolder();
            _runner = new FakePythonProcessRunner();

            // Created once: the probe cache key includes the write time of the interpreter.
            _pythonPath = _folder.CreateFile(Path.Combine("Python313", "python.exe"));
        }

        [TearDown]
        public void TearDown()
        {
            _folder.Dispose();
        }

        [Test]
        public void DetectAsync_ProjectFileNamesPytest_ReturnsPytestWithoutAProbe()
        {
            string pyproj = _folder.CreateFile("app.pyproj",
                "<Project><PropertyGroup><TestFramework>Pytest</TestFramework></PropertyGroup></Project>");

            var detector = new PythonTestRunnerDetector(_runner);

            Assert.That(Detect(detector, pyproj), Is.EqualTo(PythonTestRunnerKind.Pytest));
            Assert.That(_runner.Invocations, Is.Empty);
        }

        [Test]
        public void DetectAsync_ProjectFileNamesUnittest_ReturnsUnittest()
        {
            string pyproj = _folder.CreateFile("app.pyproj",
                "<Project><PropertyGroup><TestFramework>unittest</TestFramework></PropertyGroup></Project>");

            var detector = new PythonTestRunnerDetector(_runner);

            Assert.That(Detect(detector, pyproj), Is.EqualTo(PythonTestRunnerKind.Unittest));
            Assert.That(_runner.Invocations, Is.Empty);
        }

        [Test]
        public void DetectAsync_ProjectFileWithAnUnknownFramework_FallsBackToTheProbe()
        {
            string pyproj = _folder.CreateFile("app.pyproj",
                "<Project><PropertyGroup><TestFramework>SomethingElse</TestFramework></PropertyGroup></Project>");

            var detector = new PythonTestRunnerDetector(_runner);
            _runner.Handler = invocation => new PythonProcessResult { ExitCode = 0 };

            Assert.That(Detect(detector, pyproj), Is.EqualTo(PythonTestRunnerKind.Pytest));
            Assert.That(_runner.Invocations.Count, Is.EqualTo(1));
        }

        [Test]
        public void DetectAsync_PytestExecutableBesideTheInterpreter_ReturnsPytestWithoutAProbe()
        {
            _folder.CreateFile(Path.Combine("Python313", "pytest.exe"));

            var detector = new PythonTestRunnerDetector(_runner);

            Assert.That(Detect(detector, null), Is.EqualTo(PythonTestRunnerKind.Pytest));
            Assert.That(_runner.Invocations, Is.Empty);
        }

        [Test]
        public void DetectAsync_ImportProbeSucceeds_ReturnsPytest()
        {
            _runner.Handler = invocation => new PythonProcessResult { ExitCode = 0 };

            var detector = new PythonTestRunnerDetector(_runner);

            Assert.That(Detect(detector, null), Is.EqualTo(PythonTestRunnerKind.Pytest));
            Assert.That(_runner.Invocations[0].ArgumentLine, Does.Contain("import pytest"));
            Assert.That(_runner.Invocations[0].Arguments, Does.Not.Contain("-I"), "user site-packages must stay visible to match python -m pytest");
            Assert.That(_runner.Invocations[0].WorkingDirectory, Is.EqualTo(Path.GetTempPath()));
        }

        [Test]
        public void DetectAsync_ImportProbeFails_ReturnsUnittest()
        {
            _runner.Handler = invocation => new PythonProcessResult { ExitCode = 1 };

            var detector = new PythonTestRunnerDetector(_runner);

            Assert.That(Detect(detector, null), Is.EqualTo(PythonTestRunnerKind.Unittest));
        }

        [Test]
        public void DetectAsync_SecondCallOfTheSameInterpreter_UsesTheCache()
        {
            _runner.Handler = invocation => new PythonProcessResult { ExitCode = 1 };

            var detector = new PythonTestRunnerDetector(_runner);

            Detect(detector, null);
            Detect(detector, null);

            Assert.That(_runner.Invocations.Count, Is.EqualTo(1));
        }

        [Test]
        public void FindPytestExecutable_WithoutAnyExecutable_IsNull()
        {
            Assert.That(PythonTestRunnerDetector.FindPytestExecutable(PythonFor(_pythonPath)), Is.Null);
        }

        [Test]
        public void FindPytestExecutable_FindsTheToolInTheSiblingScriptsFolder()
        {
            string pytest = _folder.CreateFile(Path.Combine("Python313", "Scripts", "pytest.exe"));

            Assert.That(PythonTestRunnerDetector.FindPytestExecutable(PythonFor(_pythonPath)), Is.EqualTo(pytest));
        }

        [Test]
        public void DetectAsync_CancelledProbe_ThrowsAndDoesNotCache()
        {
            int calls = 0;
            _runner.Handler = invocation =>
            {
                calls++;
                return calls == 1
                    ? new PythonProcessResult { Cancelled = true, ExitCode = -1 }
                    : new PythonProcessResult { ExitCode = 0 };
            };

            var detector = new PythonTestRunnerDetector(_runner);

            Assert.That(() => Detect(detector, null), Throws.TypeOf<OperationCanceledException>());
            Assert.That(Detect(detector, null), Is.EqualTo(PythonTestRunnerKind.Pytest));
            Assert.That(calls, Is.EqualTo(2));
        }

        [Test]
        public void DetectAsync_TimedOutProbe_DoesNotCacheUnittest()
        {
            int calls = 0;
            _runner.Handler = invocation =>
            {
                calls++;
                return calls == 1
                    ? new PythonProcessResult { TimedOut = true, ExitCode = -1 }
                    : new PythonProcessResult { ExitCode = 0 };
            };

            var detector = new PythonTestRunnerDetector(_runner);

            Assert.That(Detect(detector, null), Is.EqualTo(PythonTestRunnerKind.Unittest));
            Assert.That(Detect(detector, null), Is.EqualTo(PythonTestRunnerKind.Pytest));
            Assert.That(calls, Is.EqualTo(2));
        }

        [Test]
        public void ReadProjectUnittestSettings_ReadsRootDirectoryAndPattern()
        {
            string pyproj = _folder.CreateFile("app.pyproj",
                "<Project><PropertyGroup><UnitTestRootDirectory>tests</UnitTestRootDirectory><UnitTestPattern>*_test.py</UnitTestPattern></PropertyGroup></Project>");

            string rootDir;
            string pattern;
            PythonTestRunnerDetector.ReadProjectUnittestSettings(pyproj, out rootDir, out pattern);

            Assert.That(rootDir, Is.EqualTo("tests"));
            Assert.That(pattern, Is.EqualTo("*_test.py"));
        }

        private PythonTestRunnerKind Detect(PythonTestRunnerDetector detector, string pyproj)
        {
            return detector
                .DetectAsync(PythonFor(_pythonPath), _folder.Path, pyproj, CancellationToken.None)
                .GetAwaiter()
                .GetResult();
        }

        private static PythonExecutable PythonFor(string path)
        {
            return new PythonExecutable(path, new Version(3, 13, 0), PythonExecutable.PathSource);
        }
    }
}
