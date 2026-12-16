using System.Collections.Generic;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Parameters;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Parameters
{
    /// <summary>Array parameters: JSON inside a string keeps date-shaped text, and a scalar or object is never read as an array.</summary>
    [TestFixture]
    public class JsonTextParameterTests
    {
        private const string Date = "2026-12-15T12:00:00Z";

        [Test]
        public void ParseJsonArray_DateShapedString_StaysAString()
        {
            JArray array = ToolParameter.ParseJsonArray("[{\"a\":\"" + Date + "\"}, \"" + Date + "\"] // note");

            Assert.That(array[0]["a"].Type, Is.EqualTo(JTokenType.String));
            Assert.That((string)array[0]["a"], Is.EqualTo(Date));
            Assert.That(array[1].Type, Is.EqualTo(JTokenType.String));
            Assert.That((string)array[1], Is.EqualTo(Date));
        }

        [TestCase("{\"a\":1}")]
        [TestCase("\"x\"")]
        [TestCase("false")]
        [TestCase("123")]
        [TestCase("null")]
        [TestCase("[1] x")]
        [TestCase("[1] [2]")]
        [TestCase("[1")]
        [TestCase("")]
        public void ParseJsonArray_NotOneArray_Throws(string text)
        {
            Assert.Throws(Is.InstanceOf<JsonException>(), () => ToolParameter.ParseJsonArray(text));
        }

        [TestCase("false")]
        [TestCase("123")]
        [TestCase("null")]
        [TestCase("\"x\"")]
        [TestCase("{}")]
        public void InsertFileLines_ScalarInsertsText_IsRejectedNotIgnored(string inserts)
        {
            var parameters = new Dictionary<string, object> { ["file_path"] = "a.cs", ["position"] = 1, ["new_lines"] = "x", [InsertFileLines.InsertsParameter] = inserts };

            Assert.That(InsertFileLines.ExtractInserts(parameters, inserts).Error, Does.StartWith("Parameter 'inserts' must be an array of objects"));
        }

        [TestCase("false")]
        [TestCase("123")]
        [TestCase("null")]
        [TestCase("\"x\"")]
        [TestCase("{}")]
        public void ReplaceFileLines_ScalarEditsText_IsRejectedNotIgnored(string edits)
        {
            var parameters = new Dictionary<string, object> { ["file_path"] = "a.cs", ["start_line"] = 1, ["old_lines"] = "a", ["new_lines"] = "b", [ReplaceFileLines.EditsParameter] = edits };

            Assert.That(ReplaceFileLines.ExtractEdits(parameters, edits).Error, Does.StartWith("Parameter 'edits' must be an array of objects"));
        }

        [TestCase("false")]
        [TestCase("123")]
        [TestCase("null")]
        [TestCase("\"x\"")]
        [TestCase("{}")]
        public void ReadFileLines_ScalarFilesText_IsRejectedNotIgnored(string files)
        {
            var parameters = new Dictionary<string, object> { ["file_path"] = "a.txt", ["start_line"] = 1, ["files"] = files };

            Assert.That(ReadFileLines.ExtractEntries(parameters, files).Error, Does.StartWith("Parameter 'files' must be an array of objects"));
        }

        [Test]
        public void InsertFileLines_InsertsAsString_KeepsExpectedLine()
        {
            string inserts = "[{\"file_path\":\"a.cs\",\"position\":1,\"new_lines\":\"" + Date + "\",\"expected_line\":\"" + Date + "\"}]";

            var (_, requests, error) = InsertFileLines.ExtractInserts(new Dictionary<string, object> { [InsertFileLines.InsertsParameter] = inserts }, inserts);

            Assert.That(error, Is.Null);
            Assert.That(requests[0].ExpectedLine, Is.EqualTo(Date));
            Assert.That(requests[0].NewLines, Is.EqualTo(Date));
        }

        [Test]
        public void ReplaceFileLines_EditsAsString_KeepsNewLines()
        {
            string edits = "[{\"start_line\":1,\"old_lines\":\"" + Date + "\",\"new_lines\":\"" + Date + "\"}]";

            var (_, requests, _, error) = ReplaceFileLines.ExtractEdits(new Dictionary<string, object> { ["file_path"] = "a.cs", [ReplaceFileLines.EditsParameter] = edits }, edits);

            Assert.That(error, Is.Null);
            Assert.That(requests[0].OldLines, Is.EqualTo(Date));
            Assert.That(requests[0].NewLines, Is.EqualTo(Date));
        }

        [Test]
        public void ReadFileLines_FilesAsString_KeepsFilePathAndNegativeStartLine()
        {
            string files = "[{\"file_path\":\"" + Date + "\",\"start_line\":-60}]";

            var (entries, error) = ReadFileLines.ExtractEntries(new Dictionary<string, object> { ["files"] = files }, files);

            Assert.That(error, Is.Null);
            Assert.That(ToolParameter.Unwrap(entries[0]["file_path"]), Is.TypeOf<string>());
            Assert.That(ToolParameter.Unwrap(entries[0]["file_path"]), Is.EqualTo(Date));
            Assert.That(ToolParameter.TryParseInt(entries[0]["start_line"], out int startLine), Is.True);
            Assert.That(startLine, Is.EqualTo(-60));
        }

        [Test]
        public void LiteralList_ArrayAsString_KeepsTheLiteral()
        {
            var items = new List<string>();

            Assert.That(LiteralListParameter.TryAdd("[\"" + Date + "\"]", items, new HashSet<string>()), Is.True);
            Assert.That(items, Is.EqualTo(new[] { Date }));
        }

        [Test]
        public void IsArray_OnlyArraysAndLists()
        {
            Assert.That(ToolParameter.IsArray(new JArray()), Is.True);
            Assert.That(ToolParameter.IsArray(new[] { "a" }), Is.True);
            Assert.That(ToolParameter.IsArray(new List<object>()), Is.True);

            Assert.That(ToolParameter.IsArray(null), Is.False);
            Assert.That(ToolParameter.IsArray("[]"), Is.False);
            Assert.That(ToolParameter.IsArray(new JValue(false)), Is.False);
            Assert.That(ToolParameter.IsArray(JValue.CreateNull()), Is.False);
            Assert.That(ToolParameter.IsArray(new JObject()), Is.False);
            Assert.That(ToolParameter.IsArray(new Dictionary<string, object>()), Is.False);
            Assert.That(ToolParameter.IsArray(new System.Dynamic.ExpandoObject()), Is.False);
        }

        [Test]
        public void LiteralList_Object_IsRejected()
        {
            var items = new List<string>();

            Assert.That(LiteralListParameter.TryAdd(new JObject(), items, new HashSet<string>()), Is.False);
            Assert.That(LiteralListParameter.TryAdd(new Dictionary<string, object>(), items, new HashSet<string>()), Is.False);
            Assert.That(LiteralListParameter.TryAdd(new JArray(), items, new HashSet<string>()), Is.True);
            Assert.That(items, Is.Empty);
        }

        [Test]
        public void PathList_ArrayAsString_KeepsThePath()
        {
            Assert.That(ToolPathResolver.SplitList("[\"" + Date + "\"]", null), Is.EqualTo(new[] { Date }));
        }

        [Test]
        public async Task TodoWrite_ItemsAsString_KeepsTheText()
        {
            var result = await new TodoWrite().ExecuteAsync(new Dictionary<string, object>
            {
                [TodoWrite.ItemsParameter] = "[{\"text\":\"" + Date + "\",\"status\":\"pending\"}]"
            });

            var response = (TodoWriteResponse)result;
            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(response.Items[0].Text, Is.EqualTo(Date));
        }
    }
}
