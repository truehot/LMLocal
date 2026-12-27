using LMLocal.Infrastructure.VisualStudio;
using System.Collections.Generic;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Tests.Unit.Internal.TestHelpers;
using Moq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>
    /// Flags read through ToolParameter.ReadBool, including IPC strings, and file_path of the symbol tools sent as a JValue.
    /// </summary>
    [TestFixture]
    public class StringFlagParametersTests
    {
        private static IEnumerable<TestCaseData> ReadableFlags()
        {
            yield return new TestCaseData(true, true);
            yield return new TestCaseData(false, false);
            yield return new TestCaseData("true", true);
            yield return new TestCaseData("false", false);
            yield return new TestCaseData("TRUE", true);
            yield return new TestCaseData("False", false);
            yield return new TestCaseData(" false ", false);
            yield return new TestCaseData(new JValue(true), true);
            yield return new TestCaseData(new JValue(false), false);
            yield return new TestCaseData(new JValue("false"), false);
        }

        private static IEnumerable<object> UnreadableFlags()
        {
            yield return null;
            yield return JValue.CreateNull();
            yield return "";
            yield return "yes";
            yield return "0";
            yield return 0;
            yield return 1L;
        }

        private static Dictionary<string, object> Params(string key, object value, string nameKey, string name)
        {
            return new Dictionary<string, object> { [nameKey] = name, [key] = value };
        }

        [TestCaseSource(nameof(ReadableFlags))]
        public void GetSymbolInfo_IncludeReferences_ReadsTheFlag(object value, bool expected)
        {
            var (_, _, includeReferences, _, _, error) = GetSymbolInfo.ExtractAndValidateParameters(Params("include_references", value, "symbol_name", "Foo"));

            Assert.That(error, Is.Null);
            Assert.That(includeReferences, Is.EqualTo(expected));
        }

        [TestCaseSource(nameof(UnreadableFlags))]
        public void GetSymbolInfo_IncludeReferences_UnreadableKeepsFalse(object value)
        {
            var (_, _, includeReferences, _, _, error) = GetSymbolInfo.ExtractAndValidateParameters(Params("include_references", value, "symbol_name", "Foo"));

            Assert.That(error, Is.Null);
            Assert.That(includeReferences, Is.False);
        }

        [TestCase(true)]
        [TestCase("true")]
        [TestCase(" TRUE ")]
        public void GetSymbolInfo_NamesWarning_TrueFlagAsksForReferences(object value)
        {
            Assert.That(GetSymbolInfo.BuildNoReferencesWarning(new Dictionary<string, object> { ["include_references"] = value }), Is.Not.Null);
        }

        [TestCase(false)]
        [TestCase("false")]
        [TestCase("yes")]
        public void GetSymbolInfo_NamesWarning_OtherFlagDoesNotAsk(object value)
        {
            Assert.That(GetSymbolInfo.BuildNoReferencesWarning(new Dictionary<string, object> { ["include_references"] = value }), Is.Null);
        }

        [Test]
        public void GetSymbolInfo_NamesWarning_MaxReferencesCountsOnlyWhenPresent()
        {
            Assert.That(GetSymbolInfo.BuildNoReferencesWarning(new Dictionary<string, object> { ["max_references"] = 10 }), Is.Not.Null);
            Assert.That(GetSymbolInfo.BuildNoReferencesWarning(new Dictionary<string, object> { ["max_references"] = "10" }), Is.Not.Null);
            Assert.That(GetSymbolInfo.BuildNoReferencesWarning(new Dictionary<string, object> { ["max_references"] = null }), Is.Null);
            Assert.That(GetSymbolInfo.BuildNoReferencesWarning(new Dictionary<string, object> { ["max_references"] = JValue.CreateNull() }), Is.Null);
        }

        [TestCaseSource(nameof(ReadableFlags))]
        public void GetSymbolInfoJs_IncludeReferences_ReadsTheFlag(object value, bool expected)
        {
            var (_, _, includeReferences, _, _, error) = GetSymbolInfoJs.ExtractAndValidateParameters(Params("include_references", value, "symbol_name", "foo"));

            Assert.That(error, Is.Null);
            Assert.That(includeReferences, Is.EqualTo(expected));
        }

        [TestCaseSource(nameof(UnreadableFlags))]
        public void GetSymbolInfoJs_IncludeReferences_UnreadableKeepsTrue(object value)
        {
            var (_, _, includeReferences, _, _, error) = GetSymbolInfoJs.ExtractAndValidateParameters(Params("include_references", value, "symbol_name", "foo"));

            Assert.That(error, Is.Null);
            Assert.That(includeReferences, Is.True);
        }

        [Test]
        public void SymbolTools_FilePathAsJValue_IsKept()
        {
            var parameters = new Dictionary<string, object> { ["symbol_name"] = "Foo", ["file_path"] = new JValue("Foo.cs") };

            Assert.That(GetSymbolInfo.ExtractAndValidateParameters(parameters).filePath, Is.EqualTo("Foo.cs"));
            Assert.That(GetSymbolInfoJs.ExtractAndValidateParameters(parameters).filePath, Is.EqualTo("Foo.cs"));
        }

        [Test]
        public void SymbolTools_FilePathEmptyOrNull_IsNoFilter()
        {
            foreach (object value in new object[] { "", new JValue(""), JValue.CreateNull() })
            {
                var parameters = new Dictionary<string, object> { ["symbol_name"] = "Foo", ["file_path"] = value };

                var (_, csPath, _, _, _, csError) = GetSymbolInfo.ExtractAndValidateParameters(parameters);
                var (_, jsPath, _, _, _, jsError) = GetSymbolInfoJs.ExtractAndValidateParameters(parameters);
                Assert.That(csError, Is.Null);
                Assert.That(csPath, Is.Null);
                Assert.That(jsError, Is.Null);
                Assert.That(jsPath, Is.Null);
            }
        }

        [Test]
        public void SymbolTools_FilePathNotAString_KeepsThePathResolverError()
        {
            var parameters = new Dictionary<string, object> { ["symbol_name"] = "Foo", ["file_path"] = new JValue(5) };

            Assert.That(GetSymbolInfo.ExtractAndValidateParameters(parameters).error, Does.Contain("file_path"));
            Assert.That(GetSymbolInfoJs.ExtractAndValidateParameters(parameters).error, Does.Contain("file_path"));
        }

        [TestCaseSource(nameof(ReadableFlags))]
        public void InspectType_SearchMode_ReadsTheFlag(object value, bool expected)
        {
            var (_, _, _, _, searchMode, error) = InspectType.ExtractAndValidateParameters(Params("search_mode", value, "type_name", "Proposal"));

            Assert.That(error, Is.Null);
            Assert.That(searchMode, Is.EqualTo(expected));
        }

        [TestCaseSource(nameof(UnreadableFlags))]
        public void InspectType_SearchMode_UnreadableKeepsFalse(object value)
        {
            var (_, _, _, _, searchMode, error) = InspectType.ExtractAndValidateParameters(Params("search_mode", value, "type_name", "Proposal"));

            Assert.That(error, Is.Null);
            Assert.That(searchMode, Is.False);
        }

        [Test]
        public void InspectType_ProcessingMessage_FollowsTheSameReading()
        {
            var tool = new InspectType(new SearchResultCache(), new PathResolver());

            Assert.That(tool.GetProcessingMessage(Params("search_mode", "true", "type_name", "A")), Is.EqualTo("Searching for types matching 'A'..."));
            Assert.That(tool.GetProcessingMessage(Params("search_mode", "false", "type_name", "A")), Is.EqualTo("Inspecting type 'A'..."));
            Assert.That(tool.GetProcessingMessage(Params("search_mode", "yes", "type_name", "A")), Is.EqualTo("Inspecting type 'A'..."));
        }

        // run_tests: include_full_output, default false; the message names it only with a filter.

        [TestCase(true, true)]
        [TestCase("true", true)]
        [TestCase(" True ", true)]
        [TestCase(false, false)]
        [TestCase("false", false)]
        [TestCase("yes", false)]
        [TestCase(1, false)]
        public void RunTests_ProcessingMessage_ReadsIncludeFullOutput(object value, bool shown)
        {
            var tool = new RunTests(Mock.Of<IVsDependencies>(), TestWorkspaceContext.ForSolution(@"C:\sol"), Mock.Of<IPathResolver>(), Mock.Of<IFileSystem>());
            var parameters = new Dictionary<string, object> { ["project_path"] = "A.csproj", ["filter"] = "Name", ["include_full_output"] = value };

            Assert.That(tool.GetProcessingMessage(parameters).Contains("(full output enabled)"), Is.EqualTo(shown));
        }
    }
}
