using System;
using System.Collections.Generic;
using System.IO;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Testing
{
    /// <summary>Filter sanitization and command lines of the C++ runners.</summary>
    [TestFixture]
    public class CppTestArgumentsBuilderTests
    {
        [TestCase("MathTests Add", "MathTests Add")]
        [TestCase("  MathTests   Add  ", "MathTests Add")]
        [TestCase("\"Add\"", "Add")]
        [TestCase("Suite.Test::Case", "Suite.Test::Case")]
        [TestCase("Add;Remove|Div", "Add Remove Div")]
        [TestCase("Add Add", "Add")]
        [TestCase(null, null)]
        [TestCase("   ", null)]
        [TestCase(";|", null)]
        [TestCase(":", null)]
        [TestCase("::", null)]
        [TestCase(". - /", null)]
        [TestCase("Add :: .", "Add")]
        [TestCase("a::", "a::")]
        [TestCase("Pets/FooTest.DoesBlah/0", "Pets/FooTest.DoesBlah/0")]
        [TestCase("Проверка суммы", "Проверка суммы")]
        public void NormalizeFilter_KeepsOnlyNameCharacters(string value, string expected)
        {
            Assert.That(CppTestArgumentsBuilder.NormalizeFilter(value), Is.EqualTo(expected));
        }

        [Test]
        public void DescribeFilter_ReturnsTheNormalizedText()
        {
            Assert.That(CppTestArgumentsBuilder.DescribeFilter("Add Remove"), Is.EqualTo("Add Remove"));
            Assert.That(CppTestArgumentsBuilder.DescribeFilter(null), Is.Null);
        }

        [TestCase("Win32", "x86")]
        [TestCase("win32", "x86")]
        [TestCase("x86", "x86")]
        [TestCase("x64", "x64")]
        [TestCase("ARM64", "ARM64")]
        [TestCase("Any CPU", null)]
        [TestCase(null, null)]
        public void ResolveVsTestPlatform_UsesTheVstestName(string projectPlatform, string expected)
        {
            Assert.That(CppTestArgumentsBuilder.ResolveVsTestPlatform(projectPlatform), Is.EqualTo(expected));
        }

        [Test]
        public void BuildVsTestArguments_PlatformAndFilter()
        {
            List<string> arguments = CppTestArgumentsBuilder.BuildVsTestArguments(@"D:\S\x64\Debug\MathTests.dll", "Win32", "Add Sub");

            Assert.That(arguments, Is.EqualTo(new[]
            {
                @"D:\S\x64\Debug\MathTests.dll",
                "--Platform:x86",
                "--logger:console;verbosity=normal",
                "--TestCaseFilter:FullyQualifiedName~Add|FullyQualifiedName~Sub"
            }));
        }

        [Test]
        public void BuildVsTestArguments_WithoutFilter_HasNoTestCaseFilter()
        {
            List<string> arguments = CppTestArgumentsBuilder.BuildVsTestArguments(@"D:\S\MathTests.dll", "x64", null);

            Assert.That(arguments, Does.Contain("--Platform:x64"));
            Assert.That(arguments, Has.None.StartsWith("--TestCaseFilter"));
        }

        [Test]
        public void BuildGoogleTestArguments_WritesAReportAndUsesTheColonOr()
        {
            List<string> arguments = CppTestArgumentsBuilder.BuildGoogleTestArguments("Add Sub", @"C:\temp\report.xml");

            Assert.That(arguments, Is.EqualTo(new[]
            {
                @"--gtest_output=xml:C:\temp\report.xml",
                "--gtest_color=no",
                "--gtest_filter=*Add*:*Sub*"
            }));
        }

        [Test]
        public void BuildGoogleTestArguments_ReportedNamesStayOneTerm()
        {
            List<string> arguments = CppTestArgumentsBuilder.BuildGoogleTestArguments("MathTests::Add Pets/FooTest.DoesBlah/0", null);

            Assert.That(arguments, Has.Member("--gtest_filter=*MathTests.Add*:*Pets/FooTest.DoesBlah/0*"),
                "a colon is the GoogleTest 'or', so a C++ scope becomes the Suite.Test separator");
        }

        [TestCase("GoogleTest", "-Foo", true)]
        [TestCase("GoogleTest", "Math-Add", true)]
        [TestCase("GoogleTest", "MathTests.Add", false)]
        [TestCase("Catch2", "-Foo", false)]
        [TestCase("BoostTest", "-Foo", false)]
        public void ValidateFilter_RejectsAHyphenOnlyForGoogleTest(string kind, string filter, bool rejected)
        {
            string error = CppTestArgumentsBuilder.ValidateFilter(
                (CppTestFrameworkKind)Enum.Parse(typeof(CppTestFrameworkKind), kind), CppTestArgumentsBuilder.NormalizeFilter(filter));

            Assert.That(error != null, Is.EqualTo(rejected));
        }

        [Test]
        public void BuildCatch2Arguments_UsesOneVariantForBothMajorVersions()
        {
            List<string> arguments = CppTestArgumentsBuilder.BuildCatch2Arguments("Add Sub", @"C:\temp\report.xml");

            Assert.That(arguments, Is.EqualTo(new[] { "-r", "junit", "-o", @"C:\temp\report.xml", "*Add*,*Sub*" }));
            Assert.That(arguments, Has.None.Contains("colour-mode"), "--colour-mode exists only from Catch2 3.1");
            Assert.That(arguments, Has.None.Contains("use-colour"), "--use-colour exists only up to Catch2 2.x");
        }

        [Test]
        public void BuildCatch2Arguments_WithoutFilter_HasNoTestSpec()
        {
            List<string> arguments = CppTestArgumentsBuilder.BuildCatch2Arguments(null, @"C:\temp\report.xml");

            Assert.That(arguments, Is.EqualTo(new[] { "-r", "junit", "-o", @"C:\temp\report.xml" }));
        }

        [Test]
        public void BuildDoctestArguments_UsesTheJunitReporterAndTestCaseFilter()
        {
            List<string> arguments = CppTestArgumentsBuilder.BuildDoctestArguments("Add Sub", @"C:\temp\report.xml");

            Assert.That(arguments, Is.EqualTo(new[]
            {
                "--reporters=junit",
                "--no-colors",
                @"--out=C:\temp\report.xml",
                "--test-case=*Add*,*Sub*"
            }));
        }

        [Test]
        public void BuildBoostTestArguments_UsesTheJunitLogAndRunTestFilter()
        {
            List<string> arguments = CppTestArgumentsBuilder.BuildBoostTestArguments("Add Sub", @"C:\temp\report.xml");

            Assert.That(arguments, Is.EqualTo(new[]
            {
                "--log_format=JUNIT",
                "--log_level=test_suite",
                "--color_output=no",
                @"--log_sink=C:\temp\report.xml",
                "--run_test=*Add*:*Sub*"
            }));
        }

        [Test]
        public void BuildBoostTestArguments_ReportedPathsStayOneTerm()
        {
            List<string> arguments = CppTestArgumentsBuilder.BuildBoostTestArguments("SuiteA/SuiteB/add Math::add", null);

            Assert.That(arguments, Has.Member("--run_test=*SuiteA/SuiteB/add*:*Math/add*"),
                "Boost.Test addresses a nested test by a slash path and reads a colon as 'or'");
        }

        [Test]
        public void CreateJunitXmlPath_IsAUniqueFileInTheTempFolder()
        {
            string first = CppTestArgumentsBuilder.CreateJunitXmlPath();
            string second = CppTestArgumentsBuilder.CreateJunitXmlPath();

            Assert.That(first, Is.Not.EqualTo(second));
            Assert.That(Path.GetDirectoryName(first), Is.EqualTo(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar)));
            Assert.That(Path.GetExtension(first), Is.EqualTo(".xml"));
            Assert.That(first, Does.Contain("lmlocal_cpptest_"));
        }
    }
}
