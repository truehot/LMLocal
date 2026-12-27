using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Syntax;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Tests.Unit.Internal.TestHelpers;
using Moq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>
    /// Parameters of the line tools; a value that passes validation reaches the solution check, which fails here.
    /// </summary>
    [TestFixture]
    public class LineToolParametersTests
    {
        private const string NothingOpen = WorkspaceMessages.NothingOpen;

        private IWorkspaceContext _workspace;
        private Mock<IPathResolver> _pathResolverMock;
        private Mock<IFileSystem> _fileSystemMock;

        [SetUp]
        public void SetUp()
        {
            _workspace = TestWorkspaceContext.Closed;
            _pathResolverMock = new Mock<IPathResolver>();
            _fileSystemMock = new Mock<IFileSystem>();
        }

        private ReadFileLines Reader() => new ReadFileLines(_workspace, _pathResolverMock.Object, _fileSystemMock.Object);

        private InsertFileLines Inserter() => new InsertFileLines(
            _workspace, _pathResolverMock.Object, new Mock<ISnapshotManager>().Object, _fileSystemMock.Object, new Mock<ISyntaxCheckerFactory>().Object);

        private ReplaceFileLines Replacer() => new ReplaceFileLines(
            _workspace, _pathResolverMock.Object, new Mock<ISnapshotManager>().Object, _fileSystemMock.Object, new Mock<ISyntaxCheckerFactory>().Object);

        private async Task<string> ReadErrorAsync(string key, object value)
        {
            var parameters = new Dictionary<string, object> { ["file_path"] = "a.txt", [key] = value };
            var result = (ReadFileLines.FileLinesResponse)await Reader().ExecuteAsync(parameters);
            Assert.That(result.Success, Is.False);
            return result.ErrorMessage;
        }

        private async Task<string> InsertErrorAsync(object position, object filePath = null)
        {
            var parameters = new Dictionary<string, object> { ["file_path"] = filePath ?? "a.cs", ["position"] = position, ["new_lines"] = "x" };
            var result = (InsertLinesResponse)await Inserter().ExecuteAsync(parameters);
            Assert.That(result.Success, Is.False);
            return result.ErrorMessage;
        }

        private async Task<string> ReplaceErrorAsync(object startLine, object oldLines = null)
        {
            var parameters = new Dictionary<string, object> { ["file_path"] = "a.cs", ["start_line"] = startLine, ["old_lines"] = oldLines ?? "a", ["new_lines"] = "b" };
            var result = (ReplaceLinesResponse)await Replacer().ExecuteAsync(parameters);
            Assert.That(result.Success, Is.False);
            return result.ErrorMessage;
        }

        private static IEnumerable<object> AbsentValues()
        {
            yield return null;
            yield return JValue.CreateNull();
            yield return JValue.CreateUndefined();
        }

        private static IEnumerable<object> IntegerValues()
        {
            yield return 5;
            yield return 5L;
            yield return "5";
            yield return new JValue(5);
        }

        private static IEnumerable<object> NonIntegerValues()
        {
            yield return 1.0;
            yield return 1.5;
            yield return "1.0";
            yield return "";
            yield return "abc";
            yield return true;
            yield return 2147483648L;
        }

        [TestCaseSource(nameof(AbsentValues))]
        public async Task Read_AbsentBound_UsesTheDefault(object value)
        {
            Assert.That(await ReadErrorAsync("start_line", value), Is.EqualTo(NothingOpen));
            Assert.That(await ReadErrorAsync("end_line", value), Is.EqualTo(NothingOpen));
        }

        [TestCaseSource(nameof(IntegerValues))]
        public async Task Read_IntegerBound_IsAccepted(object value)
        {
            Assert.That(await ReadErrorAsync("start_line", value), Is.EqualTo(NothingOpen));
            Assert.That(await ReadErrorAsync("end_line", value), Is.EqualTo(NothingOpen));
        }

        [TestCaseSource(nameof(NonIntegerValues))]
        public async Task Read_NonIntegerBound_IsRejected(object value)
        {
            Assert.That(await ReadErrorAsync("start_line", value), Is.EqualTo("start_line parameter must be an integer."));
            Assert.That(await ReadErrorAsync("end_line", value), Is.EqualTo("end_line parameter must be an integer."));
        }

        [TestCase(0)]
        [TestCase(int.MinValue)]
        public async Task Read_StartLineZeroOrInt32Min_IsRejected(int value)
        {
            Assert.That(await ReadErrorAsync("start_line", value), Is.EqualTo(
                "start_line must be a non-zero integer (>= 1 from the start, or -N for the last N lines)."));
        }

        [TestCase(-1)]
        [TestCase(-60)]
        public async Task Read_NegativeStartLine_IsAccepted(int value)
        {
            Assert.That(await ReadErrorAsync("start_line", value), Is.EqualTo(NothingOpen));
        }

        [TestCase(0)]
        [TestCase(-1)]
        public async Task Read_EndLineBelowOne_IsRejected(int value)
        {
            Assert.That(await ReadErrorAsync("end_line", value), Is.EqualTo("end_line must be a positive integer (>= 1)."));
        }

        [TestCase(100)]
        [TestCase(-1)]
        [TestCase(0)]
        public async Task Read_NegativeStartLineWithEndLine_IsRejected(int endLine)
        {
            var parameters = new Dictionary<string, object> { ["file_path"] = "a.txt", ["start_line"] = -60, ["end_line"] = endLine };
            var result = (ReadFileLines.FileLinesResponse)await Reader().ExecuteAsync(parameters);

            Assert.That(result.Success, Is.False);
            Assert.That(result.ErrorMessage, Is.EqualTo(
                "end_line cannot be used with a negative start_line: omit end_line to read the last N lines (e.g. start_line: -60)."));
        }

        [Test]
        public async Task Read_NegativeStartLineWithoutEndLine_IsAccepted()
        {
            foreach (object value in new object[] { null, JValue.CreateNull() })
            {
                var parameters = new Dictionary<string, object> { ["file_path"] = "a.txt", ["start_line"] = -60, ["end_line"] = value };
                var result = (ReadFileLines.FileLinesResponse)await Reader().ExecuteAsync(parameters);

                Assert.That(result.ErrorMessage, Is.EqualTo(NothingOpen), value?.ToString() ?? "null");
            }
        }

        [TestCaseSource(nameof(AbsentValues))]
        public async Task Insert_AbsentPosition_IsRequired(object value)
        {
            Assert.That(await InsertErrorAsync(value), Is.EqualTo("position parameter is required and must be an integer."));
        }

        [TestCaseSource(nameof(NonIntegerValues))]
        public async Task Insert_NonIntegerPosition_IsRejected(object value)
        {
            Assert.That(await InsertErrorAsync(value), Is.EqualTo("position parameter is required and must be an integer."));
        }

        [TestCase(-1)]
        [TestCase(int.MinValue)]
        public async Task Insert_NegativePosition_IsRejected(int value)
        {
            Assert.That(await InsertErrorAsync(value), Is.EqualTo("position must be >= 0."));
        }

        [Test]
        public async Task Insert_PositionZeroAndIntegers_AreAccepted()
        {
            Assert.That(await InsertErrorAsync(0), Is.EqualTo(NothingOpen));
            foreach (object value in IntegerValues())
                Assert.That(await InsertErrorAsync(value), Is.EqualTo(NothingOpen), value?.ToString());
        }

        [Test]
        public async Task Insert_FilePathAsJValueString_IsAccepted()
        {
            Assert.That(await InsertErrorAsync(1, new JValue("a.cs")), Is.EqualTo(NothingOpen));
        }

        [Test]
        public async Task Insert_ExpectedLineNotAString_IsRejected()
        {
            foreach (object value in new object[] { 123, true, new JObject { ["line"] = "foo" }, new JArray("foo"), new DateTime(2026, 12, 15) })
            {
                var parameters = new Dictionary<string, object> { ["file_path"] = "a.cs", ["position"] = 1, ["new_lines"] = "x", ["expected_line"] = value };
                var result = (InsertLinesResponse)await Inserter().ExecuteAsync(parameters);
                Assert.That(result.ErrorMessage, Is.EqualTo("expected_line parameter must be a string."), value.ToString());
            }
        }

        [Test]
        public async Task Insert_ExpectedLineAbsentOrEmpty_SkipsTheCheck()
        {
            foreach (object value in new object[] { null, JValue.CreateNull(), "", "foo", new JValue("foo") })
            {
                var parameters = new Dictionary<string, object> { ["file_path"] = "a.cs", ["position"] = 1, ["new_lines"] = "x", ["expected_line"] = value };
                var result = (InsertLinesResponse)await Inserter().ExecuteAsync(parameters);
                Assert.That(result.ErrorMessage, Is.EqualTo(NothingOpen), value?.ToString() ?? "null");
            }
        }

        [Test]
        public void InsertBatch_ExpectedLineNotAString_IsRejected()
        {
            Assert.That(InsertExpectedLineError("123"), Is.EqualTo("inserts[0]: expected_line must be a string."));
            Assert.That(InsertExpectedLineError("{\"line\":\"foo\"}"), Is.EqualTo("inserts[0]: expected_line must be a string."));
            Assert.That(InsertExpectedLineError("\"foo\""), Is.Null);
            Assert.That(InsertExpectedLineError("\"\""), Is.Null);
            Assert.That(InsertExpectedLineError("null"), Is.Null);
        }

        private static string InsertExpectedLineError(string expectedJson)
        {
            string inserts = "[{\"file_path\":\"a.cs\",\"position\":1,\"new_lines\":\"x\",\"expected_line\":" + expectedJson + "}]";
            var parameters = new Dictionary<string, object> { [InsertFileLines.InsertsParameter] = inserts };
            return InsertFileLines.ExtractInserts(parameters, inserts).Error;
        }

        [Test]
        public void InsertBatch_ItemPosition_FollowsTheSingleRules()
        {
            Assert.That(InsertItemError("-1"), Is.EqualTo("inserts[0]: position must be >= 0."));
            Assert.That(InsertItemError("1.0"), Is.EqualTo("inserts[0]: position is required and must be an integer."));
            Assert.That(InsertItemError("null"), Is.EqualTo("inserts[0]: position is required and must be an integer."));
            Assert.That(InsertItemError("\"x\""), Is.EqualTo("inserts[0]: position is required and must be an integer."));
            Assert.That(InsertItemError("\"2\""), Is.Null);
            Assert.That(InsertItemError("0"), Is.Null);
        }

        private static string InsertItemError(string positionJson)
        {
            string inserts = "[{\"file_path\":\"a.cs\",\"position\":" + positionJson + ",\"new_lines\":\"x\"}]";
            var parameters = new Dictionary<string, object> { [InsertFileLines.InsertsParameter] = inserts };
            return InsertFileLines.ExtractInserts(parameters, inserts).Error;
        }

        [TestCaseSource(nameof(AbsentValues))]
        public async Task Replace_AbsentStartLine_IsRequired(object value)
        {
            Assert.That(await ReplaceErrorAsync(value), Is.EqualTo("start_line parameter is required and must be an integer."));
        }

        [TestCaseSource(nameof(NonIntegerValues))]
        public async Task Replace_NonIntegerStartLine_IsRejected(object value)
        {
            Assert.That(await ReplaceErrorAsync(value), Is.EqualTo("start_line parameter is required and must be an integer."));
        }

        [TestCase(0)]
        [TestCase(-1)]
        public async Task Replace_StartLineBelowOne_IsRejected(int value)
        {
            Assert.That(await ReplaceErrorAsync(value), Is.EqualTo("start_line must be >= 1."));
        }

        [Test]
        public async Task Replace_StartLineBelowOne_IsReportedAfterTheTextChecks()
        {
            Assert.That(await ReplaceErrorAsync(0, ""), Is.EqualTo("old_lines must not be empty."));
        }

        [Test]
        public async Task Replace_IntegerStartLine_IsAccepted()
        {
            foreach (object value in IntegerValues())
                Assert.That(await ReplaceErrorAsync(value), Is.EqualTo(NothingOpen), value?.ToString());
        }

        [Test]
        public void ReplaceBatch_ItemStartLine_FollowsTheSingleRules()
        {
            const string bounds = "edits[0]: start_line is required and must be an integer >= 1.";
            Assert.That(EditItemError("0"), Is.EqualTo(bounds));
            Assert.That(EditItemError("1.0"), Is.EqualTo(bounds));
            Assert.That(EditItemError("null"), Is.EqualTo(bounds));
            Assert.That(EditItemError("\"x\""), Is.EqualTo(bounds));
            Assert.That(EditItemError("\"3\""), Is.Null);
            Assert.That(EditItemError("3"), Is.Null);
        }

        [Test]
        public void ReplaceBatch_EmptyNewLines_DeletesAndNullIsRejected()
        {
            Assert.That(EditItemError("1", "\"\""), Is.Null);
            Assert.That(EditItemError("1", "null"), Is.EqualTo("edits[0]: new_lines is required and must be a string (empty to delete the lines)."));
        }

        private static string EditItemError(string startLineJson, string newLinesJson = "\"b\"")
        {
            var edits = JArray.Parse("[{\"start_line\":" + startLineJson + ",\"old_lines\":\"a\",\"new_lines\":" + newLinesJson + "}]");
            var parameters = new Dictionary<string, object> { ["file_path"] = "a.cs", [ReplaceFileLines.EditsParameter] = edits };
            return ReplaceFileLines.ExtractEdits(parameters, edits).Error;
        }
    }
}
