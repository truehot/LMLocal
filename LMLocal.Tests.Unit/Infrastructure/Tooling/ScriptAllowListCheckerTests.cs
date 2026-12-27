using System.Collections.Generic;
using System.Linq;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>
    /// Tests of <see cref="ScriptAllowListChecker"/>: every documented escape is reported, and ordinary data processing passes.
    /// </summary>
    [TestFixture]
    public class ScriptAllowListCheckerTests
    {
        private static readonly ScriptCompiler Compiler = new ScriptCompiler();
        private static readonly ScriptAllowListChecker Checker = new ScriptAllowListChecker();

        private static IReadOnlyList<ScriptNotAllowed> Check(string code)
        {
            ScriptCompilationResult compilation = Compiler.Compile(code);

            if (!compilation.Success)
            {
                Assert.Fail("The script does not compile: " + string.Join("; ", compilation.Errors.Select(e => "line " + e.Line + ": " + e.Message)));
            }

            return Checker.Check(compilation);
        }

        private static void AssertNotAllowed(string code, string expectedSymbolPart)
        {
            IReadOnlyList<ScriptNotAllowed> violations = Check(code);

            Assert.That(violations, Is.Not.Empty, "the code was accepted: " + code);
            Assert.That(
                violations.Any(v => v.Symbol.IndexOf(expectedSymbolPart, System.StringComparison.Ordinal) >= 0),
                Is.True,
                "expected '" + expectedSymbolPart + "' but found: " + string.Join("; ", violations.Select(v => v.Line + ":" + v.Symbol)));
        }

        [Test]
        public void Check_VariableOfDeniedType_IsNotAllowed()
        {
            AssertNotAllowed("System.IO.FileInfo info = null;\nConsole.WriteLine(info == null);", "System.IO.FileInfo");
        }

        [Test]
        public void Check_DeniedTypeInsideLambdaSignature_IsNotAllowed()
        {
            AssertNotAllowed("Func<System.IO.DirectoryInfo, bool> check = d => d.Exists;\nConsole.WriteLine(check != null);", "System.IO.DirectoryInfo");
        }

        [Test]
        public void Check_UsingStatementOnDeniedStream_IsNotAllowed()
        {
            AssertNotAllowed("using (var stream = System.IO.File.OpenRead(\"x.txt\")) { Console.WriteLine(stream.Length); }", "System.IO");
        }

        [Test]
        public void Check_FileDelete_IsNotAllowed()
        {
            AssertNotAllowed("System.IO.File.Delete(\"x.txt\");", "System.IO.File.Delete");
        }

        [Test]
        public void Check_ObjectGetType_IsNotAllowed()
        {
            AssertNotAllowed("var value = 1;\nvar type = value.GetType();", "System.Object.GetType");
        }

        [Test]
        public void Check_TypeGetType_IsNotAllowed()
        {
            AssertNotAllowed("var type = System.Type.GetType(\"System.String\");", "System.Type");
        }

        [Test]
        public void Check_Activator_IsNotAllowed()
        {
            AssertNotAllowed("var instance = System.Activator.CreateInstance(typeof(object), null);", "System.Activator");
        }

        [Test]
        public void Check_Dynamic_IsNotAllowed()
        {
            AssertNotAllowed("dynamic value = 1;\nConsole.WriteLine(value);", "dynamic");
        }

        [Test]
        public void Check_DllImportExtern_IsNotAllowed()
        {
            AssertNotAllowed(
                "Console.WriteLine(1);\nclass Native { [System.Runtime.InteropServices.DllImport(\"kernel32\")] public static extern int GetTickCount(); }",
                "extern");
        }

        [Test]
        public void Check_ForeignTypeAsGenericArgument_IsNotAllowed()
        {
            AssertNotAllowed("var files = new List<System.IO.FileInfo>();\nConsole.WriteLine(files.Count);", "System.IO.FileInfo");
        }

        [Test]
        public void Check_JsonToObject_IsNotAllowed()
        {
            AssertNotAllowed("var value = Newtonsoft.Json.Linq.JToken.Parse(\"{}\").ToObject<string>();", "ToObject");
        }

        [Test]
        public void Check_JsonConvert_IsNotAllowed()
        {
            AssertNotAllowed("var value = Newtonsoft.Json.JsonConvert.DeserializeObject<int>(\"1\");", "Newtonsoft.Json.JsonConvert");
        }

        [Test]
        public void Check_JsonTokenParse_IsNotAllowed()
        {
            AssertNotAllowed("var value = Newtonsoft.Json.Linq.JToken.Parse(\"{}\");", "Newtonsoft.Json.Linq.JToken.Parse");
        }

        [Test]
        public void Check_XmlLoad_IsNotAllowed()
        {
            AssertNotAllowed("var document = System.Xml.Linq.XDocument.Load(\"x.xml\");", "System.Xml.Linq.XDocument.Load");
        }

        [Test]
        public void Check_EnvironmentVariable_IsNotAllowed()
        {
            AssertNotAllowed("var value = System.Environment.GetEnvironmentVariable(\"PATH\");", "System.Environment.GetEnvironmentVariable");
        }

        [Test]
        public void Check_TempPath_IsNotAllowed()
        {
            AssertNotAllowed("var path = System.IO.Path.GetTempPath();", "System.IO.Path.GetTempPath");
        }

        [Test]
        public void Check_FullPath_IsNotAllowed()
        {
            AssertNotAllowed("var path = System.IO.Path.GetFullPath(\"a\");", "System.IO.Path.GetFullPath");
        }

        [Test]
        public void Check_ArrayCreateInstance_IsNotAllowed()
        {
            AssertNotAllowed("var array = System.Array.CreateInstance(typeof(int), 1);", "System.Array.CreateInstance");
        }

        [Test]
        public void Check_InferredDeniedTypeArgumentOfAllowedMethod_IsNotAllowed()
        {
            AssertNotAllowed("var files = Enumerable.Empty<System.IO.FileInfo>();\nConsole.WriteLine(files.Count());", "Enumerable.Count");
        }

        [Test]
        public void Check_MakeRef_IsNotAllowed()
        {
            AssertNotAllowed("int x = 1;\nTypedReference r = __makeref(x);", "System.TypedReference");
        }

        [Test]
        public void Check_ArgList_IsNotAllowed()
        {
            AssertNotAllowed(
                "C.M(__arglist(1, 2));\nclass C { public static void M(__arglist) { ArgIterator it = new ArgIterator(__arglist); } }",
                "System.ArgIterator");
        }

        [Test]
        public void Check_ExpressionCompile_IsNotAllowed()
        {
            AssertNotAllowed(
                "var compiled = System.Linq.Expressions.Expression.Lambda<System.Func<int>>(System.Linq.Expressions.Expression.Constant(1)).Compile();",
                "System.Linq.Expressions");
        }

        [Test]
        public void Check_ConsoleRedirection_IsNotAllowed()
        {
            AssertNotAllowed("System.Console.SetOut(null);", "System.Console.SetOut");
        }

        [TestCase("Console.WriteLine(Console.Read());", "System.Console.Read")]
        [TestCase("Console.WriteLine(Console.In.Peek());", "System.Console.In")]
        [TestCase("Console.Out.WriteLine(1);", "System.Console.Out")]
        [TestCase("Console.Title = \"x\";", "System.Console.Title")]
        [TestCase("System.Console.WriteLine(System.Console.Read());", "System.Console.Read")]
        [TestCase("System.IO.File.Delete(\"x\");", "System.IO.File.Delete")]
        [TestCase("System.Console.In.Peek();", "System.Console.In")]
        public void Check_ConsoleBeyondWriting_IsNotAllowed(string code, string expectedSymbolPart)
        {
            AssertNotAllowed(code, expectedSymbolPart);
        }

        [TestCase("try { } catch (KeyNotFoundException) { }")]
        [TestCase("System.Console.WriteLine(System.Environment.NewLine.Length);")]
        [TestCase("global::System.Console.Write(1);")]
        [TestCase("var d = new Dictionary<string, int> { [\"a\"] = 1 };\nvar keys = d.Keys;\nvar values = d.Values;\nConsole.WriteLine(keys.Count + values.Sum());")]
        [TestCase("var e = new List<int> { 1 }.GetEnumerator();\ne.MoveNext();\nConsole.WriteLine(e.Current);")]
        [TestCase("var s = new HashSet<string>(new C());\nConsole.WriteLine(s.Count);\nclass C : IEqualityComparer<string> { public bool Equals(string a, string b) => a == b; public int GetHashCode(string v) => v.Length; }")]
        [TestCase("var list = new List<int> { 3, 1 };\nlist.Sort(new C());\nclass C : IComparer<int> { public int Compare(int a, int b) => a - b; }")]
        [TestCase("var r = new Random(1);\nvar p = Tuple.Create(r.Next(), r.NextDouble());\nConsole.WriteLine(p.Item1);")]
        [TestCase("var t = Json.Parse(\"{\\\"a\\\":[1,2]}\");\nConsole.WriteLine(t[\"a\"].Type == JTokenType.Array);\nConsole.WriteLine(t[\"a\"][0].Value<int>() + t[\"a\"].Values<int>().Sum());\nConsole.WriteLine(t.ToString(Newtonsoft.Json.Formatting.None));\nforeach (var child in t.Children()) Console.WriteLine(child.Path);")]
        [TestCase("var x = XDocument.Parse(\"<a><b><c/></b></a>\", LoadOptions.SetLineInfo);\nvar c = x.Descendants(\"b\").Elements(\"c\").First();\nConsole.WriteLine(c.Parent.Name + \" \" + ((System.Xml.IXmlLineInfo)c).LineNumber);\nConsole.WriteLine(c.NodeType == System.Xml.XmlNodeType.Element);\nConsole.WriteLine(x.ToString(SaveOptions.DisableFormatting));")]
        [TestCase("try { XDocument.Parse(\"<a\"); } catch (System.Xml.XmlException ex) { Console.WriteLine(ex.LineNumber + \":\" + ex.LinePosition + \" \" + ex.Message); }")]
        [TestCase("Console.WriteLine(Regex.Replace(\"a1b2\", \"[0-9]\", m => \"[\" + m.Value + \"]\"));")]
        [TestCase("var d = new DateTime();\nvar p = new KeyValuePair<int, int>();\nvar s = new S();\nConsole.WriteLine(d.Year + p.Key + s.X);\nstruct S { public int X; }")]
        [TestCase("Console.WriteLine(Enumerable.Empty<int>().Count() + new[] { \"a\" }.Select(v => v.Length).Max());")]
        public void Check_CommonDataCode_IsAllowed(string code)
        {
            IReadOnlyList<ScriptNotAllowed> violations = Check(code);

            Assert.That(violations.Count, Is.EqualTo(0), "the script was rejected: " + Describe(violations));
        }

        [Test]
        public void Check_OrdinaryDataProcessing_IsAllowed()
        {
            const string code =
                "var text = \"a;1\\nb;2\\na;3\";\n" +
                "var lines = text.Split(new[] { '\\n' }, StringSplitOptions.RemoveEmptyEntries);\n" +
                "var groups = lines.GroupBy(l => l.Split(';')[0]).Select(g => g.Key + \": \" + g.Count()).ToList();\n" +
                "var watch = Stopwatch.StartNew();\n" +
                "watch.Stop();\n" +
                "var summary = (count: groups.Count, ticks: watch.ElapsedTicks);\n" +
                "var name = Path.GetFileName(\"C:\\\\work\\\\run.txt\");\n" +
                "var first = Regex.Match(text, \"[0-9]+\");\n" +
                "try { throw new InvalidOperationException(\"boom\"); } catch (InvalidOperationException ex) { Console.WriteLine(ex.Message); }\n" +
                "Console.WriteLine($\"{summary.count} groups, {name}, {first.Value}, {Environment.NewLine.Length}\");";

            IReadOnlyList<ScriptNotAllowed> violations = Check(code);

            Assert.That(violations.Count, Is.EqualTo(0), "the script was rejected: " + Describe(violations));
        }

        [Test]
        public void Check_ScriptDeclaredRecord_IsAllowed()
        {
            const string code =
                "var items = new List<Item> { new Item(\"a\", 2), new Item(\"b\", 1) };\n" +
                "var best = items.MaxBy(i => i.Count);\n" +
                "Console.WriteLine(best.Name);\n" +
                "\n" +
                "record Item(string Name, int Count);";

            IReadOnlyList<ScriptNotAllowed> violations = Check(code);

            Assert.That(violations.Count, Is.EqualTo(0), "the script was rejected: " + Describe(violations));
        }

        [Test]
        public void Check_NamedTuple_IsAllowed()
        {
            const string code = "var pair = (count: 2, ticks: 5L);\nConsole.WriteLine(pair.count + pair.ticks);";

            IReadOnlyList<ScriptNotAllowed> violations = Check(code);

            Assert.That(violations.Count, Is.EqualTo(0), "the script was rejected: " + Describe(violations));
        }

        [Test]
        public void Check_MethodImplAttribute_IsAllowed()
        {
            const string code =
                "Console.WriteLine(Fast(1));\n" +
                "[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]\n" +
                "static int Fast(int value) => value + 1;";

            IReadOnlyList<ScriptNotAllowed> violations = Check(code);

            Assert.That(violations.Count, Is.EqualTo(0), "the script was rejected: " + Describe(violations));
        }

        [Test]
        public void Check_ReportsLineOfTheViolation()
        {
            IReadOnlyList<ScriptNotAllowed> violations = Check("var a = 1;\nvar b = 2;\nSystem.IO.File.Delete(\"x.txt\");");

            Assert.That(violations.Any(v => v.Line == 3), Is.True, Describe(violations));
        }

        private static string Describe(IReadOnlyList<ScriptNotAllowed> violations)
        {
            return violations.Count == 0
                ? "none"
                : string.Join("; ", violations.Select(v => v.Line + ":" + v.Symbol));
        }

        [Test]
        public void Check_LlmAsk_IsAllowed()
        {
            const string code =
                "var answer = Llm.Ask(\"Answer with one word\", \"sample\");\n" +
                "Console.WriteLine(answer);\n" +
                "var second = Llm.Ask(\"sys\", \"text\", new LlmOptions { Temperature = 0, MaxRounds = 2 }, \"read_file_lines\");";

            IReadOnlyList<ScriptNotAllowed> violations = Check(code);

            Assert.That(violations.Count, Is.EqualTo(0), "the script was rejected: " + Describe(violations));
        }

        [Test]
        public void Check_FailedCompilation_HasNoViolations()
        {
            ScriptCompilationResult compilation = Compiler.Compile("int a = \"x\";");

            Assert.That(compilation.Success, Is.False);
            Assert.That(Checker.Check(compilation), Is.Empty);
        }
    }
}
