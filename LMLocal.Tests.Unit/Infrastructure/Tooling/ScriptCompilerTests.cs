using System.Collections.Generic;
using System.IO;
using System.Linq;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>
    /// Tests of <see cref="ScriptCompiler"/>: the script image, the error lines and the language features a script relies on.
    /// </summary>
    [TestFixture]
    public class ScriptCompilerTests
    {
        private static ScriptCompiler CreateCompiler()
        {
            return new ScriptCompiler();
        }

        /// <summary>
        /// Language features that need the polyfills of LMLocal.ScriptHost: they only compile when the host assembly is found.
        /// </summary>
        private static void RequireScriptHost(ScriptCompiler compiler)
        {
            if (compiler.ScriptHostAssemblyPath == null)
                Assert.Ignore("LMLocal.ScriptHost.exe was not found next to the test assembly; the polyfills of the script host are required.");
        }

        [Test]
        public void Compile_SimpleScript_Succeeds()
        {
            var compiler = CreateCompiler();

            ScriptCompilationResult result = compiler.Compile("var numbers = new[] { 3, 1, 2 };\nConsole.WriteLine(numbers.Length);");

            Assert.That(result.Success, Is.True, Describe(result));
            Assert.That(result.AssemblyImage, Is.Not.Null);
            Assert.That(result.AssemblyImage.Length, Is.GreaterThan(0));
        }

        [Test]
        public void Compile_CreatesPdb()
        {
            var compiler = CreateCompiler();

            ScriptCompilationResult result = compiler.Compile("Console.WriteLine(1);");

            Assert.That(result.Success, Is.True, Describe(result));
            Assert.That(result.PdbImage, Is.Not.Null);
            Assert.That(result.PdbImage.Length, Is.GreaterThan(0));
        }

        [Test]
        public void Compile_Error_ReportsLineOfScriptCode()
        {
            var compiler = CreateCompiler();

            ScriptCompilationResult result = compiler.Compile("var a = 1;\nvar b = \"x\";\nint c = b;");

            Assert.That(result.Success, Is.False);
            Assert.That(result.Errors, Is.Not.Empty);
            Assert.That(result.Errors[0].Line, Is.EqualTo(3));
        }

        [Test]
        public void Compile_ScriptDirective_IsAnError()
        {
            var compiler = CreateCompiler();

            ScriptCompilationResult result = compiler.Compile("#r \"System.Windows.Forms.dll\"\nConsole.WriteLine(1);");

            Assert.That(result.Success, Is.False);
            Assert.That(result.Errors, Is.Not.Empty);
        }

        [Test]
        public void Compile_CodeLongerThanLimit_IsRejectedBeforeCompiling()
        {
            var compiler = CreateCompiler();

            ScriptCompilationResult result = compiler.Compile(new string('a', ScriptCompiler.MaxCodeLength + 1));

            Assert.That(result.Success, Is.False);
            Assert.That(result.Errors.Single().Id, Is.EqualTo("SC001"));
        }

        [Test]
        public void Compile_EmptyCode_IsRejectedByTheCompiler()
        {
            var compiler = CreateCompiler();

            ScriptCompilationResult result = compiler.Compile(string.Empty);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Errors.Any(e => e.Message.IndexOf("Main", System.StringComparison.OrdinalIgnoreCase) >= 0), Is.True, Describe(result));
        }

        [Test]
        public void Compile_ArraySlice_Succeeds()
        {
            var compiler = CreateCompiler();
            RequireScriptHost(compiler);

            ScriptCompilationResult result = compiler.Compile("var items = new[] { 1, 2, 3, 4 };\nvar slice = items[1..3];\nConsole.WriteLine(slice.Length);");

            Assert.That(result.Success, Is.True, Describe(result));
        }

        [Test]
        public void Compile_ArraySlicePolyfill_IsNotCallableByName()
        {
            var compiler = CreateCompiler();
            RequireScriptHost(compiler);

            ScriptCompilationResult result = compiler.Compile("var a = System.Runtime.CompilerServices.RuntimeHelpers.GetSubArray(new[] { 1 }, 0..1);");

            Assert.That(new ScriptAllowListChecker().Check(result), Is.Not.Empty);
        }

        [Test]
        public void Compile_IndexFromEnd_Succeeds()
        {
            var compiler = CreateCompiler();

            ScriptCompilationResult result = compiler.Compile("var list = new List<int> { 1, 2, 3 };\nConsole.WriteLine(list[^1]);");

            Assert.That(result.Success, Is.True, Describe(result));
        }

        [Test]
        public void Compile_RecordFromPolyfill_Succeeds()
        {
            var compiler = CreateCompiler();
            RequireScriptHost(compiler);

            ScriptCompilationResult result = compiler.Compile("var item = new Item(\"a\");\nConsole.WriteLine(item.Name);\n\nrecord Item(string Name);");

            Assert.That(result.Success, Is.True, Describe(result));
        }

        [Test]
        public void Compile_OperatorsFromPolyfill_Succeeds()
        {
            var compiler = CreateCompiler();
            RequireScriptHost(compiler);

            const string code =
                "var items = new[] { \"a\", \"bb\", \"ccc\" };\n" +
                "var longest = items.MaxBy(i => i.Length);\n" +
                "var distinct = items.DistinctBy(i => i.Length).ToList();\n" +
                "var chunks = items.Chunk(2).ToList();\n" +
                "Console.WriteLine(longest + distinct.Count + chunks.Count);";

            ScriptCompilationResult result = compiler.Compile(code);

            Assert.That(result.Success, Is.True, Describe(result));
        }

        [Test]
        public void Compile_ScriptApi_IsAvailableThroughGlobalUsings()
        {
            var compiler = CreateCompiler();
            RequireScriptHost(compiler);

            ScriptCompilationResult result = compiler.Compile("Scratch.WriteAllText(\"a.txt\", \"x\");\nConsole.WriteLine(Json.Parse(\"{\\\"a\\\":1}\").ToString());");

            Assert.That(result.Success, Is.True, Describe(result));
        }

        [Test]
        public void Compile_PrefersNewtonsoftNextToScriptHost()
        {
            var compiler = CreateCompiler();
            RequireScriptHost(compiler);

            string expectedPath = Path.Combine(Path.GetDirectoryName(compiler.ScriptHostAssemblyPath), "Newtonsoft.Json.dll");
            if (!File.Exists(expectedPath))
                Assert.Ignore("Newtonsoft.Json.dll was not found next to LMLocal.ScriptHost.exe.");

            string resolved = ScriptCompiler.ResolveNewtonsoftAssemblyPath(compiler.ScriptHostAssemblyPath);
            Assert.That(resolved, Is.EqualTo(expectedPath).IgnoreCase);

            ScriptCompilationResult result = compiler.Compile("Console.WriteLine(Json.Parse(\"{\\\"a\\\":1}\"));");
            Assert.That(result.Success, Is.True, Describe(result));
        }

        [Test]
        public void Compile_TwoCompilations_DoNotShareState()
        {
            var compiler = CreateCompiler();

            var first = compiler.Compile("int a = 1;");
            var second = compiler.Compile("string a = \"x\";");

            Assert.That(first.Success, Is.True, Describe(first));
            Assert.That(second.Success, Is.True, Describe(second));
            Assert.That(first.AssemblyImage, Is.Not.EqualTo(second.AssemblyImage));
        }

        private static string Describe(ScriptCompilationResult result)
        {
            if (result == null)
                return "the compilation result is null";

            if (result.Errors == null || result.Errors.Count == 0)
                return "no errors";

            return string.Join("; ", result.Errors.Select(e => "line " + e.Line + " " + e.Id + ": " + e.Message));
        }
    }
}
