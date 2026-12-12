using System.Collections.Generic;
using System.IO;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Testing
{
    /// <summary>
    /// A filter comes from the model, so it is reduced to plain name terms before it reaches a command line; the
    /// operators of the pytest -k expression can never become a term.
    /// </summary>
    [TestFixture]
    public class PythonTestArgumentsBuilderTests
    {
        [TestCase("Foo Bar", "Foo|Bar")]
        [TestCase("Foo", "Foo")]
        [TestCase("test_a.py::TestX::test_one", "test_a.py|TestX|test_one")]
        [TestCase("a and b", "a|b")]
        [TestCase("a OR b", "a|b")]
        [TestCase("not fast", "fast")]
        [TestCase("Category=Unit", "Category|Unit")]
        [TestCase("\"quoted\" (paren)", "quoted|paren")]
        [TestCase("--help -x foo-bar", "help|x|foo-bar")]
        public void NormalizeFilter_KeepsOnlyPlainNameTerms(string filter, string expected)
        {
            Assert.That(PythonTestArgumentsBuilder.NormalizeFilter(filter), Is.EqualTo(expected));
        }

        [TestCase("")]
        [TestCase("   ")]
        [TestCase("and or not")]
        [TestCase("&& ||")]
        [TestCase("--- --")]
        public void NormalizeFilter_NothingUsable_IsNull(string filter)
        {
            Assert.That(PythonTestArgumentsBuilder.NormalizeFilter(filter), Is.Null);
        }

        [Test]
        public void NormalizeFilter_RepeatedTerms_AreDropped()
        {
            Assert.That(PythonTestArgumentsBuilder.NormalizeFilter("Foo Foo"), Is.EqualTo("Foo"));
        }

        [Test]
        public void DescribeFilter_JoinsTermsWithSpaces()
        {
            Assert.That(PythonTestArgumentsBuilder.DescribeFilter("Foo|Bar"), Is.EqualTo("Foo Bar"));
            Assert.That(PythonTestArgumentsBuilder.DescribeFilter(null), Is.Null);
        }

        [Test]
        public void BuildPytestArguments_FilterBecomesAnOrExpression()
        {
            List<string> arguments = PythonTestArgumentsBuilder.BuildPytestArguments(
                "Foo|Bar", null, null, @"C:\Temp\report.xml");

            Assert.That(arguments, Does.Contain("-m"));
            Assert.That(arguments, Does.Contain("pytest"));
            Assert.That(arguments, Does.Contain("--junitxml=C:\\Temp\\report.xml"));

            int index = arguments.IndexOf("-k");
            Assert.That(index, Is.GreaterThanOrEqualTo(0));
            Assert.That(arguments[index + 1], Is.EqualTo("Foo or Bar"));
        }

        [Test]
        public void BuildPytestArguments_WithoutFilter_HasNoKeywordExpression()
        {
            List<string> arguments = PythonTestArgumentsBuilder.BuildPytestArguments(null, null, null, "report.xml");

            Assert.That(arguments, Does.Not.Contain("-k"));
            Assert.That(arguments, Does.Not.Contain("-c"));
        }

        [Test]
        public void BuildPytestArguments_ConfigurationFileAndTarget_ArePassed()
        {
            List<string> arguments = PythonTestArgumentsBuilder.BuildPytestArguments(
                "Foo", @"C:\src\pytest.ini", @"tests\test app.py", "report.xml");

            int configIndex = arguments.IndexOf("-c");
            Assert.That(arguments[configIndex + 1], Is.EqualTo(@"C:\src\pytest.ini"));
            Assert.That(arguments, Does.Contain(@"tests\test app.py"), "a path with a space stays one argument");
        }

        [Test]
        public void BuildPytestArguments_DoesNotWriteThePytestCache()
        {
            List<string> arguments = PythonTestArgumentsBuilder.BuildPytestArguments(null, null, null, "report.xml");

            int index = arguments.IndexOf("-p");
            Assert.That(index, Is.GreaterThanOrEqualTo(0));
            Assert.That(arguments[index + 1], Is.EqualTo("no:cacheprovider"));
        }

        [Test]
        public void BuildUnittestArguments_UsesDiscoverWithOneKeywordPerTerm()
        {
            List<string> arguments = PythonTestArgumentsBuilder.BuildUnittestArguments("Foo|Bar", "test_app.py", ".");

            Assert.That(arguments, Is.EqualTo(new[]
            {
                "-m", "unittest", "discover", "-v", "-s", ".", "-p", "test_app.py", "-k", "Foo", "-k", "Bar"
            }));
        }

        [Test]
        public void BuildUnittestArguments_WithoutPattern_OmitsThePattern()
        {
            List<string> arguments = PythonTestArgumentsBuilder.BuildUnittestArguments(null, null, ".");

            Assert.That(arguments, Does.Not.Contain("-p"));
            Assert.That(arguments, Does.Not.Contain("-k"));
        }

        [Test]
        public void BuildUnittestFileArguments_RunsExactFileDirectlyWithoutDiscover()
        {
            List<string> arguments = PythonTestArgumentsBuilder.BuildUnittestFileArguments("Foo|Bar", "tests/test_app.py");

            Assert.That(arguments, Is.EqualTo(new[]
            {
                "-m", "unittest", "-v", "-k", "Foo", "-k", "Bar", "tests/test_app.py"
            }));
        }

        [Test]
        public void BuildUnittestFileArguments_LeadingDashFileName_AddsOptionSeparator()
        {
            List<string> arguments = PythonTestArgumentsBuilder.BuildUnittestFileArguments(null, "-weird.py");

            Assert.That(arguments, Is.EqualTo(new[]
            {
                "-m", "unittest", "-v", "--", "-weird.py"
            }));
        }

        [Test]
        public void CreateJunitXmlPath_IsUniqueAndInTheTempFolder()
        {
            string first = PythonTestArgumentsBuilder.CreateJunitXmlPath();
            string second = PythonTestArgumentsBuilder.CreateJunitXmlPath();

            Assert.That(Path.GetDirectoryName(first), Is.EqualTo(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)));
            Assert.That(first, Is.Not.EqualTo(second));
        }
    }
}
