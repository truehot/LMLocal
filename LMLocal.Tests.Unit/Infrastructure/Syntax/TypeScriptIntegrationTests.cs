using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using LMLocal.Infrastructure.Syntax;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.NodeJs;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Python;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Syntax
{
    /// <summary>Real Node and the real TypeScript parser of Visual Studio; skipped when they are not installed.</summary>
    [TestFixture]
    public class TypeScriptIntegrationTests
    {
        private TypeScriptSyntaxChecker _tsChecker;
        private TypeScriptSyntaxChecker _tsxChecker;

        [SetUp]
        public void SetUp()
        {
            string ideDirectory = FindVisualStudioIdeDirectory();
            if (ideDirectory == null)
                Assert.Ignore("Visual Studio was not found on this machine.");

            var locator = new TypeScriptToolLocator(() => new[] { ideDirectory });
            if (!locator.TryLocate(out _, out _))
                Assert.Ignore("The JavaScript and TypeScript language support component of Visual Studio is not installed.");

            _tsChecker = new TypeScriptSyntaxChecker(false, locator, new ToolProcessRunner());
            _tsxChecker = new TypeScriptSyntaxChecker(true, locator, new ToolProcessRunner());
        }

        [Test]
        public void IsSyntaxValid_ValidTsFile_Passes()
        {
            const string source =
                "import { readFileSync } from \"fs\";\n\ninterface Options { name: string; }\n\n" +
                "export function greet(options: Options): string {\n  return `hello ${options.name}`;\n}\n";

            AssertValid(_tsChecker, source);
        }

        [Test]
        public void IsSyntaxValid_ValidTsxFile_Passes()
        {
            const string source = "const element = <span className=\"x\">hi</span>;\n";

            AssertValid(_tsxChecker, source);
        }

        [Test]
        public void IsSyntaxValid_UnknownTypeAndMissingModule_Pass()
        {
            const string source = "import { missing } from \"./no-such-module\";\nconst value: UnknownType = missing;\n";

            AssertValid(_tsChecker, source);
        }

        [Test]
        public void IsSyntaxValid_UnclosedParenthesis_ReportsTheLine()
        {
            Assert.That(_tsChecker.IsSyntaxValid("let y = (1;\n", out List<SyntaxError> errors), Is.False);
            Assert.That(errors.Count, Is.GreaterThan(0));
            Assert.That(errors[0].Id, Does.StartWith("TS"));
            Assert.That(errors[0].StartLine, Is.EqualTo(1));
            Assert.That(errors[0].Message, Does.StartWith("Line 1, col "));
        }

        [Test]
        public void IsSyntaxValid_UnclosedString_ReportsTheLine()
        {
            const string source = "const ok = 1;\nconst broken = \"abc;\nconst next = 2;\n";

            Assert.That(_tsChecker.IsSyntaxValid(source, out List<SyntaxError> errors), Is.False);
            Assert.That(errors[0].StartLine, Is.EqualTo(2));
        }

        [Test]
        public void IsSyntaxValid_UnclosedJsxTagInTsx_ReportsTheLine()
        {
            const string source = "const element = (\n  <div>\n    <span>hi\n  </div>\n);\n";

            Assert.That(_tsxChecker.IsSyntaxValid(source, out List<SyntaxError> errors), Is.False);
            SyntaxError unclosed = errors.Find(error => error.Message.IndexOf("closing tag", StringComparison.OrdinalIgnoreCase) >= 0);
            Assert.That(unclosed, Is.Not.Null, Describe(errors));
            Assert.That(unclosed.StartLine, Is.EqualTo(3), Describe(errors));
        }

        [TestCase("import d from './a.json' with { type: 'json' };")]
        [TestCase("import d from './a.json' /* c */ with /* d */ { type: 'json' };")]
        [TestCase("import d from './a.json' // c\n  with { type: 'json' };")]
        [TestCase("import './d.css' with { type: 'css' };\nexport * from './q' with { type: 'json', };")]
        [TestCase("import defer * as ns from './m';")]
        [TestCase("import /* c */ defer /* d */ * as ns from './m';")]
        [TestCase("import defer from './m';")]
        [TestCase("type A = import('p', /* c */ { with: { 'resolution-mode': 'import' } }).A;")]
        [TestCase("let m: typeof import('./a.json', {\n  with: { type: 'json' },\n});")]
        [TestCase("const lazy = import('./a.json', { with: { type: 'json' } });")]
        [TestCase("import a from 'a' with { type: 'json' }\nimport defer * as b from 'b'\nimport c from 'c' with { type: 'json' }")]
        [TestCase("import { \"x-y\" as x } from './m';\nexport { x as \"x-y\" };")]
        [TestCase("import d, { type 'a b' as T, y, 'c' as c } from './m' with { type: 'json' };")]
        [TestCase("export { 'a' as 'b', default as 'c;}d' } from './m';")]
        [TestCase("export * as 'n-s' from './m';")]
        [TestCase("import { /* c */ 'x' /* d */ as x } from './m';")]
        [TestCase("import { 'a\\u0062\\n' as x } from './m';")]
        [TestCase("export { 'a' } from './m';")]
        [TestCase("export { x as 'y' }")]
        public void IsSyntaxValid_NewerImportSyntax_Passes(string source)
        {
            AssertValid(_tsChecker, source);
        }

        [TestCase("import d from './a.json' with { type: };", 1, 39)]
        [TestCase("import d from './a.json' with { type 'json' };", 1, 38)]
        [TestCase("type A = import('p', { with: { 'resolution-mode': } }).A;", 1, 51)]
        [TestCase("import defer * as from './m';", 1, 24)]
        [TestCase("import { 'x-y' as } from './m';", 1, 19)]
        [TestCase("import { 'x-y' } from './m';", 1, 10)]
        [TestCase("export { x as 'x-y' }; let y = (1;", 1, 34)]
        [TestCase("import { 'a\\xZZ' as x } from './m';", 1, 14)]
        [TestCase("export { x as '\\u12' };", 1, 20)]
        [TestCase("export * as '\\u12' from './m';", 1, 18)]
        [TestCase("export { 'x-y' };", 1, 10)]
        [TestCase("export { 'a' as b };", 1, 10)]
        [TestCase("export { x as 'y', 'z' as w };", 1, 20)]
        [TestCase("import d from './a.json' with { type: 'json' }; let y = (1;", 1, 59)]
        [TestCase("import a from 'a' with { type: 'json' };\nimport b from 'b' with { type: 'json' }; let y = (1;", 2, 52)]
        [TestCase("let m: typeof import('./a.json', {\n  with: { type: 'json' },\n});\nlet y = (1;", 4, 11)]
        public void IsSyntaxValid_ErrorNearNewerImportSyntax_ReportsTheSourcePosition(string source, int line, int column)
        {
            Assert.That(_tsChecker.IsSyntaxValid(source, out List<SyntaxError> errors), Is.False);
            Assert.That(errors[0].StartLine, Is.EqualTo(line), Describe(errors));
            Assert.That(errors[0].StartColumn, Is.EqualTo(column), Describe(errors));
        }

        [Test]
        public void IsSyntaxValid_ErrorAfterADeepExpression_IsReported()
        {
            string source = "let y = (a" + string.Concat(Enumerable.Repeat(".b", 4000)) + ";";

            Assert.That(_tsChecker.IsSyntaxValid(source, out List<SyntaxError> errors), Is.False);
            Assert.That(errors[0].StartColumn, Is.EqualTo(source.Length), Describe(errors));
        }

        [Test]
        public void IsSyntaxValid_CyrillicDoesNotShiftTheReportedPosition()
        {
            const string source = "const s = \"привет\"; let y = (1;\n";

            Assert.That(_tsChecker.IsSyntaxValid(source, out List<SyntaxError> errors), Is.False);
            Assert.That(errors[0].StartLine, Is.EqualTo(1));
            Assert.That(errors[0].StartColumn, Is.EqualTo(31), Describe(errors));
        }

        /// <summary>Accepts the source and then finds an error in a line added to it, so a failed run, which also accepts the source, does not pass the test.</summary>
        private static void AssertValid(TypeScriptSyntaxChecker checker, string source)
        {
            Assert.That(checker.IsSyntaxValid(source, out List<SyntaxError> errors), Is.True, Describe(errors));
            Assert.That(errors, Is.Empty);

            string broken = source + "\nlet y = (1;";
            Assert.That(checker.IsSyntaxValid(broken, out errors), Is.False, "the check did not run for this source");
            Assert.That(errors[0].StartLine, Is.EqualTo(broken.Split('\n').Length), Describe(errors));
        }

        private static string Describe(List<SyntaxError> errors)
        {
            return string.Join("; ", errors.ConvertAll(error => error.Id + " " + error.Message));
        }

        /// <summary>Folder of the newest Visual Studio installation, found through vswhere.exe; null when it is not installed.</summary>
        private static string FindVisualStudioIdeDirectory()
        {
            string vsWhere = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft Visual Studio\Installer\vswhere.exe");
            if (!File.Exists(vsWhere))
                return null;

            var startInfo = new ProcessStartInfo
            {
                FileName = vsWhere,
                Arguments = "-latest -products * -property installationPath",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true
            };

            using (var process = new Process { StartInfo = startInfo })
            {
                try
                {
                    if (!process.Start())
                        return null;

                    string output = process.StandardOutput.ReadToEnd();
                    if (!process.WaitForExit(30000))
                        return null;

                    string path = output.Trim();
                    return path.Length == 0 ? null : Path.Combine(path, "Common7", "IDE");
                }
                catch (Exception)
                {
                    return null;
                }
            }
        }
    }
}
