using LMLocal.Infrastructure.VisualStudio;
using System;
using System.Text;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Tests.Unit.Internal.TestHelpers;
using Moq;
using Newtonsoft.Json;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    [TestFixture]
    public class RunTestsSummaryTests
    {
        private static DotnetProcessResult Result(int exitCode, string stdout, bool timedOut = false, bool outputTruncated = false, string stderr = "")
        {
            return new DotnetProcessResult
            {
                ExitCode = exitCode,
                StdOut = stdout,
                StdErr = stderr,
                TimedOut = timedOut,
                OutputTruncated = outputTruncated
            };
        }

        [TestCase(@"C:\s\App.Tests.csproj", true)]
        [TestCase(@"C:\s\App.Tests.vbproj", true)]
        [TestCase(@"C:\s\App.Tests.fsproj", true)]
        [TestCase(@"C:\s\App.Tests.FSPROJ", true)]
        [TestCase(@"C:\s\App.vcxproj", false)]
        [TestCase(@"C:\s\App.Tests.dll", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void IsSupportedProjectFile_AcceptsDotNetProjectsOnly(string path, bool expected)
        {
            Assert.That(RunTests.IsSupportedProjectFile(path), Is.EqualTo(expected));
        }

        [Test]
        public void Summarize_TimedOut_ReportsAppliedTimeout()
        {
            var summary = RunTests.Summarize(Result(-1, string.Empty, timedOut: true), false, TimeSpan.FromSeconds(900));

            Assert.That(summary.Success, Is.False);
            Assert.That(summary.ErrorText, Is.EqualTo("Test execution timed out after 900 s."));
            Assert.That(summary.Output, Is.EqualTo("Test execution timed out after 900 s."));
            Assert.That(summary.Total, Is.EqualTo(0));
        }

        [Test]
        public void Summarize_TimedOut_DefaultBudget_ReportsTenMinutes()
        {
            var summary = RunTests.Summarize(Result(-1, string.Empty, timedOut: true), false, TimeSpan.FromMinutes(10));

            Assert.That(summary.ErrorText, Is.EqualTo("Test execution timed out after 600 s."));
        }

        [Test]
        public void Summarize_SuccessfulRun_ReportsStatistics()
        {
            var output = "Passed!  - Failed:     0, Passed:     3, Skipped:     0, Total:     3";

            var summary = RunTests.Summarize(Result(0, output), false, TimeSpan.FromSeconds(600));

            Assert.That(summary.Success, Is.True);
            Assert.That(summary.Total, Is.EqualTo(3));
            Assert.That(summary.Passed, Is.EqualTo(3));
            Assert.That(summary.ErrorText, Is.Null);
            Assert.That(summary.Output, Does.Contain("All 3 tests passed"));
        }

        [Test]
        public void Summarize_FailedRun_KeepsFailureDetailsAndNoExplicitError()
        {
            var output = "Failed!  - Failed:     1, Passed:     2, Skipped:     0, Total:     3\n  [FAIL] MyTests.ShouldWork";

            var summary = RunTests.Summarize(Result(1, output), false, TimeSpan.FromSeconds(600));

            Assert.That(summary.Success, Is.False);
            Assert.That(summary.Failed, Is.EqualTo(1));
            // No explicit error text: the caller derives "Tests failed. Passed: ..." and the details stay in the output.
            Assert.That(summary.ErrorText, Is.Null);
            Assert.That(summary.Output, Does.Contain("[FAIL]"));
        }

        /// <summary>
        /// Reproduces the full E2E run of 2026-11-18: a passed test with "Failed" in its name came first, the old parser
        /// took it for a failure, swallowed the following "Passed" lines and the 6000-char cap cut off the real failure.
        /// </summary>
        [Test]
        public void Summarize_ManyPassedLinesAroundOneFailure_ReportsTheFailedTestAndItsMessage()
        {
            var sb = new StringBuilder();
            sb.Append("  Passed CopyAnswer_Collapsible_SurvivesIdleTransitionAfterFailedSummarize [2 s]\r\n");
            for (int i = 0; i < 200; i++)
                sb.Append("  Passed Ui.Passing_Test_Number_").Append(i).Append(" [1 s]\r\n");
            sb.Append("  Failed Ui.RealFailure_Test [3 s]\r\n");
            sb.Append("  Error Message:\r\n");
            sb.Append("   Locator expected to have class 'active'\r\n");
            sb.Append("  Stack Trace:\r\n");
            sb.Append("     at Ui.RealFailure_Test() in C:\\src\\ChatTests.cs:line 180\r\n");
            for (int i = 200; i < 360; i++)
                sb.Append("  Passed Ui.Passing_Test_Number_").Append(i).Append(" [1 s]\r\n");
            sb.Append("\r\nTest Run Failed.\r\nTotal tests: 361\r\n     Passed: 360\r\n     Failed: 1\r\n");

            var summary = RunTests.Summarize(Result(1, sb.ToString()), false, TimeSpan.FromSeconds(600));

            Assert.That(summary.Success, Is.False);
            Assert.That(summary.Failed, Is.EqualTo(1));
            Assert.That(summary.Output, Does.Contain("Failed Ui.RealFailure_Test"));
            Assert.That(summary.Output, Does.Contain("Locator expected to have class 'active'"));
            Assert.That(summary.Output, Does.Not.Contain("Passing_Test_Number_"));
            Assert.That(summary.Output, Does.Not.Contain("AfterFailedSummarize"));
            Assert.That(summary.Output, Does.Not.Contain("[output truncated"));
        }

        [Test]
        public void Summarize_FullOutputRequested_ReturnsFullLog()
        {
            var output = "Passed!  - Failed:     0, Passed:     1, Skipped:     0, Total:     1";

            var summary = RunTests.Summarize(Result(0, output), true, TimeSpan.FromSeconds(600));

            Assert.That(summary.Output, Does.Contain("===== STDOUT ====="));
        }

        [Test]
        public void Summarize_FullOutputRequested_HundredTests_ReturnsTheCompleteLog()
        {
            var output = PassedResults(100) + "Passed!  - Failed: 0, Passed: 100, Skipped: 0, Total: 100";

            var summary = RunTests.Summarize(Result(0, output), true, TimeSpan.FromSeconds(600));

            Assert.That(summary.Success, Is.True);
            Assert.That(summary.Total, Is.EqualTo(100));
            Assert.That(summary.Output, Does.Contain("===== STDOUT ====="));
            Assert.That(summary.Output, Does.Contain("Ns.Test99"));
            Assert.That(summary.Output, Does.Not.Contain("[NOTE]"));
        }

        [Test]
        public void Summarize_FullOutputRequested_HundredAndOneTests_ReturnsTheSummaryWithANote()
        {
            var output = PassedResults(101) + "Passed!  - Failed: 0, Passed: 101, Skipped: 0, Total: 101";

            var summary = RunTests.Summarize(Result(0, output), true, TimeSpan.FromSeconds(600));

            Assert.That(summary.Success, Is.True);
            Assert.That(summary.Total, Is.EqualTo(101));
            Assert.That(summary.Output, Does.StartWith("[NOTE] include_full_output was ignored because 101 tests ran (limit: 100); summary returned."));
            Assert.That(summary.Output, Does.Contain("All 101 tests passed."));
            Assert.That(summary.Output, Does.Not.Contain("===== STDOUT ====="));
            Assert.That(summary.Output, Does.Not.Contain("Ns.Test0"));
        }

        [Test]
        public void Summarize_FullOutputRequested_XUnitMarkersBesideVsTestLines_CountEachTestOnce()
        {
            var sb = new StringBuilder();
            for (int i = 0; i < 30; i++)
            {
                sb.Append("    Ns.Broken").Append(i).Append(" [FAIL]\r\n");
                sb.Append("  Failed Ns.Broken").Append(i).Append(" [3 ms]\r\n");
                sb.Append("  Error Message:\r\n");
                sb.Append("   assertion ").Append(i).Append(" failed\r\n");
            }
            sb.Append("Failed!  - Failed: 30, Passed: 0, Skipped: 0, Total: 30");

            var summary = RunTests.Summarize(Result(1, sb.ToString()), true, TimeSpan.FromSeconds(600));

            Assert.That(summary.Total, Is.EqualTo(30));
            Assert.That(summary.Output, Does.Contain("===== STDOUT ====="));
            Assert.That(summary.Output, Does.Not.Contain("Full output was limited"));
        }

        [Test]
        public void Summarize_FullOutputRequested_SmallerBudgetForPrependedNotes_LimitsALogThatFitsTheDefault()
        {
            string resultLine = "  Passed Ns.Chatty [1 ms]" + Environment.NewLine;
            string stdout = resultLine + new string('x', 19700);

            var withDefault = RunTests.Summarize(Result(0, stdout), true, TimeSpan.FromSeconds(600));
            var withNoteRoom = RunTests.Summarize(Result(0, stdout), true, TimeSpan.FromSeconds(600), 19500);

            Assert.That(withDefault.Output, Does.Contain("===== STDOUT ====="));
            Assert.That(withNoteRoom.Output.Length, Is.LessThanOrEqualTo(19500));
            Assert.That(withNoteRoom.Output, Does.Not.Contain("===== STDOUT ====="));
            Assert.That(withNoteRoom.Output, Does.Contain("Full output was limited to 20000 characters"));
        }

        [Test]
        public void Summarize_FullOutputRequested_ThousandsOfPassedTests_ReturnsTheSummary()
        {
            var output = PassedResults(5449) + "Passed!  - Failed: 0, Passed: 5449, Skipped: 0, Total: 5449";

            var summary = RunTests.Summarize(Result(0, output), true, TimeSpan.FromSeconds(600));

            Assert.That(summary.Success, Is.True);
            Assert.That(summary.Total, Is.EqualTo(5449));
            Assert.That(summary.Output.Length, Is.LessThan(1000));
            Assert.That(summary.Output, Does.Contain("5449 tests ran (limit: 100); summary returned."));
            Assert.That(summary.Output, Does.Contain("All 5449 tests passed."));
        }

        [Test]
        public void Summarize_FullOutputRequested_FailureAfterThousandsOfPasses_IsInTheSummary()
        {
            var sb = new StringBuilder();
            sb.Append(PassedResults(4000));
            sb.Append(LateFailureBlock());
            sb.Append(PassedResults(1448, 4000));
            sb.Append("Failed!  - Failed: 1, Passed: 5448, Skipped: 0, Total: 5449");

            var summary = RunTests.Summarize(Result(1, sb.ToString()), true, TimeSpan.FromSeconds(600));

            Assert.That(summary.Success, Is.False);
            Assert.That(summary.Total, Is.EqualTo(5449));
            Assert.That(summary.Failed, Is.EqualTo(1));
            Assert.That(summary.Output, Does.Contain("5449 tests ran (limit: 100); summary returned."));
            Assert.That(summary.Output, Does.Contain("Failed Ns.LateFailure"));
            Assert.That(summary.Output, Does.Contain("Expected 'active' but was 'idle'"));
            Assert.That(summary.Output, Does.Not.Contain("Passed Ns.Test0"));
        }

        [Test]
        public void Summarize_FullOutputRequested_LateFailureWithAHugeTraceInASmallRun_IsShownFirst()
        {
            var sb = new StringBuilder();
            sb.Append(PassedResults(90));
            sb.Append(LateFailureBlock());
            sb.Append(PassedResults(9, 90));
            sb.Append("Failed!  - Failed: 1, Passed: 99, Skipped: 0, Total: 100");

            var summary = RunTests.Summarize(Result(1, sb.ToString()), true, TimeSpan.FromSeconds(600));

            Assert.That(summary.Success, Is.False);
            Assert.That(summary.Total, Is.EqualTo(100));
            Assert.That(summary.Output.Length, Is.LessThanOrEqualTo(20000));
            Assert.That(summary.Output, Does.Contain("Full output was limited to 20000 characters"));
            Assert.That(summary.Output, Does.Contain("Expected 'active' but was 'idle'"));
            Assert.That(summary.Output.IndexOf("Failed Ns.LateFailure", StringComparison.Ordinal),
                Is.LessThan(summary.Output.IndexOf("Passed Ns.Test0", StringComparison.Ordinal)));
        }

        [Test]
        public void Summarize_FullOutputRequested_HundredFailures_FirstOnesKeepTheirTracesAndEveryNameIsShown()
        {
            var output = FailedResults(100, 200) + "Failed!  - Failed: 100, Passed: 0, Skipped: 0, Total: 100";

            var summary = RunTests.Summarize(Result(1, output), true, TimeSpan.FromSeconds(600));

            Assert.That(summary.Success, Is.False);
            Assert.That(summary.Total, Is.EqualTo(100));
            Assert.That(summary.Failed, Is.EqualTo(100));
            Assert.That(summary.Output.Length, Is.LessThanOrEqualTo(20000));
            Assert.That(summary.Output, Does.Contain("Total: 100, Passed: 0, Failed: 100, Skipped: 0"));
            Assert.That(summary.Output, Does.Contain("Full output was limited to 20000 characters"));
            Assert.That(summary.Output, Does.Contain("assertion 0 failed"));
            Assert.That(summary.Output, Does.Contain("Ns.Broken0.Frame5()"));
            Assert.That(summary.Output, Does.Not.Contain("assertion 99 failed"));
            for (int i = 0; i < 100; i++)
                Assert.That(summary.Output, Does.Contain("Failed Ns.Broken" + i + " [12 ms]"));
        }

        [Test]
        public void Summarize_FullOutputRequested_LimitedLogWithAResult_KeepsTheTestHostCrashFromStderr()
        {
            var sb = new StringBuilder();
            sb.Append("  Passed Ns.Only [1 ms]\r\n");
            for (int i = 0; i < 1000; i++)
                sb.Append("      chatty log line ").Append(i).Append(new string('x', 40)).Append("\r\n");
            string stderr = "The active test run was aborted. Reason: Test host process crashed : Stack overflow.\r\nTest Run Aborted.";

            var summary = RunTests.Summarize(Result(1, sb.ToString(), stderr: stderr), true, TimeSpan.FromSeconds(600));

            Assert.That(summary.Success, Is.False);
            Assert.That(summary.Output.Length, Is.LessThanOrEqualTo(20000));
            Assert.That(summary.Output, Does.Contain("Passed Ns.Only"));
            Assert.That(summary.Output, Does.Contain("===== STDERR ====="));
            Assert.That(summary.Output, Does.Contain("Test host process crashed : Stack overflow."));
        }

        [Test]
        public void Summarize_FullOutputRequested_LongStderr_KeepsItsEndWithinTheBudget()
        {
            var sb = new StringBuilder();
            sb.Append("  Passed Ns.Only [1 ms]\r\n");
            for (int i = 0; i < 1000; i++)
                sb.Append("      chatty log line ").Append(i).Append(new string('x', 40)).Append("\r\n");
            var stderr = new StringBuilder();
            for (int i = 0; i < 500; i++)
                stderr.Append("warning line ").Append(i).Append("\r\n");
            stderr.Append("Test host process crashed");

            var summary = RunTests.Summarize(Result(1, sb.ToString(), stderr: stderr.ToString()), true, TimeSpan.FromSeconds(600));

            Assert.That(summary.Output.Length, Is.LessThanOrEqualTo(20000));
            Assert.That(summary.Output, Does.Contain("[stderr shortened to its last"));
            Assert.That(summary.Output, Does.Contain("Test host process crashed"));
            Assert.That(summary.Output, Does.Not.Contain("warning line 0\r"));
        }

        [Test]
        public void Summarize_OutputTruncatedWithoutStatistics_ReportsTheLostStatisticsInsteadOfNoTests()
        {
            var output = "  Failed Ns.Broken [3 ms]\r\n  Error Message:\r\n   boom\r\n[output truncated: 5000000 chars skipped]\r\n";

            var summary = RunTests.Summarize(Result(1, output, outputTruncated: true), false, TimeSpan.FromSeconds(600));

            Assert.That(summary.Success, Is.False);
            Assert.That(summary.Total, Is.EqualTo(0));
            Assert.That(summary.ErrorText, Does.Contain("statistics were not found"));
            Assert.That(summary.Output, Does.Contain("Failed Ns.Broken"));
            Assert.That(summary.Output, Does.Not.Contain("[WARNING] No tests were executed"));
        }

        [Test]
        public void Summarize_NoStatisticsWithoutTruncation_KeepsTheNoTestsWarning()
        {
            var summary = RunTests.Summarize(Result(1, "Build FAILED."), false, TimeSpan.FromSeconds(600));

            Assert.That(summary.ErrorText, Is.Null);
            Assert.That(summary.Output, Does.Contain("[WARNING] No tests were executed"));
        }

        [Test]
        public void Summarize_FullOutputRequested_OneTestWithHugeOutput_IsCappedWithANote()
        {
            var sb = new StringBuilder();
            sb.Append("  Passed Ns.Chatty [1 ms]\r\n");
            for (int i = 0; i < 4000; i++)
                sb.Append("      chatty log line ").Append(i).Append(new string('x', 40)).Append("\r\n");
            sb.Append("Passed!  - Failed: 0, Passed: 1, Skipped: 0, Total: 1");

            var summary = RunTests.Summarize(Result(0, sb.ToString()), true, TimeSpan.FromSeconds(600));

            Assert.That(summary.Success, Is.True);
            Assert.That(summary.Total, Is.EqualTo(1));
            Assert.That(summary.Output.Length, Is.LessThanOrEqualTo(20000));
            Assert.That(summary.Output, Does.Contain("Ns.Chatty"));
            Assert.That(summary.Output, Does.Contain("Full output was limited to 20000 characters"));
        }

        [Test]
        public void Summarize_FullOutputRequested_LogExactlyAtTheCharacterLimit_IsKeptAndOneCharMoreIsLimited()
        {
            string resultLine = "  Passed Ns.Chatty [1 ms]" + Environment.NewLine;
            int fixedChars = ("===== STDOUT =====" + Environment.NewLine).Length +
                             ("===== Exit code: 0 =====" + Environment.NewLine).Length +
                             Environment.NewLine.Length;
            string stdoutAtLimit = resultLine + new string('x', 20000 - fixedChars - resultLine.Length);

            var atLimit = RunTests.Summarize(Result(0, stdoutAtLimit), true, TimeSpan.FromSeconds(600));
            var overLimit = RunTests.Summarize(Result(0, stdoutAtLimit + "x"), true, TimeSpan.FromSeconds(600));

            Assert.That(atLimit.Output.Length, Is.EqualTo(20000));
            Assert.That(atLimit.Output, Does.Contain("===== STDOUT ====="));
            Assert.That(overLimit.Output.Length, Is.LessThanOrEqualTo(20000));
            Assert.That(overLimit.Output, Does.Not.Contain("===== STDOUT ====="));
            Assert.That(overLimit.Output, Does.Contain("Full output was limited to 20000 characters"));
        }

        [Test]
        public void Summarize_FullOutputRequested_NoStatistics_KeepsTheDiagnosticsAndIsNotSuccess()
        {
            var sb = new StringBuilder();
            sb.Append("System.InvalidOperationException: No test adapter found for 'App.Tests.dll'.\r\n");
            for (int i = 0; i < 2000; i++)
                sb.Append("   at Vstest.Frame").Append(i).Append("()\r\n");

            var summary = RunTests.Summarize(Result(-1, sb.ToString()), true, TimeSpan.FromSeconds(600));

            Assert.That(summary.Success, Is.False);
            Assert.That(summary.Total, Is.EqualTo(0));
            Assert.That(summary.Output.Length, Is.LessThanOrEqualTo(20000));
            Assert.That(summary.Output, Does.Contain("Test statistics were not recognized"));
            Assert.That(summary.Output, Does.Contain("InvalidOperationException"));
            Assert.That(summary.Output, Does.Not.Contain("[WARNING] No tests were executed"));
        }

        private static string PassedResults(int count, int from = 0)
        {
            var sb = new StringBuilder();
            for (int i = from; i < from + count; i++)
                sb.Append("  Passed Ns.Test").Append(i).Append(" [1 ms]\r\n");
            return sb.ToString();
        }

        private static string LateFailureBlock()
        {
            var sb = new StringBuilder();
            sb.Append("  Failed Ns.LateFailure [3 s]\r\n");
            sb.Append("  Error Message:\r\n");
            sb.Append("   Expected 'active' but was 'idle'\r\n");
            sb.Append("  Stack Trace:\r\n");
            for (int i = 0; i < 500; i++)
                sb.Append("     at Ns.LateFailure.Frame").Append(i).Append("() in C:\\src\\ChatTests.cs:line ").Append(i).Append("\r\n");
            return sb.ToString();
        }

        private static string FailedResults(int count, int stackLines)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < count; i++)
            {
                sb.Append("  Failed Ns.Broken").Append(i).Append(" [12 ms]\r\n");
                sb.Append("  Error Message:\r\n");
                sb.Append("   assertion ").Append(i).Append(" failed\r\n");
                sb.Append("  Stack Trace:\r\n");
                for (int j = 0; j < stackLines; j++)
                    sb.Append("     at Ns.Broken").Append(i).Append(".Frame").Append(j).Append("() in C:\\src\\File.cs:line ").Append(j).Append("\r\n");
            }
            return sb.ToString();
        }

        private static RunTests CreateTool()
            => new RunTests(Mock.Of<IVsDependencies>(), TestWorkspaceContext.ForSolution(@"C:\sol"), Mock.Of<IPathResolver>(), Mock.Of<IFileSystem>());

        [Test]
        public void CompletionMessage_FilteredRun_NamesTheFilter()
        {
            // A filtered total (92) was once reported as if it were the whole project (3446).
            var resp = new RunProjectTestsResponse { Success = true, TotalTests = 92, PassedTests = 92, Filter = "PromptTextTests ChatLogSerializerTests" };

            Assert.That(CreateTool().GetCompletionMessage(resp),
                Is.EqualTo("Tests passed. Total: 92, Passed: 92 (filter: 'PromptTextTests ChatLogSerializerTests')"));
        }

        [Test]
        public void CompletionMessage_UnfilteredRun_HasNoFilterNote()
        {
            var resp = new RunProjectTestsResponse { Success = true, TotalTests = 3, PassedTests = 3 };

            Assert.That(CreateTool().GetCompletionMessage(resp), Is.EqualTo("Tests passed. Total: 3, Passed: 3"));
        }

        [Test]
        public void Response_FilterIsSerializedOnlyWhenSet()
        {
            string filtered = JsonConvert.SerializeObject(new RunProjectTestsResponse { Filter = "A B" });
            string unfiltered = JsonConvert.SerializeObject(new RunProjectTestsResponse());

            Assert.That(filtered, Does.Contain("\"filter\":\"A B\""));
            Assert.That(unfiltered, Does.Not.Contain("\"filter\""));
        }
    }
}
