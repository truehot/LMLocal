using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Cpp;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing;
using LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Cpp;
using LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Python;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Testing
{
    /// <summary>C++ test run end to end with fake processes.</summary>
    [TestFixture]
    public class CppTestRunnerTests
    {
        private TempFolder _folder;

        [SetUp]
        public void SetUp()
        {
            _folder = new TempFolder();
        }

        [TearDown]
        public void TearDown()
        {
            _folder.Dispose();
        }

        [Test]
        public async Task RunAsync_GoogleTest_ParsesTheReportAndDeletesIt()
        {
            string binary = _folder.CreateFile("MathTests.exe", "binary");
            string reportPath = null;
            var runner = new FakeCppProcessRunner
            {
                Responder = run =>
                {
                    reportPath = FindReportPath(run);
                    if (reportPath != null)
                        File.WriteAllText(reportPath, GoogleTestReport);

                    return new CppProcessResult { ExitCode = 0, StdOut = "[  PASSED  ] 1 test." };
                }
            };

            CppTestRunSummary summary = await CreateRunner(runner, CppTestFrameworkKind.GoogleTest)
                .RunAsync(CreateTarget(binary, "Application", false, "x64", "Microsoft.googletest"), null, false, TimeSpan.FromMinutes(1), CancellationToken.None);

            Assert.That(summary.Success, Is.False);
            Assert.That(summary.ErrorText, Does.Contain("Tests failed"));
            Assert.That(summary.Total, Is.EqualTo(2));
            Assert.That(summary.Passed, Is.EqualTo(1));
            Assert.That(summary.Failed, Is.EqualTo(1));
            Assert.That(summary.Output, Does.Contain("Runner: GoogleTest"));
            Assert.That(reportPath, Is.Not.Null);
            Assert.That(File.Exists(reportPath), Is.False, "the temporary JUnit report is deleted in a finally block");
        }

        [Test]
        public async Task RunAsync_NativeUnitTest_RunsVstestWithTheX86PlatformName()
        {
            string binary = _folder.CreateFile("MathTests.dll", "binary");
            string vsTest = _folder.CreateFile("vstest.console.exe", "fake");
            var runner = new FakeCppProcessRunner
            {
                Result = new CppProcessResult { ExitCode = 0, StdOut = "Total tests: 1\n     Passed: 1\n" }
            };
            var locator = new FakeCppToolchainLocator(vsTest);

            CppTestRunSummary summary = await CreateRunner(runner, CppTestFrameworkKind.VsTestNative, locator)
                .RunAsync(CreateTarget(binary, "DynamicLibrary", true, "Win32"), "Add", false, TimeSpan.FromMinutes(1), CancellationToken.None);

            Assert.That(locator.Calls, Is.EqualTo(1));
            Assert.That(runner.Runs, Has.Count.EqualTo(1));
            Assert.That(runner.Runs[0].ExecutablePath, Is.EqualTo(vsTest));
            Assert.That(runner.Runs[0].Arguments, Does.Contain("--Platform:x86"));
            Assert.That(runner.Runs[0].Arguments, Does.Contain("--TestCaseFilter:FullyQualifiedName~Add"));
            Assert.That(summary.Success, Is.True);
            Assert.That(summary.Total, Is.EqualTo(1));
        }

        [Test]
        public async Task RunAsync_RejectedFramework_ReportsTheErrorAndStartsNothing()
        {
            string binary = _folder.CreateFile("App.exe", "binary");
            var runner = new FakeCppProcessRunner();
            var detector = new FakeCppTestFrameworkDetector(
                CppTestFrameworkKind.Unknown, "Test framework was not recognized for 'Native\\App.vcxproj'; no executable was started.");

            CppTestRunSummary summary = await new CppTestRunner(new FakeCppToolchainLocator(), runner, detector)
                .RunAsync(CreateTarget(binary, "Application", false, "x64"), null, false, TimeSpan.FromMinutes(1), CancellationToken.None);

            Assert.That(summary.Success, Is.False);
            Assert.That(summary.ErrorText, Does.Contain("not recognized"));
            Assert.That(runner.Runs, Is.Empty);
        }

        [Test]
        public async Task RunAsync_MissingVstest_ReportsTheToolError()
        {
            string binary = _folder.CreateFile("MathTests.dll", "binary");
            var runner = new FakeCppProcessRunner();
            var locator = new FakeCppToolchainLocator(null, CppToolchainLocator.MissingVsTestError);

            CppTestRunSummary summary = await CreateRunner(runner, CppTestFrameworkKind.VsTestNative, locator)
                .RunAsync(CreateTarget(binary, "DynamicLibrary", true, "x64"), null, false, TimeSpan.FromMinutes(1), CancellationToken.None);

            Assert.That(summary.Success, Is.False);
            Assert.That(summary.ErrorText, Is.EqualTo(CppToolchainLocator.MissingVsTestError));
            Assert.That(runner.Runs, Is.Empty);
        }

        [Test]
        public async Task RunAsync_Timeout_IsReportedAsItsOwnError()
        {
            string binary = _folder.CreateFile("MathTests.exe", "binary");
            var runner = new FakeCppProcessRunner
            {
                Result = new CppProcessResult { ExitCode = -1, TimedOut = true }
            };

            CppTestRunSummary summary = await CreateRunner(runner, CppTestFrameworkKind.GoogleTest)
                .RunAsync(CreateTarget(binary, "Application", false, "x64", "Microsoft.googletest"), null, false, TimeSpan.FromSeconds(90), CancellationToken.None);

            Assert.That(summary.Success, Is.False);
            Assert.That(summary.ErrorText, Does.Contain("timed out after 90 s"));
        }

        [Test]
        public async Task RunAsync_SlowDetection_LeavesTheRunOnlyTheRestOfTheBudget()
        {
            string binary = _folder.CreateFile("MathTests.exe", "binary");
            var runner = new FakeCppProcessRunner();
            var detector = new FakeCppTestFrameworkDetector(CppTestFrameworkKind.GoogleTest) { Delay = TimeSpan.FromMilliseconds(200) };
            TimeSpan timeout = TimeSpan.FromSeconds(30);

            await new CppTestRunner(new FakeCppToolchainLocator(), runner, detector)
                .RunAsync(CreateTarget(binary, "Application", false, "x64", "Microsoft.googletest"), null, false, timeout, CancellationToken.None);

            Assert.That(detector.LastTimeout, Is.LessThanOrEqualTo(timeout));
            Assert.That(runner.Runs, Has.Count.EqualTo(1));
            Assert.That(runner.Runs[0].Timeout, Is.LessThan(timeout), "the time the detection took is taken from the run");
            Assert.That(runner.Runs[0].Timeout, Is.GreaterThan(TimeSpan.Zero));
        }

        [Test]
        public async Task RunAsync_SlowVstestSearch_LeavesTheRunOnlyTheRestOfTheBudget()
        {
            string binary = _folder.CreateFile("MathTests.dll", "binary");
            string vsTest = _folder.CreateFile("vstest.console.exe", "fake");
            var runner = new FakeCppProcessRunner { Result = new CppProcessResult { ExitCode = 0, StdOut = "Total tests: 1\n     Passed: 1\n" } };
            var locator = new FakeCppToolchainLocator(vsTest) { Delay = TimeSpan.FromMilliseconds(200) };
            TimeSpan timeout = TimeSpan.FromSeconds(30);

            await CreateRunner(runner, CppTestFrameworkKind.VsTestNative, locator)
                .RunAsync(CreateTarget(binary, "DynamicLibrary", true, "x64"), null, false, timeout, CancellationToken.None);

            Assert.That(locator.LastTimeout, Is.LessThanOrEqualTo(timeout));
            Assert.That(runner.Runs, Has.Count.EqualTo(1));
            Assert.That(runner.Runs[0].Timeout, Is.LessThan(locator.LastTimeout), "the time of the VSTest search is taken from the run");
        }

        [Test]
        public async Task RunAsync_BudgetSpentBeforeTheRun_TimesOutWithoutAProcess()
        {
            string binary = _folder.CreateFile("MathTests.exe", "binary");
            var runner = new FakeCppProcessRunner();
            var detector = new FakeCppTestFrameworkDetector(CppTestFrameworkKind.GoogleTest) { Delay = TimeSpan.FromMilliseconds(300) };

            CppTestRunSummary summary = await new CppTestRunner(new FakeCppToolchainLocator(), runner, detector)
                .RunAsync(CreateTarget(binary, "Application", false, "x64", "Microsoft.googletest"), null, false, TimeSpan.FromMilliseconds(100), CancellationToken.None);

            Assert.That(summary.Success, Is.False);
            Assert.That(summary.ErrorText, Does.Contain("timed out after 1 s"), "the message names the whole budget of the call");
            Assert.That(runner.Runs, Is.Empty);
        }

        [Test]
        public async Task RunAsync_DetectionErrorAfterTheBudgetRanOut_IsReportedAsATimeout()
        {
            string binary = _folder.CreateFile("MathTests.exe", "binary");
            var runner = new FakeCppProcessRunner();
            var detector = new FakeCppTestFrameworkDetector(CppTestFrameworkKind.Unknown, "Test framework was not recognized for 'Native\\MathTests.vcxproj'.")
            {
                Delay = TimeSpan.FromMilliseconds(300)
            };

            CppTestRunSummary summary = await new CppTestRunner(new FakeCppToolchainLocator(), runner, detector)
                .RunAsync(CreateTarget(binary, "Application", false, "x64", "Microsoft.googletest"), null, false, TimeSpan.FromMilliseconds(100), CancellationToken.None);

            Assert.That(summary.ErrorText, Does.Contain("timed out after 1 s"), "a probe cut short by the budget is a timeout, not an unknown framework");
            Assert.That(runner.Runs, Is.Empty);
        }

        [Test]
        public async Task RunAsync_VstestSearchErrorAfterTheBudgetRanOut_IsReportedAsATimeout()
        {
            string binary = _folder.CreateFile("MathTests.dll", "binary");
            var runner = new FakeCppProcessRunner();
            var locator = new FakeCppToolchainLocator(null, "The search for vstest.console.exe ran out of time before it finished.")
            {
                Delay = TimeSpan.FromMilliseconds(300)
            };

            CppTestRunSummary summary = await CreateRunner(runner, CppTestFrameworkKind.VsTestNative, locator)
                .RunAsync(CreateTarget(binary, "DynamicLibrary", true, "x64"), null, false, TimeSpan.FromMilliseconds(100), CancellationToken.None);

            Assert.That(summary.ErrorText, Does.Contain("timed out after 1 s"));
            Assert.That(runner.Runs, Is.Empty);
        }

        [Test]
        public void RunAsync_CancellationWithTheBudgetRanOut_ThrowsInsteadOfTimingOut()
        {
            string binary = _folder.CreateFile("MathTests.exe", "binary");
            var runner = new FakeCppProcessRunner();
            using (var cancellation = new CancellationTokenSource())
            {
                var detector = new FakeCppTestFrameworkDetector(CppTestFrameworkKind.GoogleTest)
                {
                    Delay = TimeSpan.FromMilliseconds(300),
                    AfterDelay = () => cancellation.Cancel()
                };

                Assert.CatchAsync<OperationCanceledException>(async () =>
                    await new CppTestRunner(new FakeCppToolchainLocator(), runner, detector)
                        .RunAsync(CreateTarget(binary, "Application", false, "x64", "Microsoft.googletest"), null, false, TimeSpan.FromMilliseconds(100), cancellation.Token));
                Assert.That(runner.Runs, Is.Empty);
            }
        }

        [Test]
        public async Task RunAsync_GoogleTestTermWithAHyphen_IsRejectedWithoutAProcess()
        {
            string binary = _folder.CreateFile("MathTests.exe", "binary");
            var runner = new FakeCppProcessRunner();

            CppTestRunSummary summary = await CreateRunner(runner, CppTestFrameworkKind.GoogleTest)
                .RunAsync(CreateTarget(binary, "Application", false, "x64", "Microsoft.googletest"), CppTestArgumentsBuilder.NormalizeFilter("-Foo"), false, TimeSpan.FromMinutes(1), CancellationToken.None);

            Assert.That(summary.Success, Is.False);
            Assert.That(summary.ErrorText, Does.Contain("negative patterns"));
            Assert.That(runner.Runs, Is.Empty, "'*-Foo*' would run almost every GoogleTest test");
        }

        [Test]
        public async Task RunAsync_FilterThatMatchesNothing_ReportsZeroTests()
        {
            string binary = _folder.CreateFile("MathTests.exe", "binary");
            var runner = new FakeCppProcessRunner
            {
                Responder = run =>
                {
                    string reportPath = FindReportPath(run);
                    if (reportPath != null)
                        File.WriteAllText(reportPath, "<?xml version=\"1.0\"?><testsuites />");

                    return new CppProcessResult { ExitCode = 0, StdOut = string.Empty };
                }
            };

            CppTestRunSummary summary = await CreateRunner(runner, CppTestFrameworkKind.GoogleTest)
                .RunAsync(CreateTarget(binary, "Application", false, "x64", "Microsoft.googletest"), "Add", false, TimeSpan.FromMinutes(1), CancellationToken.None);

            Assert.That(summary.Success, Is.False);
            Assert.That(summary.Total, Is.EqualTo(0));
            Assert.That(summary.ErrorText, Is.EqualTo("0 tests matched filter 'Add'."));
        }

        [Test]
        public async Task RunAsync_WithoutAFilter_ReportsThatNoTestsWereFound()
        {
            string binary = _folder.CreateFile("MathTests.exe", "binary");
            var runner = new FakeCppProcessRunner
            {
                Responder = run =>
                {
                    string reportPath = FindReportPath(run);
                    if (reportPath != null)
                        File.WriteAllText(reportPath, "<?xml version=\"1.0\"?><testsuites />");

                    return new CppProcessResult { ExitCode = 0, StdOut = string.Empty };
                }
            };

            CppTestRunSummary summary = await CreateRunner(runner, CppTestFrameworkKind.GoogleTest)
                .RunAsync(CreateTarget(binary, "Application", false, "x64", "Microsoft.googletest"), null, false, TimeSpan.FromMinutes(1), CancellationToken.None);

            Assert.That(summary.ErrorText, Is.EqualTo("No tests were found in 'Native\\MathTests.vcxproj'."));
        }

        [Test]
        public async Task RunAsync_IncludeFullOutput_LabelsTheReportAsXml()
        {
            string binary = _folder.CreateFile("MathTests.exe", "binary");
            var runner = new FakeCppProcessRunner
            {
                Responder = run =>
                {
                    string reportPath = FindReportPath(run);
                    if (reportPath != null)
                        File.WriteAllText(reportPath, GoogleTestReport);

                    return new CppProcessResult { ExitCode = 0, StdOut = string.Empty };
                }
            };

            CppTestRunSummary summary = await CreateRunner(runner, CppTestFrameworkKind.GoogleTest)
                .RunAsync(CreateTarget(binary, "Application", false, "x64", "Microsoft.googletest"), "Add", true, TimeSpan.FromMinutes(1), CancellationToken.None);

            Assert.That(summary.Output, Does.Contain("TEST REPORT (from the JUnit XML written by the test binary)"));
            Assert.That(summary.Output, Does.Contain("FAILED  MathTests.Sub"));
        }

        [Test]
        public async Task RunAsync_IncludeFullOutput_KeepsTheConsoleTextAfterTheXmlReport()
        {
            string binary = _folder.CreateFile("MathTests.exe", "binary");
            var runner = new FakeCppProcessRunner
            {
                Responder = run =>
                {
                    string reportPath = FindReportPath(run);
                    if (reportPath != null)
                        File.WriteAllText(reportPath, GoogleTestReport);

                    return new CppProcessResult { ExitCode = 0, StdOut = "[==========] Running 2 tests.\nCONSOLE DIAGNOSTIC" };
                }
            };

            CppTestRunSummary summary = await CreateRunner(runner, CppTestFrameworkKind.GoogleTest)
                .RunAsync(CreateTarget(binary, "Application", false, "x64", "Microsoft.googletest"), "Add", true, TimeSpan.FromMinutes(1), CancellationToken.None);

            Assert.That(summary.Output, Does.Contain("TEST REPORT (from the JUnit XML written by the test binary)"));
            Assert.That(summary.Output, Does.Contain("CONSOLE OUTPUT"));
            Assert.That(summary.Output, Does.Contain("CONSOLE DIAGNOSTIC"),
                "the console text is not dropped when the report comes from the JUnit file");
        }

        [Test]
        public async Task RunAsync_MoreTestsThanTheDetailLimit_ReturnsTheSummaryWithANote()
        {
            string binary = _folder.CreateFile("MathTests.exe", "binary");
            var runner = new FakeCppProcessRunner
            {
                Responder = run =>
                {
                    string reportPath = FindReportPath(run);
                    if (reportPath != null)
                        File.WriteAllText(reportPath, BuildReport(TestOutputBudgets.FullOutputMaxTests + 1));

                    return new CppProcessResult { ExitCode = 0, StdOut = string.Empty };
                }
            };

            CppTestRunSummary summary = await CreateRunner(runner, CppTestFrameworkKind.GoogleTest)
                .RunAsync(CreateTarget(binary, "Application", false, "x64", "Microsoft.googletest"), "Add", true, TimeSpan.FromMinutes(1), CancellationToken.None);

            Assert.That(summary.Total, Is.EqualTo(TestOutputBudgets.FullOutputMaxTests + 1));
            Assert.That(summary.Output, Does.Contain("include_full_output was ignored"));
            Assert.That(summary.Output, Does.Not.Contain("TEST REPORT (from the JUnit XML"));
        }

        [Test]
        public void RunAsync_Cancellation_Throws()
        {
            string binary = _folder.CreateFile("MathTests.exe", "binary");
            var runner = new FakeCppProcessRunner();

            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                Assert.CatchAsync<OperationCanceledException>(async () =>
                    await CreateRunner(runner, CppTestFrameworkKind.GoogleTest)
                        .RunAsync(CreateTarget(binary, "Application", false, "x64", "Microsoft.googletest"), null, false, TimeSpan.FromMinutes(1), cancellation.Token));
            }
        }

        private static CppTestRunner CreateRunner(FakeCppProcessRunner runner, CppTestFrameworkKind kind, FakeCppToolchainLocator locator = null)
        {
            return new CppTestRunner(locator ?? new FakeCppToolchainLocator(), runner, new FakeCppTestFrameworkDetector(kind));
        }

        private CppTestTarget CreateTarget(string binary, string configurationType, bool nativeUnitTest, string platform, params string[] hints)
        {
            string extension = string.Equals(configurationType, "DynamicLibrary", StringComparison.OrdinalIgnoreCase) ? ".dll" : ".exe";
            var metadata = new VcxprojMetadata(
                "Debug", platform, "MathTests", configurationType, null, "MathTests", extension, nativeUnitTest, hints.ToList());

            return new CppTestTarget(
                _folder.CreateFile("MathTests.vcxproj", "<Project />"),
                @"Native\MathTests.vcxproj",
                _folder.Path,
                "Debug",
                platform,
                metadata,
                binary);
        }

        private static string FindReportPath(FakeCppRun run)
        {
            const string Prefix = "--gtest_output=xml:";
            foreach (string argument in run.Arguments)
            {
                if (argument.StartsWith(Prefix, StringComparison.Ordinal))
                    return argument.Substring(Prefix.Length);
            }

            return null;
        }

        private static string BuildReport(int tests)
        {
            var sb = new StringBuilder("<?xml version=\"1.0\"?><testsuites><testsuite name=\"S\">");
            for (int i = 0; i < tests; i++)
                sb.Append("<testcase classname=\"MathTests\" name=\"Case").Append(i).Append("\" />");

            return sb.Append("</testsuite></testsuites>").ToString();
        }

        private const string GoogleTestReport =
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
            "<testsuites tests=\"2\" failures=\"1\">\n" +
            "  <testsuite name=\"MathTests\" tests=\"2\" failures=\"1\">\n" +
            "    <testcase name=\"Add\" classname=\"MathTests\" status=\"run\" result=\"completed\" time=\"0.001\" />\n" +
            "    <testcase name=\"Sub\" classname=\"MathTests\" status=\"run\" result=\"completed\" time=\"0.001\">\n" +
            "      <failure message=\"math_test.cpp:9: Failure\" type=\"\">Expected equality</failure>\n" +
            "    </testcase>\n" +
            "  </testsuite>\n" +
            "</testsuites>";
    }
}
