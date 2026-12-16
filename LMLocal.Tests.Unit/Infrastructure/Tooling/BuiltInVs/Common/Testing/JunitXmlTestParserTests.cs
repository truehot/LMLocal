using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing;
using LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Python;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Testing
{
    /// <summary>Shared JUnit XML parser and its dialects.</summary>
    [TestFixture]
    public class JunitXmlTestParserTests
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
        public void Parse_MissingFile_IsEmpty()
        {
            JunitXmlTestStatistics statistics = JunitXmlTestParser.Parse(_folder.Path + "\\missing.xml");

            Assert.That(statistics.HasStatistics, Is.False);
            Assert.That(statistics.Total, Is.EqualTo(0));
        }

        [Test]
        public void Parse_PytestReport_CountsAndKeepsFailureDetails()
        {
            string path = _folder.CreateFile("report.xml", PytestReport);

            JunitXmlTestStatistics statistics = JunitXmlTestParser.Parse(path);

            Assert.That(statistics.HasStatistics, Is.True);
            Assert.That(statistics.Total, Is.EqualTo(3));
            Assert.That(statistics.Passed, Is.EqualTo(1));
            Assert.That(statistics.Failed, Is.EqualTo(1));
            Assert.That(statistics.Skipped, Is.EqualTo(1));
            Assert.That(statistics.FailureDetails, Does.Contain("tests.test_app::test_fails"));
            Assert.That(statistics.FailureDetails, Does.Contain("AssertionError"));
        }

        [Test]
        public void Parse_GoogleTestNotRunTest_IsSkipped()
        {
            string path = _folder.CreateFile("gtest.xml", GoogleTestReport);

            JunitXmlTestStatistics statistics = JunitXmlTestParser.Parse(path);

            Assert.That(statistics.Total, Is.EqualTo(3));
            Assert.That(statistics.Passed, Is.EqualTo(1));
            Assert.That(statistics.Failed, Is.EqualTo(1));
            Assert.That(statistics.Skipped, Is.EqualTo(1), "a DISABLED_ GoogleTest has status=\"notrun\" and no skipped element");
            Assert.That(statistics.FailureDetails, Does.Contain("MathTests::Sub"));
        }

        [Test]
        public void Parse_Catch2AndDoctestReports_UseClassAndName()
        {
            string path = _folder.CreateFile("catch2.xml", Catch2Report);

            JunitXmlTestStatistics statistics = JunitXmlTestParser.Parse(path);

            Assert.That(statistics.Total, Is.EqualTo(2));
            Assert.That(statistics.Failed, Is.EqualTo(1));
            Assert.That(statistics.FailureDetails, Does.Contain("Math::divides"));
        }

        [Test]
        public void Parse_ReportWithDoctype_IsNotResolved()
        {
            string path = _folder.CreateFile("xxe.xml",
                "<?xml version=\"1.0\"?>\n" +
                "<!DOCTYPE testsuites [<!ENTITY xxe SYSTEM \"file:///c:/windows/win.ini\">]>\n" +
                "<testsuites><testsuite><testcase classname=\"A\" name=\"&xxe;\" /></testsuite></testsuites>");

            JunitXmlTestStatistics statistics = JunitXmlTestParser.Parse(path);

            Assert.That(statistics.HasStatistics, Is.False);
            Assert.That(statistics.Total, Is.EqualTo(0));
        }

        [Test]
        public void Parse_BrokenReport_IsEmpty()
        {
            string path = _folder.CreateFile("broken.xml", "<testsuites><testsuite><testcase");

            JunitXmlTestStatistics statistics = JunitXmlTestParser.Parse(path);

            Assert.That(statistics.HasStatistics, Is.False);
        }

        [Test]
        public void Parse_FailureDetails_AreLimitedToTheBudget()
        {
            string path = _folder.CreateFile("pytest.xml", PytestReport);

            JunitXmlTestStatistics statistics = JunitXmlTestParser.Parse(path, 40);

            Assert.That(statistics.FailureDetails.Length, Is.LessThanOrEqualTo(40));
        }

        [Test]
        public void Parse_DetailedReport_ListsEveryResultAndTheSuiteOutput()
        {
            string path = _folder.CreateFile("detailed.xml",
                "<?xml version=\"1.0\"?>\n" +
                "<testsuites>" +
                "<system-out>suite banner</system-out>" +
                "<testsuite name=\"S\">" +
                "<testcase classname=\"A\" name=\"ok\" />" +
                "<testcase classname=\"A\" name=\"bad\"><failure message=\"boom\" /></testcase>" +
                "<testcase classname=\"A\" name=\"off\"><skipped message=\"disabled\" /></testcase>" +
                "<system-out>suite banner</system-out>" +
                "</testsuite>" +
                "</testsuites>");

            JunitXmlTestStatistics statistics = JunitXmlTestParser.Parse(path, 6000, 20000);

            Assert.That(statistics.DetailedReport, Does.Contain("PASSED  A::ok"));
            Assert.That(statistics.DetailedReport, Does.Contain("FAILED  A::bad"));
            Assert.That(statistics.DetailedReport, Does.Contain("SKIPPED A::off"));
            Assert.That(statistics.DetailedReport, Does.Contain("suite banner"));
            Assert.That(CountOccurrences(statistics.DetailedReport, "suite banner"), Is.EqualTo(1), "a repeated suite block is written once");
        }

        [Test]
        public void Parse_DetailedReport_KeepsTheFailureMessageAndTheBody()
        {
            string path = _folder.CreateFile("failure.xml",
                "<?xml version=\"1.0\"?>" +
                "<testsuites><testsuite name=\"S\">" +
                "<testcase classname=\"main\" name=\"math\">" +
                "<failure message=\"assertion failed\">Expected 2, actual 3; main.cpp:42</failure>" +
                "</testcase>" +
                "</testsuite></testsuites>");

            JunitXmlTestStatistics statistics = JunitXmlTestParser.Parse(path, 6000, 20000);

            Assert.That(statistics.DetailedReport, Does.Contain("assertion failed"));
            Assert.That(statistics.DetailedReport, Does.Contain("Expected 2, actual 3; main.cpp:42"),
                "the body of the failure element carries the assertion text");
        }

        [Test]
        public void Parse_DetailedReport_DoesNotRepeatAMessageTheBodyContains()
        {
            string path = _folder.CreateFile("repeat.xml",
                "<?xml version=\"1.0\"?>" +
                "<testsuites><testsuite name=\"S\">" +
                "<testcase classname=\"main\" name=\"math\">" +
                "<failure message=\"assertion failed\">assertion failed: main.cpp:42</failure>" +
                "</testcase>" +
                "</testsuite></testsuites>");

            JunitXmlTestStatistics statistics = JunitXmlTestParser.Parse(path, 6000, 20000);

            Assert.That(CountOccurrences(statistics.DetailedReport, "assertion failed"), Is.EqualTo(1));
            Assert.That(statistics.DetailedReport, Does.Contain("main.cpp:42"));
        }

        [Test]
        public void Parse_DetailedReportIsNotBuiltWhenNotRequested()
        {
            string path = _folder.CreateFile("plain.xml", PytestReport);

            JunitXmlTestStatistics statistics = JunitXmlTestParser.Parse(path);

            Assert.That(statistics.DetailedReport, Is.Null);
        }

        internal static int CountOccurrences(string text, string value)
        {
            int count = 0;
            int index = text.IndexOf(value, System.StringComparison.Ordinal);
            while (index >= 0)
            {
                count++;
                index = text.IndexOf(value, index + value.Length, System.StringComparison.Ordinal);
            }

            return count;
        }

        private const string PytestReport =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<testsuites>\n" +
            "  <testsuite name=\"pytest\" errors=\"0\" failures=\"1\" skipped=\"1\" tests=\"3\">\n" +
            "    <testcase classname=\"tests.test_app\" name=\"test_ok\" time=\"0.001\" />\n" +
            "    <testcase classname=\"tests.test_app\" name=\"test_fails\" time=\"0.002\">\n" +
            "      <failure message=\"AssertionError: 1 != 2\">def test_fails(): assert 1 == 2</failure>\n" +
            "    </testcase>\n" +
            "    <testcase classname=\"tests.test_app\" name=\"test_skipped\" time=\"0.0\">\n" +
            "      <skipped message=\"no network\" />\n" +
            "    </testcase>\n" +
            "  </testsuite>\n" +
            "</testsuites>";

        private const string GoogleTestReport =
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
            "<testsuites tests=\"3\" failures=\"1\" disabled=\"0\" errors=\"0\" time=\"0.01\">\n" +
            "  <testsuite name=\"MathTests\" tests=\"3\" failures=\"1\" disabled=\"0\" skipped=\"1\" errors=\"0\" time=\"0.01\">\n" +
            "    <testcase name=\"Add\" file=\"math_test.cpp\" line=\"5\" status=\"run\" result=\"completed\" time=\"0.001\" classname=\"MathTests\" />\n" +
            "    <testcase name=\"Sub\" file=\"math_test.cpp\" line=\"9\" status=\"run\" result=\"completed\" time=\"0.001\" classname=\"MathTests\">\n" +
            "      <failure message=\"math_test.cpp:9: Failure\" type=\"\">Expected equality</failure>\n" +
            "    </testcase>\n" +
            "    <testcase name=\"DISABLED_Slow\" file=\"math_test.cpp\" line=\"13\" status=\"notrun\" result=\"suppressed\" time=\"0\" classname=\"MathTests\" />\n" +
            "  </testsuite>\n" +
            "</testsuites>";

        private const string Catch2Report =
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
            "<testsuites>\n" +
            "  <testsuite name=\"All tests\" tests=\"2\" failures=\"1\">\n" +
            "    <testcase name=\"adds numbers\" classname=\"Math\" time=\"0.01\" />\n" +
            "    <testcase name=\"divides\" classname=\"Math\" time=\"0.02\">\n" +
            "      <failure message=\"division by zero\">CHECK( 1/0 == 1 )</failure>\n" +
            "    </testcase>\n" +
            "  </testsuite>\n" +
            "</testsuites>";
    }
}
