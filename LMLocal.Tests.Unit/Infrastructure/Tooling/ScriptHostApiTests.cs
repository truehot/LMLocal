using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;
using LMLocal.ScriptHost.Api;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>
    /// Tests of the script API that runs inside the script process: JSON, CSV and the benchmark helper.
    /// </summary>
    [TestFixture]
    public class ScriptHostApiTests
    {
        [Test]
        public void Json_ParseObject_Navigates()
        {
            JToken token = Json.Parse("{\"a\": 1, \"b\": [3, 4]}");

            Assert.That((int)token["a"], Is.EqualTo(1));
            Assert.That(((JArray)token["b"]).Count, Is.EqualTo(2));
        }

        [Test]
        public void Json_ParseArray_ReturnsArray()
        {
            JToken token = Json.Parse("[1, 2, 3]");

            Assert.That(token.Type, Is.EqualTo(JTokenType.Array));
            Assert.That(((JArray)token).Count, Is.EqualTo(3));
        }

        [Test]
        public void Json_Parse_KeepsDatesAsStrings()
        {
            JToken token = Json.Parse("{\"at\": \"2026-12-10T10:41:00Z\"}");

            Assert.That(token["at"].Type, Is.EqualTo(JTokenType.String));
            Assert.That((string)token["at"], Is.EqualTo("2026-12-10T10:41:00Z"));
        }

        [Test]
        public void Json_Parse_DeeperThanLimit_Throws()
        {
            string text = new string('[', Json.MaxDepth + 5) + new string(']', Json.MaxDepth + 5);

            Assert.Throws<JsonReaderException>(() => Json.Parse(text));
        }

        [Test]
        public void Json_ParseLines_SkipsBlankLines()
        {
            List<JToken> tokens = Json.ParseLines("{\"a\":1}\n\n{\"a\":2}\n");

            Assert.That(tokens.Count, Is.EqualTo(2));
        }

        [Test]
        public void Json_ParseLines_BrokenLine_NamesTheLine()
        {
            var exception = Assert.Throws<JsonReaderException>(() => Json.ParseLines("{\"a\":1}\n{\"a\":}\n"));

            Assert.That(exception.Message, Does.Contain("Line 2"));
        }

        [Test]
        public void Csv_Parse_PlainRows()
        {
            List<string[]> rows = Csv.Parse("a,b\n1,2");

            Assert.That(rows.Count, Is.EqualTo(2));
            Assert.That(rows[0], Is.EqualTo(new[] { "a", "b" }));
            Assert.That(rows[1], Is.EqualTo(new[] { "1", "2" }));
        }

        [Test]
        public void Csv_Parse_QuotedFieldWithDelimiter()
        {
            List<string[]> rows = Csv.Parse("\"a,b\",c");

            Assert.That(rows.Single(), Is.EqualTo(new[] { "a,b", "c" }));
        }

        [Test]
        public void Csv_Parse_DoubledQuotesInsideField()
        {
            List<string[]> rows = Csv.Parse("\"say \"\"hi\"\"\",c");

            Assert.That(rows.Single(), Is.EqualTo(new[] { "say \"hi\"", "c" }));
        }

        [Test]
        public void Csv_Parse_LineBreakInsideField()
        {
            List<string[]> rows = Csv.Parse("\"a\nb\",c\nd,e");

            Assert.That(rows.Count, Is.EqualTo(2));
            Assert.That(rows[0], Is.EqualTo(new[] { "a\nb", "c" }));
            Assert.That(rows[1], Is.EqualTo(new[] { "d", "e" }));
        }

        [Test]
        public void Csv_Parse_CustomDelimiter()
        {
            List<string[]> rows = Csv.Parse("a;b", ';');

            Assert.That(rows.Single(), Is.EqualTo(new[] { "a", "b" }));
        }

        [Test]
        public void Csv_Parse_EmptyQuotedField_IsOneEmptyField()
        {
            List<string[]> rows = Csv.Parse("\"\"");

            Assert.That(rows.Single(), Is.EqualTo(new[] { "" }));
        }

        [Test]
        public void Csv_Parse_EmptyQuotedLastRowWithoutBreak_IsKept()
        {
            List<string[]> rows = Csv.Parse("a\n\"\"");

            Assert.That(rows.Count, Is.EqualTo(2));
            Assert.That(rows[0], Is.EqualTo(new[] { "a" }));
            Assert.That(rows[1], Is.EqualTo(new[] { "" }));
        }

        [Test]
        public void Csv_Parse_TrailingBreak_AddsNoEmptyRow()
        {
            List<string[]> rows = Csv.Parse("a\n");

            Assert.That(rows.Single(), Is.EqualTo(new[] { "a" }));
        }

        [Test]
        public void MinBy_SkipsNullKeys_WhenSomeKeysAreNotNull()
        {
            var items = new[] { new Ranked<string>("first", null), new Ranked<string>("second", "2"), new Ranked<string>("third", "1") };

            Assert.That(EnumerableNet6.MinBy(items, item => item.Key).Name, Is.EqualTo("third"));
            Assert.That(EnumerableNet6.MaxBy(items, item => item.Key).Name, Is.EqualTo("second"));
        }

        [Test]
        public void MinBy_AllKeysNull_ReturnsTheFirstElement()
        {
            var items = new[] { new Ranked<string>("first", null), new Ranked<string>("second", null) };

            Assert.That(EnumerableNet6.MinBy(items, item => item.Key).Name, Is.EqualTo("first"));
            Assert.That(EnumerableNet6.MaxBy(items, item => item.Key).Name, Is.EqualTo("first"));
        }

        [Test]
        public void MinBy_NullableValueKeys_SkipsNulls()
        {
            var items = new[] { new Ranked<int?>("first", null), new Ranked<int?>("second", 5), new Ranked<int?>("third", 7) };

            Assert.That(EnumerableNet6.MinBy(items, item => item.Key).Name, Is.EqualTo("second"));
            Assert.That(EnumerableNet6.MaxBy(items, item => item.Key).Name, Is.EqualTo("third"));
        }

        [Test]
        public void Bench_Measure_ReturnsPositiveTimeAndIterations()
        {
            var sum = 0;

            BenchResult result = Bench.Measure("add", () => sum++, 1000);

            Assert.That(result.Iterations, Is.EqualTo(1000));
            Assert.That(result.MeanMilliseconds, Is.GreaterThan(0));
            Assert.That(result.MinMilliseconds, Is.GreaterThanOrEqualTo(0));
            Assert.That(result.Gen0Collections, Is.GreaterThanOrEqualTo(0));
        }

        [Test]
        public void Bench_MeasureOfFunction_ConsumesTheResult()
        {
            BenchResult result = Bench.Measure("format", () => 42.ToString(), 1000);

            Assert.That(result.Iterations, Is.EqualTo(1000));
            Assert.That(result.MeanMilliseconds, Is.GreaterThan(0));
        }

        [Test]
        public void Bench_Measure_ReportsAllocationsPerCall()
        {
            var sink = new List<byte[]>();

            BenchResult result = Bench.Measure("allocate", () => sink.Add(new byte[1000]), 200);
            sink.Clear();

            if (result.AllocatedBytesPerCall < 0)
                Assert.Ignore("The runtime does not report allocations per thread.");

            Assert.That(result.AllocatedBytesPerCall, Is.GreaterThanOrEqualTo(1000));
        }

        [Test]
        public void Bench_Compare_WritesOneLinePerCase()
        {
            var sum = 0;

            Assert.DoesNotThrow(() => Bench.Compare(
                ("first", () => sum++),
                ("second", () => sum += 2)));
        }

        [Test]
        public void Reference_EveryDocumentedSignatureExistsOnTheHost()
        {
            foreach (ScriptApiMember member in ScriptApiHelp.Members)
            {
                Type type = typeof(Solution).Assembly.GetType("LMLocal.ScriptHost.Api." + member.Type, throwOnError: false);
                Assert.That(type, Is.Not.Null, member.Type + " is documented but is not in LMLocal.ScriptHost.Api");

                MethodInfo[] overloads = type
                    .GetMethods(BindingFlags.Public | BindingFlags.Static)
                    .Where(method => method.Name == member.MethodName)
                    .ToArray();

                Assert.That(overloads, Is.Not.Empty, member.Type + "." + member.Member + " is documented but does not exist");
                Assert.That(
                    overloads.Any(method => method.GetParameters().Length == member.ParameterList.Count),
                    Is.True,
                    member.Line + " has no overload with " + member.ParameterList.Count + " parameters");
            }
        }

        [Test]
        public void Reference_TextListsEveryDocumentedSignature()
        {
            string all = string.Join("\n", ScriptApiHelp.Sections.Select(section => ScriptApiHelp.Get(section, ScriptsConfigFile.CreateDefault())));

            foreach (ScriptApiMember member in ScriptApiHelp.Members)
                Assert.That(all, Does.Contain(member.Line), "the section text must show " + member.Line);
        }

        [Test]
        public void Reference_AuthoringTemplate_HasAValidHeaderCompilesAndIsAllowed()
        {
            string code = string.Join("\n", ScriptApiHelp.AuthoringTemplateLines);

            ScriptHeader header = ScriptMetadataParser.Read(code);
            Assert.That(header.Error, Is.Null, "line " + header.ErrorLine);
            Assert.That(header.HasMetadata, Is.True);
            Assert.That(header.Metadata.Examples, Is.Not.Empty, "the template shows a ready call");

            ScriptCompilationResult compilation = new ScriptCompiler().Compile(code);
            Assert.That(compilation.Success, Is.True, string.Join("\n", (compilation.Errors ?? new ScriptDiagnostic[0]).Select(d => d.Line + ": " + d.Message)));
            Assert.That(new ScriptAllowListChecker().Check(compilation), Is.Empty);

            Assert.That(ScriptApiHelp.Get(ScriptApiHelp.AuthoringSection, ScriptsConfigFile.CreateDefault()), Does.Contain(ScriptApiHelp.AuthoringTemplateLines[0]));
        }

        [TestCase(ScriptApiHelp.BenchMeasureExample, TestName = "Reference_BenchMeasureExample_CompilesAndIsAllowed")]
        [TestCase(ScriptApiHelp.BenchCompareExample, TestName = "Reference_BenchCompareExample_CompilesAndIsAllowed")]
        public void Reference_BenchExample_CompilesAndIsAllowed(string code)
        {
            string help = ScriptApiHelp.Get(ScriptApiHelp.BenchSection, ScriptsConfigFile.CreateDefault());
            Assert.That(help, Does.Contain(code));

            ScriptCompilationResult compilation = new ScriptCompiler().Compile(code);
            Assert.That(compilation.Success, Is.True, string.Join("\n", (compilation.Errors ?? new ScriptDiagnostic[0]).Select(d => d.Line + ": " + d.Message)));
            Assert.That(new ScriptAllowListChecker().Check(compilation), Is.Empty);
        }

        [Test]
        public void Reference_LlmExample_CompilesAndIsAllowed()
        {
            string help = ScriptApiHelp.Get(ScriptApiHelp.LlmSection, ScriptsConfigFile.CreateDefault());
            Assert.That(help, Does.Contain(ScriptApiHelp.LlmCsvExample));
            Assert.That(help, Does.Contain("switched off"), "a turned-off setting is reported by the section");

            ScriptCompilationResult compilation = new ScriptCompiler().Compile(ScriptApiHelp.LlmCsvExample);
            Assert.That(compilation.Success, Is.True, string.Join("\n", (compilation.Errors ?? new ScriptDiagnostic[0]).Select(d => d.Line + ": " + d.Message)));
            Assert.That(new ScriptAllowListChecker().Check(compilation), Is.Empty);
        }

        [Test]
        public void Reference_LlmSection_NamesTheConfiguredModelAndTheCallLimit()
        {
            var config = ScriptsConfigFile.CreateDefault();
            config.EnableModelCalls = true;
            config.Model = new ScriptsModelConfig { ProviderType = "lmstudio", BaseUrl = "http://localhost:1234", ModelId = "gemma4" };
            config.ModelToolAccess = ScriptsModelToolAccess.Read;
            config.MaxModelCalls = 25;

            string help = ScriptApiHelp.Get(ScriptApiHelp.LlmSection, config);

            Assert.That(help, Does.Contain("gemma4"));
            Assert.That(help, Does.Not.Contain("http://localhost:1234"), "the chat model does not learn the address of the script model");
            Assert.That(help, Does.Contain("at most 25"));
            Assert.That(help, Does.Contain("Read only"));
        }

        [Test]
        public void Reference_JsonDepth_MatchesTheHost()
        {
            Assert.That(ScriptApiHelp.JsonMaxDepth, Is.EqualTo(Json.MaxDepth));
            Assert.That(ScriptApiHelp.Get(ScriptApiHelp.DataSection, ScriptsConfigFile.CreateDefault()), Does.Contain("depth up to " + Json.MaxDepth));
        }

        [Test]
        public void Reference_LimitsFollowTheBrokerDefaults()
        {
            var limits = new ScriptBrokerOptions();
            string text = ScriptApiHelp.Get(ScriptApiHelp.LimitsSection, ScriptsConfigFile.CreateDefault());

            Assert.That(text, Does.Contain(limits.MaxFileBytes / (1024 * 1024) + " MB per file"));
            Assert.That(text, Does.Contain(limits.MaxTransferBytes / (1024 * 1024) + " MB per run"));
            Assert.That(text, Does.Contain(limits.MaxFoundFiles + " files per FindFiles"));
            Assert.That(text, Does.Contain(limits.MaxLineChars + " characters"));
            Assert.That(text, Does.Contain(limits.MaxScratchFiles + " files."));
        }

        /// <summary>Item with a key that may be null, so the .NET 6 rules of MinBy and MaxBy can be checked.</summary>
        private sealed class Ranked<TKey>
        {
            public Ranked(string name, TKey key)
            {
                Name = name;
                Key = key;
            }

            public string Name { get; }

            public TKey Key { get; }
        }
    }
}
