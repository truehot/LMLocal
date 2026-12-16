using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>Tests of the header of a saved script: the parser of the initial <c>///</c> block and the check of the values a call passes.</summary>
    [TestFixture]
    public class ScriptMetadataTests
    {
        [Test]
        public void OneLineSummary_IsRead()
        {
            ScriptHeader header = ScriptMetadataParser.Read("/// <summary>Counts lines.</summary>\nConsole.WriteLine(1);");

            Assert.That(header.HasMetadata, Is.True);
            Assert.That(header.Metadata.Summary, Is.EqualTo("Counts lines."));
            Assert.That(header.Metadata.Parameters, Is.Empty);
            Assert.That(header.Metadata.DescribeSignature(), Is.EqualTo("no arguments"));
            Assert.That(header.Metadata.FirstLine, Is.EqualTo(1));
            Assert.That(header.Error, Is.Null);
        }

        [Test]
        public void MultiLineSummaryAndParameter_AreCollapsedToOneLine()
        {
            const string code =
                "/// <summary>Counts the lines of a file\n/// that contain a text.</summary>\n" +
                "/// <param name=\"file\" type=\"solution-path\">Path relative to\n/// the solution root.</param>\n" +
                "Console.WriteLine(1);";

            ScriptHeader header = ScriptMetadataParser.Read(code);

            Assert.That(header.Metadata.Summary, Is.EqualTo("Counts the lines of a file that contain a text."));
            ScriptParameter parameter = header.Metadata.Parameters.Single();
            Assert.That(parameter.Name, Is.EqualTo("file"));
            Assert.That(parameter.Type, Is.EqualTo(ScriptParameterTypes.SolutionPath));
            Assert.That(parameter.Required, Is.True);
            Assert.That(parameter.Description, Is.EqualTo("Path relative to the solution root."));
        }

        [Test]
        public void BomAndEmptyLinesBeforeTheHeader_AreSkipped()
        {
            ScriptHeader header = ScriptMetadataParser.Read("\uFEFF\r\n\r\n/// <summary>Counts lines.</summary>\r\nConsole.WriteLine(1);");

            Assert.That(header.HasMetadata, Is.True);
            Assert.That(header.Metadata.FirstLine, Is.EqualTo(3));
        }

        [Test]
        public void CrLfAndLf_GiveTheSameHeader()
        {
            const string body = "/// <summary>Counts lines.</summary>\n/// <param name=\"text\" default=\"TODO\">Text.</param>\nConsole.WriteLine(1);";

            ScriptHeader lf = ScriptMetadataParser.Read(body);
            ScriptHeader crlf = ScriptMetadataParser.Read(body.Replace("\n", "\r\n"));

            Assert.That(lf.Error, Is.Null);
            Assert.That(crlf.Error, Is.Null);
            Assert.That(crlf.Metadata.Summary, Is.EqualTo(lf.Metadata.Summary));
            Assert.That(crlf.Metadata.Parameters.Single().Default, Is.EqualTo("TODO"));
        }

        [Test]
        public void XmlEscaping_IsDecoded()
        {
            ScriptHeader header = ScriptMetadataParser.Read("/// <summary>Counts a &lt; b &amp;&amp; c.</summary>\nConsole.WriteLine(1);");

            Assert.That(header.Error, Is.Null);
            Assert.That(header.Metadata.Summary, Is.EqualTo("Counts a < b && c."));
        }

        [Test]
        public void Example_KeepsSpacesInsideAnArgumentAndFillsTheDefaults()
        {
            const string code =
                "/// <summary>Counts lines.</summary>\n" +
                "/// <param name=\"file\" type=\"solution-path\">Path.</param>\n" +
                "/// <param name=\"text\" default=\"TODO\">Text.</param>\n" +
                "/// <example><arg>README.md</arg><arg>known issues</arg></example>\n" +
                "/// <example><arg>src/Program.cs</arg></example>\n" +
                "Console.WriteLine(1);";

            ScriptHeader header = ScriptMetadataParser.Read(code);

            Assert.That(header.Error, Is.Null);
            Assert.That(header.Metadata.Examples.Count, Is.EqualTo(2));
            Assert.That(header.Metadata.Examples[0].Args, Is.EqualTo(new[] { "README.md", "known issues" }));

            var values = new List<string>();
            Assert.That(ScriptArguments.TryBind(header.Metadata, header.Metadata.Examples[1].Args, out values, out string error), Is.True, error);
            Assert.That(values, Is.EqualTo(new[] { "src/Program.cs", "TODO" }), "a default fills the position the example leaves out");
        }

        [Test]
        public void Example_KeepsLeadingAndTrailingSpacesOfAnArgument()
        {
            const string code =
                "/// <summary>Counts lines.</summary>\n" +
                "/// <param name=\"text\">Text.</param>\n" +
                "/// <example><arg>  padded </arg></example>\n" +
                "Console.WriteLine(1);";

            ScriptHeader header = ScriptMetadataParser.Read(code);

            Assert.That(header.Error, Is.Null);
            Assert.That(header.Metadata.Examples.Single().Args, Is.EqualTo(new[] { "  padded " }), "an example passes each value as a run does");
        }

        [Test]
        public void EmptyDefaultOfAnOptionalParameter_IsKept()
        {
            ScriptHeader header = ScriptMetadataParser.Read("/// <summary>Counts lines.</summary>\n/// <param name=\"text\" required=\"false\" default=\"\">Text.</param>\nConsole.WriteLine(1);");

            Assert.That(header.Error, Is.Null);
            ScriptParameter parameter = header.Metadata.Parameters.Single();
            Assert.That(parameter.Required, Is.False);
            Assert.That(parameter.HasDefault, Is.True);
            Assert.That(parameter.Default, Is.Empty);
        }

        [Test]
        public void DuplicateNames_AreRejected()
        {
            ScriptHeader header = ScriptMetadataParser.Read(
                "/// <summary>Counts.</summary>\n/// <param name=\"a\">A.</param>\n/// <param name=\"a\" default=\"1\">A.</param>\nConsole.WriteLine(1);");

            Assert.That(header.HasMetadata, Is.False);
            Assert.That(header.Error, Does.Contain("declared twice"));
            Assert.That(header.ErrorLine, Is.EqualTo(3));
        }

        [Test]
        public void RequiredParameterAfterAnOptionalOne_IsRejected()
        {
            ScriptHeader header = ScriptMetadataParser.Read(
                "/// <summary>Counts.</summary>\n/// <param name=\"a\" default=\"1\">A.</param>\n/// <param name=\"b\">B.</param>\nConsole.WriteLine(1);");

            Assert.That(header.Error, Does.Contain("follows the optional"));
        }

        [Test]
        public void OptionalParameterWithoutDefault_IsRejected()
        {
            ScriptHeader header = ScriptMetadataParser.Read(
                "/// <summary>Counts.</summary>\n/// <param name=\"a\" required=\"false\">A.</param>\nConsole.WriteLine(1);");

            Assert.That(header.Error, Does.Contain("no default"));
        }

        [Test]
        public void RequiredParameterWithDefault_IsRejected()
        {
            ScriptHeader header = ScriptMetadataParser.Read(
                "/// <summary>Counts.</summary>\n/// <param name=\"a\" required=\"true\" default=\"1\">A.</param>\nConsole.WriteLine(1);");

            Assert.That(header.Error, Does.Contain("also has a default"));
        }

        [TestCase("integer", "abc", true)]
        [TestCase("integer", "42", false)]
        [TestCase("boolean", "yes", true)]
        [TestCase("boolean", "TRUE", false)]
        [TestCase("solution-path", "src/Program.cs", false)]
        [TestCase("solution-path", "../outside.cs", true)]
        [TestCase("solution-path", "C:/outside.cs", true)]
        [TestCase("files-path", "bench:results.csv", false)]
        [TestCase("files-path", "results.csv", true)]
        [TestCase("scratch-name", "groups.txt", false)]
        [TestCase("scratch-name", "sub/groups.txt", true)]
        [TestCase("glob", "src/**/*.cs", false)]
        [TestCase("glob", "/abs/*.cs", true)]
        [TestCase("glob", "bench:*.csv", false)]
        [TestCase("glob", "bench:2026/**/*.jsonl", false)]
        [TestCase("glob", "C:/abs/*.cs", true)]
        [TestCase("glob", "bench:../*.csv", true)]
        public void DefaultValueOfTheDeclaredType_IsChecked(string type, string value, bool rejected)
        {
            ScriptHeader header = ScriptMetadataParser.Read(
                "/// <summary>Counts.</summary>\n/// <param name=\"a\" type=\"" + type + "\" default=\"" + value + "\">A.</param>\nConsole.WriteLine(1);");

            Assert.That(header.Error == null, Is.EqualTo(!rejected), header.Error);
        }

        [Test]
        public void UnknownParameterType_ListsTheAllowedOnes()
        {
            ScriptHeader header = ScriptMetadataParser.Read(
                "/// <summary>Counts.</summary>\n/// <param name=\"a\" type=\"number\">A.</param>\nConsole.WriteLine(1);");

            Assert.That(header.Error, Does.Contain("integer"));
            Assert.That(header.Error, Does.Contain("solution-path"));
        }

        [Test]
        public void UnknownElement_IsRejected()
        {
            ScriptHeader header = ScriptMetadataParser.Read("/// <summary>Counts.</summary>\n/// <parm name=\"a\">A.</parm>\nConsole.WriteLine(1);");

            Assert.That(header.Error, Does.Contain("Unknown element"));
            Assert.That(header.ErrorLine, Is.EqualTo(2));
        }

        [Test]
        public void BrokenXml_ReportsItsLine()
        {
            ScriptHeader header = ScriptMetadataParser.Read("/// <summary>Counts.\nConsole.WriteLine(1);");

            Assert.That(header.Error, Does.Contain("not valid XML"));
            Assert.That(header.ErrorLine, Is.EqualTo(1));
        }

        [Test]
        public void DoctypeInTheHeader_IsRefused()
        {
            ScriptHeader header = ScriptMetadataParser.Read(
                "/// <summary>Counts.</summary>\n/// <!DOCTYPE header [<!ENTITY e SYSTEM \"file:///c:/windows/win.ini\">]>\n/// <returns>&e;</returns>\nConsole.WriteLine(1);");

            Assert.That(header.HasMetadata, Is.False);
            Assert.That(header.Error, Is.Not.Null);
        }

        [Test]
        public void HeaderOverTheSizeLimit_IsReported()
        {
            var code = new StringBuilder("/// <summary>Counts.</summary>\n");
            for (int i = 0; i < 400; i++)
                code.Append("/// <param name=\"p").Append(i).Append("\" default=\"1\">A paragraph that makes the header long.</param>\n");

            ScriptHeader header = ScriptMetadataParser.Read(code.ToString());

            Assert.That(header.HasMetadata, Is.False);
            Assert.That(header.Error, Does.Contain("longer than"));
            Assert.That(header.ErrorLine, Is.EqualTo(1));
        }

        [Test]
        public void FileWithoutAHeader_UsesTheFirstPlainComment()
        {
            ScriptHeader header = ScriptMetadataParser.Read("// Counts lines\n// second line\nConsole.WriteLine(1);");

            Assert.That(header.HasMetadata, Is.False);
            Assert.That(header.Error, Is.Null);
            Assert.That(header.Summary, Is.EqualTo("Counts lines"));
        }

        [Test]
        public void CommentBeforeTheHeaderBlock_MeansNoMetadata()
        {
            ScriptHeader header = ScriptMetadataParser.Read("// Counts lines\n/// <summary>Counts lines.</summary>\nConsole.WriteLine(1);");

            Assert.That(header.HasMetadata, Is.False);
            Assert.That(header.Summary, Is.EqualTo("Counts lines"));
        }

        [Test]
        public void SummaryWithoutAHeader_IsCutToOneLineOfTheLimit()
        {
            string longText = new string('x', 300);

            string summary = ScriptMetadataParser.CollapseSummary("a\n\n b   c " + longText, ScriptLibrary.MaxSummaryChars);

            Assert.That(summary, Does.StartWith("a b c "));
            Assert.That(summary.Length, Is.EqualTo(ScriptLibrary.MaxSummaryChars));
            Assert.That(summary, Does.EndWith("..."));
        }

        [Test]
        public void HeaderLines_DoNotShiftTheCompilerLineNumbers()
        {
            const string code =
                "/// <summary>Counts lines.</summary>\n" +
                "/// <param name=\"file\" type=\"solution-path\">Path.</param>\n" +
                "\n" +
                "var value = ;\n";

            ScriptCompilationResult result = new ScriptCompiler().Compile(code);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Errors.Any(error => error.Line == 4), Is.True, "the header stays in place, so line 4 is still the broken one");
        }

        [Test]
        public void Values_KeepSpacesAndEmptyStringsAndFillDefaults()
        {
            ScriptHeader header = ScriptMetadataParser.Read(
                "/// <summary>Counts.</summary>\n" +
                "/// <param name=\"a\" default=\"x\">A.</param>\n" +
                "/// <param name=\"b\" default=\"y\">B.</param>\n" +
                "/// <param name=\"c\" default=\"z\">C.</param>\n" +
                "Console.WriteLine(1);");

            var values = new List<string>();
            Assert.That(ScriptArguments.TryBind(header.Metadata, new[] { " padded ", string.Empty }, out values, out string error), Is.True, error);

            Assert.That(values, Is.EqualTo(new[] { " padded ", string.Empty, "z" }));
        }

        [Test]
        public void MissingRequiredValue_NamesItsPositionAndTheSignature()
        {
            ScriptHeader header = ScriptMetadataParser.Read(
                "/// <summary>Counts.</summary>\n/// <param name=\"file\" type=\"solution-path\">Path.</param>\n/// <param name=\"count\" type=\"integer\">Count.</param>\nConsole.WriteLine(1);");

            var values = new List<string>();
            Assert.That(ScriptArguments.TryBind(header.Metadata, new[] { "README.md" }, out values, out string error), Is.False);

            Assert.That(error, Does.Contain("Argument 1 ('count')"));
            Assert.That(error, Does.Contain("integer"));
            Assert.That(error, Does.Contain("file: solution-path"));
        }

        [Test]
        public void TooManyValues_AreRejected()
        {
            ScriptHeader header = ScriptMetadataParser.Read("/// <summary>Counts.</summary>\nConsole.WriteLine(1);");

            var values = new List<string>();
            Assert.That(ScriptArguments.TryBind(header.Metadata, new[] { "extra" }, out values, out string error), Is.False);
            Assert.That(error, Does.Contain("takes no arguments"));
        }

        [Test]
        public void NullValue_IsRejected()
        {
            ScriptHeader header = ScriptMetadataParser.Read("/// <summary>Counts.</summary>\n/// <param name=\"a\">A.</param>\nConsole.WriteLine(1);");

            var values = new List<string>();
            Assert.That(ScriptArguments.TryBind(header.Metadata, new string[] { null }, out values, out string error), Is.False);
            Assert.That(error, Does.Contain("is null"));
        }

        [Test]
        public void IntegerIsCheckedIndependentlyOfTheLocale()
        {
            Assert.That(ScriptArguments.ValidateValue(ScriptParameterTypes.Integer, "42"), Is.Null);
            Assert.That(ScriptArguments.ValidateValue(ScriptParameterTypes.Integer, "4,2"), Is.Not.Null);
            Assert.That(ScriptArguments.ValidateValue(ScriptParameterTypes.Integer, "1 000"), Is.Not.Null);
        }

        [Test]
        public void ThirtyTwoParameters_AreAcceptedAndMoreAreRejected()
        {
            var code = new StringBuilder("/// <summary>Counts.</summary>\n");
            for (int i = 0; i < ScriptArguments.MaxCount; i++)
                code.Append("/// <param name=\"p").Append(i).Append("\" default=\"1\">A.</param>\n");

            ScriptHeader accepted = ScriptMetadataParser.Read(code.ToString() + "Console.WriteLine(1);");
            ScriptHeader rejected = ScriptMetadataParser.Read(code + "/// <param name=\"p32\" default=\"1\">A.</param>\nConsole.WriteLine(1);");

            Assert.That(accepted.Error, Is.Null);
            Assert.That(accepted.Metadata.Parameters.Count, Is.EqualTo(ScriptArguments.MaxCount));
            Assert.That(rejected.Error, Does.Contain(ScriptArguments.MaxCount.ToString()));
        }
    }
}
