using System.Collections.Generic;
using System.Linq;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Cpp;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Cpp
{
    /// <summary>CMake errors of build output and of the CMake output pane.</summary>
    [TestFixture]
    public class CMakeDiagnosticParserTests
    {
        [Test]
        public void Parse_LocatedError_KeepsTheFileAndTheLine()
        {
            List<CMakeDiagnostic> diagnostics = CMakeDiagnosticParser.Parse(
                new[]
                {
                    "    CMake Error at CMakeLists.txt:16 (no_such_command):",
                    "      Unknown CMake command \"no_such_command\"."
                },
                @"D:\Work\App",
                @"D:\Work\App");

            Assert.That(diagnostics, Has.Count.EqualTo(1));
            Assert.That(diagnostics[0].File, Is.EqualTo("CMakeLists.txt"));
            Assert.That(diagnostics[0].Line, Is.EqualTo(16));
            Assert.That(diagnostics[0].Message, Is.EqualTo("Unknown CMake command \"no_such_command\"."));
        }

        [Test]
        public void Parse_MultilineExplanation_IsJoinedIntoTheMessage()
        {
            List<CMakeDiagnostic> diagnostics = CMakeDiagnosticParser.Parse(
                new[]
                {
                    "    CMake Error at CMakeLists.txt:4 (find_package):",
                    "      By not providing \"FindFoo.cmake\" in CMAKE_MODULE_PATH this project has",
                    "      asked CMake to find a package configuration file provided by \"Foo\"."
                },
                @"D:\Work\App",
                @"D:\Work\App");

            Assert.That(diagnostics.Single().Message, Is.EqualTo(
                "By not providing \"FindFoo.cmake\" in CMAKE_MODULE_PATH this project has\n" +
                "asked CMake to find a package configuration file provided by \"Foo\"."));
        }

        [Test]
        public void Parse_ForeignLineBetweenHeaderAndExplanation_DoesNotCutTheExplanation()
        {
            List<CMakeDiagnostic> diagnostics = CMakeDiagnosticParser.Parse(
                new[]
                {
                    "    CMake Error at CMakeLists.txt:16 (no_such_command):",
                    "    -- Configuring incomplete, errors occurred!",
                    "      Unknown CMake command \"no_such_command\".",
                    "    -- Generating done"
                },
                @"D:\Work\App",
                @"D:\Work\App");

            Assert.That(diagnostics, Has.Count.EqualTo(1));
            Assert.That(diagnostics[0].Message, Is.EqualTo("Unknown CMake command \"no_such_command\"."));
        }

        [Test]
        public void Parse_CmakePanePrefix_IsStrippedAndThePathMadeRelative()
        {
            List<CMakeDiagnostic> diagnostics = CMakeDiagnosticParser.Parse(
                new[]
                {
                    "1> [CMake] CMake Error at D:/Work/App/CMakeLists.txt:3 (project):",
                    "1> [CMake]   No CMAKE_CXX_COMPILER could be found."
                },
                @"D:\Work\App",
                @"D:\Work\App");

            Assert.That(diagnostics, Has.Count.EqualTo(1));
            Assert.That(diagnostics[0].File, Is.EqualTo("CMakeLists.txt"));
            Assert.That(diagnostics[0].Line, Is.EqualTo(3));
            Assert.That(diagnostics[0].Message, Is.EqualTo("No CMAKE_CXX_COMPILER could be found."));
        }

        [TestCase("CMakeLists.txt", @"native\CMakeLists.txt")]
        [TestCase("cmake/tools.cmake", @"native\cmake\tools.cmake")]
        [TestCase("../shared/common.cmake", @"shared\common.cmake")]
        [TestCase("D:/Work/App/native/CMakeLists.txt", @"native\CMakeLists.txt")]
        public void Parse_NestedProject_PathIsRelativeToTheOpenFolder(string printed, string expected)
        {
            List<CMakeDiagnostic> diagnostics = CMakeDiagnosticParser.Parse(
                new[]
                {
                    "    CMake Error at " + printed + ":3 (no_such_command):",
                    "      Unknown CMake command \"no_such_command\"."
                },
                @"D:\Work\App",
                @"D:\Work\App\native");

            Assert.That(diagnostics.Single().File, Is.EqualTo(expected));
        }

        [Test]
        public void Parse_PathOutsideTheFolder_StaysAbsolute()
        {
            List<CMakeDiagnostic> diagnostics = CMakeDiagnosticParser.Parse(
                new[]
                {
                    "    CMake Error at C:/Program Files/CMake/share/cmake-3.28/Modules/FindFoo.cmake:12 (message):",
                    "      Foo is missing."
                },
                @"D:\Work\App",
                @"D:\Work\App");

            Assert.That(diagnostics.Single().File, Is.EqualTo(@"C:\Program Files\CMake\share\cmake-3.28\Modules\FindFoo.cmake"));
        }

        [Test]
        public void Parse_ErrorWithoutAFile_HasNoLocation()
        {
            List<CMakeDiagnostic> diagnostics = CMakeDiagnosticParser.Parse(
                new[] { "    CMake Error: The source directory \"D:/Work/Missing\" does not exist." },
                @"D:\Work\App",
                @"D:\Work\App");

            Assert.That(diagnostics, Has.Count.EqualTo(1));
            Assert.That(diagnostics[0].File, Is.Null);
            Assert.That(diagnostics[0].Line, Is.EqualTo(0));
            Assert.That(diagnostics[0].Message, Is.EqualTo("The source directory \"D:/Work/Missing\" does not exist."));
        }

        [Test]
        public void Parse_SeveralErrors_KeepTheirOrder()
        {
            List<CMakeDiagnostic> diagnostics = CMakeDiagnosticParser.Parse(
                new[]
                {
                    "    CMake Error at CMakeLists.txt:2 (project):",
                    "      First problem.",
                    "    CMake Error at cmake/helpers.cmake:7 (message):",
                    "      Second problem.",
                    "    -- Configuring incomplete, errors occurred!"
                },
                @"D:\Work\App",
                @"D:\Work\App");

            Assert.That(diagnostics, Has.Count.EqualTo(2));
            Assert.That(diagnostics[0].Line, Is.EqualTo(2));
            Assert.That(diagnostics[0].Message, Is.EqualTo("First problem."));
            Assert.That(diagnostics[1].File, Is.EqualTo(@"cmake\helpers.cmake"));
            Assert.That(diagnostics[1].Line, Is.EqualTo(7));
            Assert.That(diagnostics[1].Message, Is.EqualTo("Second problem."));
        }

        [TestCase("  CMake Error at CMakeLists.txt:3:", "    Parse error.  Expected \"(\", got identifier with text \"STATUS\".")]
        [TestCase("1> [CMake] CMake Error at D:/Work/App/CMakeLists.txt:3:", "1> [CMake]   Parse error.  Expected \"(\", got identifier with text \"STATUS\".")]
        public void Parse_SyntaxErrorWithoutACommand_KeepsTheFileAndTheLine(string header, string explanation)
        {
            List<CMakeDiagnostic> diagnostics = CMakeDiagnosticParser.Parse(new[] { header, explanation }, @"D:\Work\App", @"D:\Work\App");

            Assert.That(diagnostics.Single().File, Is.EqualTo("CMakeLists.txt"));
            Assert.That(diagnostics.Single().Line, Is.EqualTo(3));
            Assert.That(diagnostics.Single().Message, Is.EqualTo("Parse error.  Expected \"(\", got identifier with text \"STATUS\"."));
        }

        [Test]
        public void Parse_GenerateErrorWithoutALine_KeepsTheFile()
        {
            List<CMakeDiagnostic> diagnostics = CMakeDiagnosticParser.Parse(
                new[]
                {
                    "-- Configuring done (0.0s)",
                    "CMake Error in lib/CMakeLists.txt:",
                    "  Target \"a\" INTERFACE_INCLUDE_DIRECTORIES property contains path:",
                    "",
                    "    \"D:/Work/App/inc\"",
                    "",
                    "  which is prefixed in the source directory.",
                    "",
                    "-- Generating done (0.0s)"
                },
                @"D:\Work\App",
                @"D:\Work\App");

            Assert.That(diagnostics.Single().File, Is.EqualTo(@"lib\CMakeLists.txt"));
            Assert.That(diagnostics.Single().Line, Is.EqualTo(0));
            Assert.That(diagnostics.Single().Message, Does.StartWith("Target \"a\"").And.EndsWith("which is prefixed in the source directory."));
        }

        [Test]
        public void Parse_ErrorTextBelowABareHeader_IsKept()
        {
            List<CMakeDiagnostic> diagnostics = CMakeDiagnosticParser.Parse(
                new[]
                {
                    "1> [CMake] -- Configuring done (0.8s)",
                    "1> [CMake] CMake Error:",
                    "1> [CMake]   Running",
                    "1> [CMake] ",
                    "1> [CMake]    'C:/ninja.exe' '-C' 'D:/Work/App/out' '-t' 'recompact'",
                    "1> [CMake] ",
                    "1> [CMake]   failed with:",
                    "1> [CMake] ",
                    "1> [CMake]    ninja: error: build.ninja:127: bad $-escape (literal $ must be written as $$)",
                    "1> [CMake] ",
                    "1> [CMake] -- Generating done (0.0s)",
                    "1> [CMake] CMake Warning:",
                    "1> [CMake]   Manually-specified variables were not used by the project:",
                    "1> [CMake]     CMAKE_C_COMPILER",
                    "1> [CMake] CMake Generate step failed.  Build files cannot be regenerated correctly."
                },
                @"D:\Work\App",
                @"D:\Work\App");

            Assert.That(diagnostics.Single().File, Is.Null.Or.Empty);
            Assert.That(diagnostics.Single().Message, Does.StartWith("Running").And.EndsWith("bad $-escape (literal $ must be written as $$)"));
        }

        [Test]
        public void Parse_DeprecationError_IsReported()
        {
            List<CMakeDiagnostic> diagnostics = CMakeDiagnosticParser.Parse(
                new[] { "CMake Deprecation Error at CMakeLists.txt:4 (message):", "  old thing" }, @"D:\Work\App", @"D:\Work\App");

            Assert.That(diagnostics.Single().ToString(), Is.EqualTo("CMakeLists.txt:4: old thing"));
        }

        [Test]
        public void Parse_RepeatedError_IsReportedOnce()
        {
            string[] error = { "CMake Error at CMakeLists.txt:5 (add_custom_target):", "  No target \"nope\"" };
            string[] other = { "CMake Error at CMakeLists.txt:6 (add_custom_target):", "  No target \"nope\"" };

            List<CMakeDiagnostic> diagnostics = CMakeDiagnosticParser.Parse(
                error.Concat(error).Concat(other).Concat(error), @"D:\Work\App", @"D:\Work\App");

            Assert.That(diagnostics.Select(d => d.Line), Is.EqualTo(new[] { 5, 6 }));
        }

        [TestCase("CMake Warning at CMakeLists.txt:4 (message):")]
        [TestCase("CMake Deprecation Warning at CMakeLists.txt:4 (message):")]
        [TestCase("CMake Warning (dev) in CMakeLists.txt:")]
        public void Parse_WarningOfAnyForm_IsSkipped(string header)
        {
            Assert.That(CMakeDiagnosticParser.Parse(new[] { header, "  old thing" }, @"D:\Work\App", @"D:\Work\App"), Is.Empty);
        }

        [Test]
        public void Parse_Warning_IsSkipped()
        {
            List<CMakeDiagnostic> diagnostics = CMakeDiagnosticParser.Parse(
                new[]
                {
                    "    CMake Warning (dev) at CMakeLists.txt:2 (message):",
                    "      A development warning.",
                    "    CMake Warning: Manually-specified variables were not used by the project:",
                    "      UNUSED"
                },
                @"D:\Work\App",
                @"D:\Work\App");

            Assert.That(diagnostics, Is.Empty);
        }

        [Test]
        public void Parse_UnrelatedOutput_IsSkipped()
        {
            List<CMakeDiagnostic> diagnostics = CMakeDiagnosticParser.Parse(
                new[]
                {
                    "    [1/2] Building CXX object CMakeFiles/App.dir/src/calc.cpp.obj",
                    "    -- Configuring done (0.4s)",
                    string.Empty
                },
                @"D:\Work\App",
                @"D:\Work\App");

            Assert.That(diagnostics, Is.Empty);
        }
    }
}
