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
    /// The response a Python run produces: exact statistics, an explicit reason whenever the run did not prove anything,
    /// and the shared output budgets.
    /// </summary>
    [TestFixture]
    public class PythonTestRunnerTests
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(1);

        private TempFolder _folder;
        private FakeToolProcessRunner _runner;
        private FakePythonExecutableLocator _locator;
        private FakePythonTestRunnerDetector _detector;

        [SetUp]
        public void SetUp()
        {
            _folder = new TempFolder();
            _runner = new FakeToolProcessRunner();
            _locator = new FakePythonExecutableLocator
            {
                Executable = new PythonExecutable(@"C:\Python313\python.exe", new Version(3, 13, 0), PythonExecutable.PathSource)
            };
            _detector = new FakePythonTestRunnerDetector();
        }

        [TearDown]
        public void TearDown()
        {
            _folder.Dispose();
        }

        [Test]
        public void RunAsync_PytestPassingRun_IsSuccessful()
        {
            _detector.Kind = PythonTestRunnerKind.Pytest;
            _runner.Handler = invocation => new ToolProcessResult { ExitCode = 0, StdOut = "1 passed in 0.01s\n" };

            PythonTestRunSummary summary = Run();

            Assert.Multiple(() =>
            {
                Assert.That(summary.Success, Is.True);
                Assert.That(summary.Total, Is.EqualTo(1));
                Assert.That(summary.Passed, Is.EqualTo(1));
                Assert.That(summary.Failed, Is.Zero);
                Assert.That(summary.ErrorText, Is.Null);
            });
            Assert.That(summary.Output, Does.Contain("Runner: pytest (Python 3.13.0)"));
            Assert.That(summary.Output, Does.Contain("Total: 1, Passed: 1, Failed: 0, Skipped: 0"));
        }

        [Test]
        public void RunAsync_PytestArguments_IncludeTheJUnitReport()
        {
            _detector.Kind = PythonTestRunnerKind.Pytest;
            _runner.Handler = invocation => new ToolProcessResult { ExitCode = 0, StdOut = "1 passed in 0.01s" };

            Run();

            Assert.That(_runner.Invocations[0].ArgumentLine, Does.Contain("--junitxml="));
            Assert.That(_runner.Invocations[0].ArgumentLine, Does.Contain("-m pytest"));
        }

        [Test]
        public void RunAsync_UnittestFailure_ReportsTheStatisticsAndTheBlock()
        {
            _detector.Kind = PythonTestRunnerKind.Unittest;
            _runner.Handler = invocation => new ToolProcessResult
            {
                ExitCode = 1,
                StdOut = "test_a (test_mod.TestX.test_a) ... ok\n"
                    + "test_b (test_mod.TestX.test_b) ... FAIL\n"
                    + "======================================================================\n"
                    + "FAIL: test_b (test_mod.TestX.test_b)\n"
                    + "----------------------------------------------------------------------\n"
                    + "AssertionError: 1 != 2\n"
                    + "----------------------------------------------------------------------\n"
                    + "Ran 2 tests in 0.001s\n\n"
                    + "FAILED (failures=1)\n"
            };

            PythonTestRunSummary summary = Run();

            Assert.That(summary.Success, Is.False);
            Assert.That(summary.Total, Is.EqualTo(2));
            Assert.That(summary.Passed, Is.EqualTo(1));
            Assert.That(summary.Failed, Is.EqualTo(1));
            Assert.That(summary.ErrorText, Is.EqualTo("Tests failed. Passed: 1, Failed: 1, Skipped: 0."));
            Assert.That(summary.Output, Does.Contain("FAIL: test_b"));
        }

        [Test]
        public void RunAsync_NoTestsWithoutFilter_SaysNoTestsWereFound()
        {
            _detector.Kind = PythonTestRunnerKind.Unittest;
            _runner.Handler = invocation => new ToolProcessResult { ExitCode = 0, StdOut = "Ran 0 tests in 0.000s\n\nOK\n" };

            PythonTestRunSummary summary = Run();

            Assert.That(summary.Success, Is.False, "zero tests never prove that the code works");
            Assert.That(summary.Total, Is.Zero);
            Assert.That(summary.ErrorText, Is.EqualTo("No tests were found in 'tests'."));
        }

        [Test]
        public void RunAsync_NoTestsWithFilter_ReportsTheFilter()
        {
            _detector.Kind = PythonTestRunnerKind.Pytest;
            _runner.Handler = invocation => new ToolProcessResult { ExitCode = 5, StdOut = "no tests ran in 0.01s\n" };

            PythonTestRunSummary summary = Run(filter: PythonTestArgumentsBuilder.NormalizeFilter("Absent"));

            Assert.That(summary.ErrorText, Is.EqualTo("0 tests matched filter 'Absent'."));
        }

        [Test]
        public void RunAsync_CollectionError_ExplainsTheImportFailure()
        {
            _detector.Kind = PythonTestRunnerKind.Pytest;
            _runner.Handler = invocation => new ToolProcessResult
            {
                ExitCode = 2,
                StdOut = "ERROR collecting tests/test_app.py\nModuleNotFoundError: No module named 'dep'\n"
            };

            PythonTestRunSummary summary = Run();

            Assert.That(summary.Success, Is.False);
            Assert.That(summary.ErrorText, Does.StartWith("Test collection failed:"));
            Assert.That(summary.ErrorText, Does.Contain("ERROR collecting"));
        }

        [Test]
        public void RunAsync_DetailedOutputOfALargeRun_IsReplacedByANote()
        {
            _detector.Kind = PythonTestRunnerKind.Pytest;
            _runner.Handler = invocation => new ToolProcessResult { ExitCode = 0, StdOut = "150 passed in 0.30s\n" };

            PythonTestRunSummary summary = Run(includeFullOutput: true);

            Assert.That(summary.Success, Is.True);
            Assert.That(summary.Total, Is.EqualTo(150));
            Assert.That(summary.Output, Does.StartWith("[NOTE] include_full_output was ignored"));
            Assert.That(summary.Output, Does.Contain("150 tests ran"));
        }

        [Test]
        public void RunAsync_DetailedOutputOfASmallRun_ContainsTheConsoleLog()
        {
            _detector.Kind = PythonTestRunnerKind.Pytest;
            _runner.Handler = invocation => new ToolProcessResult { ExitCode = 0, StdOut = "1 passed in 0.01s\n" };

            PythonTestRunSummary summary = Run(includeFullOutput: true);

            Assert.That(summary.Output, Does.Contain("===== CONSOLE OUTPUT ====="));
            Assert.That(summary.Output, Does.Contain("1 passed in 0.01s"));
        }

        [Test]
        public void RunAsync_NoInterpreter_IsAnExplicitFailure()
        {
            _locator.Executable = null;

            PythonTestRunSummary summary = Run();

            Assert.That(summary.Success, Is.False);
            Assert.That(summary.ErrorText, Is.EqualTo(PythonExecutableLocator.MissingPythonError));
            Assert.That(_runner.Invocations, Is.Empty);
        }

        [Test]
        public void RunAsync_CancelledRun_Throws()
        {
            _detector.Kind = PythonTestRunnerKind.Unittest;
            _runner.Handler = invocation => new ToolProcessResult { ExitCode = -1, Cancelled = true };

            var runner = new PythonTestRunner(_locator, _runner, _detector);

            Assert.That(
                () => runner.RunAsync(Target(), null, false, Timeout, CancellationToken.None).GetAwaiter().GetResult(),
                Throws.TypeOf<OperationCanceledException>());
        }

        [Test]
        public void RunAsync_FullOutputExceedingBudget_StaysWithinFullOutputMaxChars()
        {
            _detector.Kind = PythonTestRunnerKind.Unittest;
            _runner.Handler = invocation => new ToolProcessResult
            {
                ExitCode = 0,
                StdErr = new string('A', TestOutputBudgets.FullOutputMaxChars + 5000) + "\nRan 1 test in 0.01s\n\nOK\n"
            };

            PythonTestRunSummary summary = Run(filter: "test_a", includeFullOutput: true);

            Assert.That(summary.Output.Length, Is.LessThanOrEqualTo(TestOutputBudgets.FullOutputMaxChars));
            Assert.That(summary.Output, Does.Contain("[output truncated to"));
        }

        [Test]
        public void RunAsync_Unittest_UsesStartDirectoryFromTarget()
        {
            _detector.Kind = PythonTestRunnerKind.Unittest;
            _runner.Handler = invocation => new ToolProcessResult
            {
                ExitCode = 0,
                StdErr = "Ran 1 test in 0.01s\n\nOK\n"
            };

            var runner = new PythonTestRunner(_locator, _runner, _detector);
            var target = new PythonTestTarget(_folder.Path, _folder.Path, "tests", startDirectory: "tests", discoveryPattern: "*_test.py");
            runner.RunAsync(target, null, false, Timeout, CancellationToken.None).GetAwaiter().GetResult();

            int startIdx = _runner.Invocations[0].Arguments.IndexOf("-s");
            Assert.That(startIdx, Is.GreaterThanOrEqualTo(0));
            Assert.That(_runner.Invocations[0].Arguments[startIdx + 1], Is.EqualTo("tests"));
        }

        [Test]
        public void RunAsync_PytestUsageError_PreservesDiagnosticInsteadOfNoTestsFound()
        {
            _detector.Kind = PythonTestRunnerKind.Pytest;
            _runner.Handler = invocation => new ToolProcessResult
            {
                ExitCode = 4,
                StdErr = "ERROR: usage: pytest [options]\npytest: error: unrecognized arguments: --bogus\n"
            };

            PythonTestRunSummary summary = Run();

            Assert.Multiple(() =>
            {
                Assert.That(summary.Success, Is.False);
                Assert.That(summary.Total, Is.Zero);
                Assert.That(summary.ErrorText, Does.Contain("pytest exited with code 4."));
                Assert.That(summary.ErrorText, Does.Contain("unrecognized arguments: --bogus"));
                Assert.That(summary.Output, Does.Contain("unrecognized arguments: --bogus"));
            });
        }

        [Test]
        public void RunAsync_PytestMissingModule_PreservesDiagnosticInsteadOfNoTestsFound()
        {
            _detector.Kind = PythonTestRunnerKind.Pytest;
            _runner.Handler = invocation => new ToolProcessResult
            {
                ExitCode = 1,
                StdErr = "C:\\Python313\\python.exe: No module named pytest\n"
            };

            PythonTestRunSummary summary = Run();

            Assert.Multiple(() =>
            {
                Assert.That(summary.Success, Is.False);
                Assert.That(summary.Total, Is.Zero);
                Assert.That(summary.ErrorText, Does.Contain("pytest exited with code 1."));
                Assert.That(summary.ErrorText, Does.Contain("No module named pytest"));
                Assert.That(summary.Output, Does.Contain("No module named pytest"));
            });
        }

        [Test]
        public void RunAsync_UnittestExitCode5ZeroTests_ReportsNoTestsFoundAndFilter()
        {
            _detector.Kind = PythonTestRunnerKind.Unittest;
            _runner.Handler = invocation => new ToolProcessResult
            {
                ExitCode = 5,
                StdErr = "----------------------------------------------------------------------\nRan 0 tests in 0.000s\n\nNO TESTS RAN\n"
            };

            PythonTestRunSummary withoutFilter = Run();
            Assert.That(withoutFilter.ErrorText, Is.EqualTo("No tests were found in 'tests'."));

            PythonTestRunSummary withFilter = Run(filter: "Absent");
            Assert.That(withFilter.ErrorText, Is.EqualTo("0 tests matched filter 'Absent'."));
        }

        [Test]
        public void RunAsync_UnittestSubfolder_PassesTopLevelOnlyForPackages()
        {
            _detector.Kind = PythonTestRunnerKind.Unittest;
            _runner.Handler = invocation => new ToolProcessResult
            {
                ExitCode = 0,
                StdErr = "Ran 1 test in 0.01s\n\nOK\n"
            };

            _folder.CreateFile(System.IO.Path.Combine("plain_tests", "test_a.py"), "");
            _folder.CreateFile(System.IO.Path.Combine("pkg_tests", "__init__.py"), "");
            _folder.CreateFile(System.IO.Path.Combine("pkg_tests", "test_b.py"), "");

            var runner = new PythonTestRunner(_locator, _runner, _detector);
            runner.RunAsync(new PythonTestTarget(_folder.Path, _folder.Path, "plain_tests", startDirectory: "plain_tests"), null, false, Timeout, CancellationToken.None).GetAwaiter().GetResult();
            runner.RunAsync(new PythonTestTarget(_folder.Path, _folder.Path, "pkg_tests", startDirectory: "pkg_tests"), null, false, Timeout, CancellationToken.None).GetAwaiter().GetResult();

            Assert.That(_runner.Invocations[0].Arguments, Does.Not.Contain("-t"));
            int topIdx = _runner.Invocations[1].Arguments.IndexOf("-t");
            Assert.That(topIdx, Is.GreaterThanOrEqualTo(0));
            Assert.That(_runner.Invocations[1].Arguments[topIdx + 1], Is.EqualTo("."));
        }

        [Test]
        public void RunAsync_UnittestSingleFileTarget_InvokesDirectFileWithoutDiscover()
        {
            _detector.Kind = PythonTestRunnerKind.Unittest;
            _runner.Handler = invocation => new ToolProcessResult
            {
                ExitCode = 0,
                StdErr = "Ran 1 test in 0.01s\n\nOK\n"
            };

            var runner = new PythonTestRunner(_locator, _runner, _detector);
            var target = new PythonTestTarget(
                _folder.Path,
                _folder.Path,
                "tests/test_app.py",
                targetArgument: "tests/test_app.py",
                unittestTargetFile: "tests/test_app.py");
            runner.RunAsync(target, "test_one", false, Timeout, CancellationToken.None).GetAwaiter().GetResult();

            Assert.That(_runner.Invocations[0].Arguments, Is.EqualTo(new[]
            {
                "-m", "unittest", "-v", "-k", "test_one", "tests/test_app.py"
            }));
        }

        [Test]
        public void FindProjectRoot_InTheDriveRoot_KeepsItsSeparator()
        {
            string driveRoot = Path.GetPathRoot(Path.GetTempPath());

            Assert.That(PythonTestRunner.FindProjectRoot(driveRoot, driveRoot), Is.EqualTo(driveRoot));
        }

        [Test]
        public void FindProjectRoot_WithoutConfigMarkers_FallsBackToSolutionRoot()
        {
            string testFile = _folder.CreateFile(System.IO.Path.Combine("tests", "test_app.py"), "");
            string testsDir = System.IO.Path.GetDirectoryName(testFile);

            Assert.That(PythonTestRunner.FindProjectRoot(testsDir, _folder.Path), Is.EqualTo(_folder.Path));
        }

        private PythonTestRunSummary Run(string filter = null, bool includeFullOutput = false)
        {
            var runner = new PythonTestRunner(_locator, _runner, _detector);
            return runner.RunAsync(Target(), filter, includeFullOutput, Timeout, CancellationToken.None).GetAwaiter().GetResult();
        }

        private PythonTestTarget Target()
        {
            return new PythonTestTarget(_folder.Path, _folder.Path, "tests");
        }
    }
}
