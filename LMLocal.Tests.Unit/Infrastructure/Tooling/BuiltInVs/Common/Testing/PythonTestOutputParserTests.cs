using System;
using System.IO;
using System.Text;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing;
using LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Python;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Testing
{
    /// <summary>
    /// The statistics the model sees must be the runner's, not a guess: the JUnit report of pytest first, its console
    /// summary as the fallback, and the FAIL/ERROR blocks of unittest.
    /// </summary>
    [TestFixture]
    public class PythonTestOutputParserTests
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
        public void ParseJunitXml_CountsEveryOutcome()
        {
            string path = WriteReport(@"<?xml version=""1.0"" encoding=""utf-8""?>
<testsuites>
  <testsuite name=""passed"">
    <testcase classname=""test_app.TestX"" name=""test_ok"" />
    <testcase classname=""test_app.TestX"" name=""test_bad""><failure message=""AssertionError: 1 != 2"">trace</failure></testcase>
    <testcase classname=""test_app.TestX"" name=""test_error""><error message=""ValueError: boom"">trace</error></testcase>
    <testcase classname=""test_app.TestX"" name=""test_skip""><skipped message=""no reason"" /></testcase>
  </testsuite>
</testsuites>");

            PythonTestStatistics statistics = PythonTestOutputParser.ParseJunitXml(path);

            Assert.Multiple(() =>
            {
                Assert.That(statistics.HasStatistics, Is.True);
                Assert.That(statistics.Total, Is.EqualTo(4));
                Assert.That(statistics.Passed, Is.EqualTo(1));
                Assert.That(statistics.Failed, Is.EqualTo(2));
                Assert.That(statistics.Skipped, Is.EqualTo(1));
            });
            Assert.That(statistics.FailureDetails, Does.Contain("test_app.TestX::test_bad"));
            Assert.That(statistics.FailureDetails, Does.Contain("AssertionError: 1 != 2"));
        }

        [Test]
        public void ParseJunitXml_ReportWithADoctype_IsNotLoaded()
        {
            string path = WriteReport("<?xml version=\"1.0\"?><!DOCTYPE testsuite [<!ENTITY x SYSTEM \"file:///c:/windows/win.ini\">]><testsuite><testcase name=\"a\" /></testsuite>");

            PythonTestStatistics statistics = PythonTestOutputParser.ParseJunitXml(path);

            Assert.That(statistics.HasStatistics, Is.False);
            Assert.That(statistics.Total, Is.Zero);
        }

        [Test]
        public void ParseJunitXml_MissingFile_IsEmpty()
        {
            Assert.That(PythonTestOutputParser.ParseJunitXml(Path.Combine(_folder.Path, "missing.xml")).HasStatistics, Is.False);
        }

        [Test]
        public void ParsePytest_ConsoleSummary_IsRead()
        {
            string output = "tests/test_app.py::test_one PASSED\n"
                + "tests/test_app.py::test_two FAILED\n"
                + "tests/test_app.py::test_three SKIPPED\n"
                + "FAILED tests/test_app.py::test_two - AssertionError: 1 != 2\n"
                + "1 failed, 1 passed, 1 skipped in 0.12s\n";

            PythonTestStatistics statistics = PythonTestOutputParser.ParsePytest(output, 1);

            Assert.Multiple(() =>
            {
                Assert.That(statistics.HasStatistics, Is.True);
                Assert.That(statistics.Total, Is.EqualTo(3));
                Assert.That(statistics.Passed, Is.EqualTo(1));
                Assert.That(statistics.Failed, Is.EqualTo(1));
                Assert.That(statistics.Skipped, Is.EqualTo(1));
            });
            Assert.That(statistics.FailureDetails, Does.Contain("FAILED tests/test_app.py::test_two"));
        }

        [Test]
        public void ParsePytest_CollectionError_IsReported()
        {
            string output = "ImportError while importing test module 'tests/test_app.py'.\n"
                + "==================================== ERRORS ====================================\n"
                + "ERROR collecting tests/test_app.py\n";

            PythonTestStatistics statistics = PythonTestOutputParser.ParsePytest(output, 2);

            Assert.That(statistics.CollectionError, Does.Contain("ERROR collecting tests/test_app.py"));
        }

        [Test]
        public void ParseJunitXml_CollectionFailure_PreservesBodyAndSetsCollectionError()
        {
            string path = WriteReport(@"<?xml version=""1.0"" encoding=""utf-8""?>
<testsuites>
  <testsuite name=""pytest"" errors=""1"" tests=""1"">
    <testcase classname="""" name=""tests.test_broken"">
      <error message=""collection failure"">ImportError while importing test module 'tests/test_broken.py'.
ModuleNotFoundError: No module named 'missing_pkg'</error>
    </testcase>
  </testsuite>
</testsuites>");

            PythonTestStatistics statistics = PythonTestOutputParser.ParseJunitXml(path);

            Assert.Multiple(() =>
            {
                Assert.That(statistics.CollectionError, Does.Contain("No module named 'missing_pkg'"));
                Assert.That(statistics.FailureDetails, Does.Contain("No module named 'missing_pkg'"));
                Assert.That(statistics.Failed, Is.EqualTo(1));
            });
        }

        [Test]
        public void ParsePytest_RealUnderscoreCollectionHeaderAndSingularSummary_AreRecognized()
        {
            string withHeader = "==================================== ERRORS ====================================\n"
                + "______________________ ERROR collecting tests/test_app.py ______________________\n"
                + "ImportError while importing test module 'tests/test_app.py'.\n"
                + "ModuleNotFoundError: No module named 'nope'\n"
                + "=========================== short test summary info ============================\n"
                + "Interrupted: 1 error during collection\n";

            PythonTestStatistics headerStats = PythonTestOutputParser.ParsePytest(withHeader, 2);
            Assert.That(headerStats.CollectionError, Does.Contain("ERROR collecting tests/test_app.py"));
            Assert.That(headerStats.CollectionError, Does.Contain("No module named 'nope'"));

            PythonTestStatistics singularOnly = PythonTestOutputParser.ParsePytest("Interrupted: 1 error during collection\n", 2);
            Assert.That(singularOnly.CollectionError, Does.Contain("collection"));
        }

        [Test]
        public void ParsePytest_NoStatistics_KeepsEverythingZero()
        {
            PythonTestStatistics statistics = PythonTestOutputParser.ParsePytest("garbage", 3);

            Assert.That(statistics.HasStatistics, Is.False);
            Assert.That(statistics.Total, Is.Zero);
        }

        [Test]
        public void ParseUnittest_SampleRunWithOneFailureHasExactStatistics()
        {
            string output = "test_a (test_mod.TestX.test_a) ... ok\n"
                + "test_b (test_mod.TestX.test_b) ... FAIL\n"
                + "\n"
                + "======================================================================\n"
                + "FAIL: test_b (test_mod.TestX.test_b)\n"
                + "----------------------------------------------------------------------\n"
                + "Traceback (most recent call last):\n"
                + "  File \"test_mod.py\", line 5, in test_b\n"
                + "    self.assertEqual(1, 2)\n"
                + "AssertionError: 1 != 2\n"
                + "\n"
                + "----------------------------------------------------------------------\n"
                + "Ran 2 tests in 0.001s\n"
                + "\n"
                + "FAILED (failures=1)\n";

            PythonTestStatistics statistics = PythonTestOutputParser.ParseUnittest(output);

            Assert.Multiple(() =>
            {
                Assert.That(statistics.HasStatistics, Is.True);
                Assert.That(statistics.Total, Is.EqualTo(2));
                Assert.That(statistics.Passed, Is.EqualTo(1));
                Assert.That(statistics.Failed, Is.EqualTo(1));
                Assert.That(statistics.Skipped, Is.Zero);
                Assert.That(statistics.CollectionError, Is.Null);
            });
            Assert.That(statistics.FailureDetails, Does.Contain("FAIL: test_b (test_mod.TestX.test_b)"));
            Assert.That(statistics.FailureDetails, Does.Contain("AssertionError: 1 != 2"));
        }

        [Test]
        public void ParseUnittest_ImportFailureOfTheTestModule_IsACollectionError()
        {
            string output = "E\n"
                + "======================================================================\n"
                + "ERROR: test_app (unittest.loader._FailedTest.test_app)\n"
                + "----------------------------------------------------------------------\n"
                + "ImportError: Failed to import test module: test_app\n"
                + "ModuleNotFoundError: No module named 'missing_dependency'\n"
                + "\n"
                + "----------------------------------------------------------------------\n"
                + "Ran 1 test in 0.000s\n"
                + "\n"
                + "FAILED (errors=1)\n";

            PythonTestStatistics statistics = PythonTestOutputParser.ParseUnittest(output);

            Assert.That(statistics.Total, Is.EqualTo(1));
            Assert.That(statistics.Failed, Is.EqualTo(1));
            Assert.That(statistics.CollectionError, Does.Contain("ModuleNotFoundError"));
        }

        [Test]
        public void ParseUnittest_ZeroTests_IsReportedWithoutStatisticsFailure()
        {
            PythonTestStatistics statistics = PythonTestOutputParser.ParseUnittest("Ran 0 tests in 0.000s\n\nOK\n");

            Assert.That(statistics.HasStatistics, Is.True);
            Assert.That(statistics.Total, Is.Zero);
        }

        [Test]
        public void ParseUnittest_OkWithSkipped_CountsSkippedSeparatelyFromPassed()
        {
            PythonTestStatistics statistics = PythonTestOutputParser.ParseUnittest(
                "test_a ... ok\ntest_b ... skipped 'later'\n\n----------------------------------------------------------------------\nRan 5 tests in 0.002s\n\nOK (skipped=2)\n");

            Assert.Multiple(() =>
            {
                Assert.That(statistics.HasStatistics, Is.True);
                Assert.That(statistics.Total, Is.EqualTo(5));
                Assert.That(statistics.Passed, Is.EqualTo(3));
                Assert.That(statistics.Failed, Is.Zero);
                Assert.That(statistics.Skipped, Is.EqualTo(2));
            });
        }

        [Test]
        public void ParseUnittest_ExpectedFailure_IsNotCountedAsFailure()
        {
            PythonTestStatistics statistics = PythonTestOutputParser.ParseUnittest(
                "test_ok ... ok\ntest_xfail ... expected failure\n\n----------------------------------------------------------------------\nRan 2 tests in 0.001s\n\nOK (expected failures=1)\n");

            Assert.Multiple(() =>
            {
                Assert.That(statistics.HasStatistics, Is.True);
                Assert.That(statistics.Total, Is.EqualTo(2));
                Assert.That(statistics.Passed, Is.EqualTo(1));
                Assert.That(statistics.Failed, Is.Zero);
                Assert.That(statistics.Skipped, Is.EqualTo(1));
            });
        }

        [Test]
        public void ParseUnittest_UnexpectedSuccess_IsCountedAsFailure()
        {
            PythonTestStatistics statistics = PythonTestOutputParser.ParseUnittest(
                "test_xpass ... unexpected success\n\n----------------------------------------------------------------------\nRan 1 test in 0.001s\n\nFAILED (unexpected successes=1)\n");

            Assert.Multiple(() =>
            {
                Assert.That(statistics.HasStatistics, Is.True);
                Assert.That(statistics.Total, Is.EqualTo(1));
                Assert.That(statistics.Passed, Is.Zero);
                Assert.That(statistics.Failed, Is.EqualTo(1));
                Assert.That(statistics.Skipped, Is.Zero);
            });
        }

        [Test]
        public void ParseUnittest_MultipleSubtestFailuresInOneTest_DoNotDistortStatisticsOrDuplicateBlocks()
        {
            string output = "test_ok (test_sub.DemoTest.test_ok) ... ok\n"
                + "test_subtests (test_sub.DemoTest.test_subtests) ... \n"
                + "  test_subtests (test_sub.DemoTest.test_subtests) (i=0) ... FAIL\n"
                + "  test_subtests (test_sub.DemoTest.test_subtests) (i=1) ... FAIL\n"
                + "  test_subtests (test_sub.DemoTest.test_subtests) (i=2) ... FAIL\n"
                + "\n"
                + "======================================================================\n"
                + "FAIL: test_subtests (test_sub.DemoTest.test_subtests) (i=0)\n"
                + "----------------------------------------------------------------------\n"
                + "AssertionError: 0 != 99\n"
                + "\n"
                + "======================================================================\n"
                + "FAIL: test_subtests (test_sub.DemoTest.test_subtests) (i=1)\n"
                + "----------------------------------------------------------------------\n"
                + "AssertionError: 1 != 99\n"
                + "\n"
                + "======================================================================\n"
                + "FAIL: test_subtests (test_sub.DemoTest.test_subtests) (i=2)\n"
                + "----------------------------------------------------------------------\n"
                + "AssertionError: 2 != 99\n"
                + "\n"
                + "----------------------------------------------------------------------\n"
                + "Ran 2 tests in 0.002s\n"
                + "\n"
                + "FAILED (failures=3)\n";

            PythonTestStatistics statistics = PythonTestOutputParser.ParseUnittest(output);

            Assert.Multiple(() =>
            {
                Assert.That(statistics.HasStatistics, Is.True);
                Assert.That(statistics.Total, Is.EqualTo(2));
                Assert.That(statistics.Passed, Is.EqualTo(1));
                Assert.That(statistics.Failed, Is.EqualTo(1));
                Assert.That(statistics.Skipped, Is.Zero);
            });

            int i0Count = CountOccurrences(statistics.FailureDetails, "FAIL: test_subtests (test_sub.DemoTest.test_subtests) (i=0)");
            int i2Count = CountOccurrences(statistics.FailureDetails, "FAIL: test_subtests (test_sub.DemoTest.test_subtests) (i=2)");
            Assert.That(i0Count, Is.EqualTo(1));
            Assert.That(i2Count, Is.EqualTo(1), "adjacent FAIL blocks must not be merged into earlier blocks");
        }

        [Test]
        public void ParseUnittest_SubtestMixedFailureErrorAndSkips_CountsUniqueTests()
        {
            string output = "test_ok (test_sub.DemoTest.test_ok) ... ok\n"
                + "test_mixed (test_sub.DemoTest.test_mixed) ... \n"
                + "  test_mixed (test_sub.DemoTest.test_mixed) (kind='fail') ... FAIL\n"
                + "  test_mixed (test_sub.DemoTest.test_mixed) (kind='err') ... ERROR\n"
                + "  test_mixed (test_sub.DemoTest.test_mixed) (kind='skip') ... skipped 'ignore'\n"
                + "test_skips (test_sub.DemoTest.test_skips) ... \n"
                + "  test_skips (test_sub.DemoTest.test_skips) (i=0) ... skipped 's0'\n"
                + "  test_skips (test_sub.DemoTest.test_skips) (i=1) ... skipped 's1'\n"
                + "\n"
                + "======================================================================\n"
                + "ERROR: test_mixed (test_sub.DemoTest.test_mixed) (kind='err')\n"
                + "----------------------------------------------------------------------\n"
                + "RuntimeError: boom\n"
                + "\n"
                + "======================================================================\n"
                + "FAIL: test_mixed (test_sub.DemoTest.test_mixed) (kind='fail')\n"
                + "----------------------------------------------------------------------\n"
                + "AssertionError: 1 != 2\n"
                + "\n"
                + "----------------------------------------------------------------------\n"
                + "Ran 3 tests in 0.002s\n"
                + "\n"
                + "FAILED (failures=1, errors=1, skipped=3)\n";

            PythonTestStatistics statistics = PythonTestOutputParser.ParseUnittest(output);

            Assert.Multiple(() =>
            {
                Assert.That(statistics.HasStatistics, Is.True);
                Assert.That(statistics.Total, Is.EqualTo(3));
                Assert.That(statistics.Passed, Is.EqualTo(1));
                Assert.That(statistics.Failed, Is.EqualTo(1));
                Assert.That(statistics.Skipped, Is.EqualTo(1));
            });
        }

        [Test]
        public void ParseUnittest_FixtureErrorWithZeroRanTests_PreservesFailedCount()
        {
            string output = "======================================================================\n"
                + "ERROR: setUpClass (test_edge.ClassErrTests)\n"
                + "----------------------------------------------------------------------\n"
                + "RuntimeError: setup class boom\n"
                + "\n"
                + "----------------------------------------------------------------------\n"
                + "Ran 0 tests in 0.000s\n"
                + "\n"
                + "FAILED (errors=1)\n";

            PythonTestStatistics statistics = PythonTestOutputParser.ParseUnittest(output);

            Assert.Multiple(() =>
            {
                Assert.That(statistics.HasStatistics, Is.True);
                Assert.That(statistics.Total, Is.Zero);
                Assert.That(statistics.Passed, Is.Zero);
                Assert.That(statistics.Failed, Is.EqualTo(1));
                Assert.That(statistics.Skipped, Is.Zero);
            });
        }

        [Test]
        public void ParsePytest_IgnoresNumbersPrintedInsideTestOutputAndCountsSummaryOnly()
        {
            string output = "test stdout: found 5 errors and 99 passed items\n"
                + "FAILED tests/test_app.py::test_x - RuntimeError\n"
                + "================== 1 passed, 1 error, 1 xfailed in 0.15s ==================\n";

            PythonTestStatistics statistics = PythonTestOutputParser.ParsePytest(output, 1);

            Assert.Multiple(() =>
            {
                Assert.That(statistics.HasStatistics, Is.True);
                Assert.That(statistics.Passed, Is.EqualTo(1));
                Assert.That(statistics.Failed, Is.EqualTo(1));
                Assert.That(statistics.Skipped, Is.EqualTo(1));
                Assert.That(statistics.Total, Is.EqualTo(3));
            });
        }

        private static int CountOccurrences(string text, string value)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(value))
                return 0;

            int count = 0;
            int index = 0;
            while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += value.Length;
            }

            return count;
        }

        private string WriteReport(string xml)
        {
            string path = Path.Combine(_folder.Path, "report.xml");
            File.WriteAllText(path, xml, new UTF8Encoding(false));
            return path;
        }
    }
}
