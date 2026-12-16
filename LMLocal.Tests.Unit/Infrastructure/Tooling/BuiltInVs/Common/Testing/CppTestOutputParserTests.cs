using System;
using System.IO;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Cpp;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing;
using LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Python;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Testing
{
    /// <summary>Result parsing of a C++ test run.</summary>
    [TestFixture]
    public class CppTestOutputParserTests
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
        public void Parse_JunitReportWinsOverTheConsole()
        {
            string report = _folder.CreateFile("report.xml", GoogleTestReport);
            var run = new CppProcessResult { ExitCode = 0, StdOut = "[  PASSED  ] 7 tests." };

            CppTestRunStatistics statistics = CppTestOutputParser.Parse(
                CppTestFrameworkKind.GoogleTest, run, report, 6000, 20000);

            Assert.That(statistics.Total, Is.EqualTo(2));
            Assert.That(statistics.Passed, Is.EqualTo(1));
            Assert.That(statistics.Failed, Is.EqualTo(1));
            Assert.That(statistics.DetailedFromXml, Is.True);
            Assert.That(statistics.DetailedReport, Does.Contain("PASSED  MathTests.Add"));
        }

        [TestCase("GoogleTest", "Pets/FooTest", "DoesBlah/0", "Pets/FooTest.DoesBlah/0")]
        [TestCase("BoostTest", "SuiteA.SuiteB", "add", "SuiteA/SuiteB/add")]
        [TestCase("BoostTest", null, "add", "add")]
        [TestCase("Catch2", "MathTests.global", "Adding works", "Adding works")]
        [TestCase("Doctest", "math.cpp", "divides", "divides")]
        public void TestNameFormatter_WritesTheNameTheFrameworkFilterAccepts(string kind, string className, string name, string expected)
        {
            var formatter = CppTestOutputParser.TestNameFormatter((CppTestFrameworkKind)Enum.Parse(typeof(CppTestFrameworkKind), kind));

            Assert.That(formatter(className, name), Is.EqualTo(expected));
        }

        [Test]
        public void Parse_GoogleTestConsole_CountsTheSummaryAndTheFailedNames()
        {
            var run = new CppProcessResult
            {
                ExitCode = 1,
                StdOut =
                    "[==========] Running 3 tests from 2 test suites.\n" +
                    "[  PASSED  ] 1 test.\n" +
                    "[  FAILED  ] 2 tests, listed below:\n" +
                    "[  FAILED  ] MathTests.Sub\n" +
                    "[  FAILED  ] MathTests.Div\n"
            };

            CppTestRunStatistics statistics = CppTestOutputParser.Parse(
                CppTestFrameworkKind.GoogleTest, run, null, 6000, 0);

            Assert.That(statistics.HasStatistics, Is.True);
            Assert.That(statistics.Total, Is.EqualTo(3));
            Assert.That(statistics.Passed, Is.EqualTo(1));
            Assert.That(statistics.Failed, Is.EqualTo(2));
            Assert.That(statistics.FailureDetails, Does.Contain("MathTests.Sub"));
            Assert.That(statistics.FailureDetails, Does.Contain("MathTests.Div"));
            Assert.That(statistics.CrashDescription, Is.Null);
        }

        [Test]
        public void Parse_GoogleTestConsole_CountsSkippedTests()
        {
            var run = new CppProcessResult
            {
                ExitCode = 0,
                StdOut = "[  PASSED  ] 1 test.\n[  SKIPPED ] 2 tests, listed below:\n"
            };

            CppTestRunStatistics statistics = CppTestOutputParser.Parse(
                CppTestFrameworkKind.GoogleTest, run, null, 6000, 0);

            Assert.That(statistics.Total, Is.EqualTo(3));
            Assert.That(statistics.Skipped, Is.EqualTo(2));
        }

        [Test]
        public void Parse_CrashedBinary_ReportsTheNtStatusExitCodeAndTheLastOutput()
        {
            var run = new CppProcessResult
            {
                ExitCode = unchecked((int)0xC0000005),
                StdErr = "Exception thrown: read access violation."
            };

            CppTestRunStatistics statistics = CppTestOutputParser.Parse(
                CppTestFrameworkKind.GoogleTest, run, null, 6000, 0);

            Assert.That(statistics.HasStatistics, Is.False);
            Assert.That(statistics.CrashDescription, Does.Contain("0xC0000005"));
            Assert.That(statistics.CrashDescription, Does.Contain("read access violation"));
        }

        [Test]
        public void Parse_VsTestConsole_ReusesTheSharedStatisticsParser()
        {
            var run = new CppProcessResult
            {
                ExitCode = 0,
                StdOut = "Test Run Successful.\nTotal tests: 2\n     Passed: 2\n Total time: 0.5 Seconds\n"
            };

            CppTestRunStatistics statistics = CppTestOutputParser.Parse(
                CppTestFrameworkKind.VsTestNative, run, null, 6000, 0);

            Assert.That(statistics.HasStatistics, Is.True);
            Assert.That(statistics.Total, Is.EqualTo(2));
            Assert.That(statistics.Passed, Is.EqualTo(2));
        }

        [Test]
        public void Parse_Catch2WithoutItsReport_ReportsTheExitCodeInsteadOfACount()
        {
            var run = new CppProcessResult { ExitCode = 1, StdOut = "only console text" };

            CppTestRunStatistics statistics = CppTestOutputParser.Parse(
                CppTestFrameworkKind.Catch2, run, null, 6000, 0);

            Assert.That(statistics.HasStatistics, Is.False);
            Assert.That(statistics.CrashDescription, Does.Contain("exited with code 1"));
        }

        [Test]
        public void Parse_Catch2WithoutItsReportAndCleanExit_IsNoCrash()
        {
            var run = new CppProcessResult { ExitCode = 0, StdOut = "no tests ran" };

            CppTestRunStatistics statistics = CppTestOutputParser.Parse(
                CppTestFrameworkKind.Catch2, run, null, 6000, 0);

            Assert.That(statistics.CrashDescription, Is.Null);
        }

        [TestCase(0, "0")]
        [TestCase(1, "1")]
        [TestCase(unchecked((int)0xC0000005), "0xC0000005")]
        [TestCase(unchecked((int)0xC0000409), "0xC0000409")]
        public void FormatExitCode_UsesHexadecimalForAnNtStatus(int exitCode, string expected)
        {
            Assert.That(CppTestOutputParser.FormatExitCode(exitCode), Is.EqualTo(expected));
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
