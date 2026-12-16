using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Syntax;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot;
using Moq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>
    /// 'inserts' of insert_file_lines: one read, one write, one snapshot and one syntax check per file, every anchor
    /// resolved against the file as read, and a truthful answer when a write fails after earlier files were written.
    /// </summary>
    [TestFixture]
    public class InsertFileLinesBatchTests
    {
        private const string SolutionDir = @"C:\solution";

        private Mock<IVsDependencies> _vs;
        private Mock<IPathResolver> _pathResolver;
        private Mock<ISnapshotManager> _snapshot;
        private Mock<IFileSystem> _fileSystem;
        private Mock<ISyntaxCheckerFactory> _syntaxFactory;
        private RecordingSyntaxChecker _checker;
        private HashSet<string> _files;
        private Dictionary<string, string> _written;
        private int _snapshots;

        [SetUp]
        public void SetUp()
        {
            _files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _written = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            _snapshots = 0;

            _vs = new Mock<IVsDependencies>();
            _vs.Setup(v => v.IsSolutionOpen).Returns(true);
            _vs.Setup(v => v.GetSolutionDirectory()).Returns(SolutionDir);

            // Reported paths fall back to the path of the call, so the tests read the shape the model sent.
            _pathResolver = new Mock<IPathResolver>();

            _snapshot = new Mock<ISnapshotManager>();
            _snapshot
                .Setup(s => s.SnapshotFileAsync(It.IsAny<string>(), SnapshotChangeStatus.BeforeModify, It.IsAny<CancellationToken>()))
                .Callback(() => _snapshots++)
                .Returns(Task.CompletedTask);

            _fileSystem = new Mock<IFileSystem>();

            _checker = new RecordingSyntaxChecker();
            _syntaxFactory = new Mock<ISyntaxCheckerFactory>();
            _syntaxFactory.Setup(f => f.GetChecker(It.IsAny<string>())).Returns(_checker);
        }

        private InsertFileLines CreateTool() =>
            new InsertFileLines(_vs.Object, _pathResolver.Object, _snapshot.Object, _fileSystem.Object,
                _syntaxFactory.Object, new FakeToolPathResolver(_files.Contains));

        private static string Abs(string relative) => Path.Combine(SolutionDir, relative.Replace('/', '\\'));

        private string AddFile(string relative, string content, Encoding encoding = null, bool bom = false)
        {
            string absolute = Path.GetFullPath(Abs(relative));
            _files.Add(absolute);

            _fileSystem.Setup(f => f.FileExists(absolute)).Returns(true);
            _fileSystem
                .Setup(f => f.ReadAllTextWithDetectedEncodingAsync(absolute, It.IsAny<CancellationToken>()))
                .ReturnsAsync((content, encoding ?? Encoding.UTF8, bom));
            _fileSystem
                .Setup(f => f.WriteAllBytesWithEncodingAsync(absolute, It.IsAny<string>(), It.IsAny<Encoding>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Callback<string, string, Encoding, bool, CancellationToken>((path, text, enc, hasBom, ct) => _written[path] = text)
                .Returns(Task.CompletedTask);
            return absolute;
        }

        private void FailWrite(string absolute, Exception failure)
        {
            _fileSystem
                .Setup(f => f.WriteAllBytesWithEncodingAsync(absolute, It.IsAny<string>(), It.IsAny<Encoding>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(failure);
        }

        private static Dictionary<string, object> Batch(string insertsJson)
        {
            return new Dictionary<string, object> { ["inserts"] = JArray.Parse(insertsJson) };
        }

        private sealed class RecordingSyntaxChecker : ISyntaxChecker
        {
            public readonly List<string> Checked = new List<string>();

            public bool IsSyntaxValid(string sourceCode, out List<SyntaxError> errors)
            {
                Checked.Add(sourceCode);
                errors = null;
                return true;
            }
        }

        /// <summary>Resolves a path against the solution directory and reports a missing file like the real resolver.</summary>
        private sealed class FakeToolPathResolver : IToolPathResolver
        {
            private readonly Func<string, bool> _exists;

            public FakeToolPathResolver(Func<string, bool> exists)
            {
                _exists = exists;
            }

            public Task<ToolPathResult> ResolveAsync(object value, string parameterName, ToolPathKind kind, bool allowReplacement,
                string solutionDir, CancellationToken cancellationToken = default,
                Func<string, Task<IReadOnlyList<string>>> findProjectDirectoriesAsync = null)
            {
                if (!(value is string path) || string.IsNullOrWhiteSpace(path))
                    return Task.FromResult(ToolPathResult.Failed($"{parameterName} must be a non-empty path."));

                string absolute = Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(solutionDir ?? SolutionDir, path));
                return _exists(absolute)
                    ? Task.FromResult(new ToolPathResult { AbsolutePath = absolute })
                    : Task.FromResult(ToolPathResult.Failed($"File '{path}' not found."));
            }
        }

        // ── One element is the same write as the single call ──────────────────

        [TestCase("a\r\nb\r\nc", 2, "X", "a\r\nb\r\nX\r\nc")]
        [TestCase("a\r\nb", 1, "X\n\n", "a\r\nX\r\n\r\nb")]
        [TestCase("a", 5, "new", "a\n\n\n\n\nnew\n")]
        [TestCase("abc", 1, "X\n\n", "abc\nX\n\n")]
        [TestCase("", 0, "X", "X")]
        [TestCase("", 0, "\n", "\n")]
        [TestCase("a\rb\rc", 3, "X", "a\nb\nc\nX\n")]
        public async Task Batch_OneInsert_WritesTheSameBytesAsTheSingleCall(string content, int position, string newLines, string expected)
        {
            string absolute = AddFile("test.cs", content);

            var single = await CreateTool().ExecuteAsync(new Dictionary<string, object>
            {
                ["file_path"] = "test.cs",
                ["position"] = position,
                ["new_lines"] = newLines
            });

            Assert.That(((InsertLinesResponse)single).Success, Is.True);
            string singleText = _written[absolute];

            _written.Clear();

            string newLinesJson = JToken.FromObject(newLines).ToString(Formatting.None);
            var batch = await CreateTool().ExecuteAsync(Batch(
                @"[{""file_path"":""test.cs"",""position"":" + position + @",""new_lines"":" + newLinesJson + "}]"));

            var batchResponse = batch as InsertLinesBatchResponse;
            Assert.That(batchResponse.Success, Is.True, batchResponse.ErrorMessage);
            Assert.That(_written[absolute], Is.EqualTo(singleText), "the bulk write of one insert repeats the single write");
            Assert.That(_written[absolute], Is.EqualTo(expected));
        }

        // ── Several inserts of one file ───────────────────────────────────────

        [Test]
        public async Task Batch_SeveralInsertsInOneFile_AnyOrder_OneReadOneWriteOneSnapshotOneSyntaxCheck()
        {
            string absolute = AddFile("test.cs", "a\nb\nc");

            var result = await CreateTool().ExecuteAsync(Batch(
                @"[{""file_path"":""test.cs"",""position"":3,""new_lines"":""after c""}," +
                @"{""file_path"":""test.cs"",""position"":0,""new_lines"":""first""}," +
                @"{""file_path"":""test.cs"",""position"":1,""new_lines"":""after a""}]"));

            var batch = result as InsertLinesBatchResponse;
            Assert.That(batch.Success, Is.True, batch.ErrorMessage);
            Assert.That(batch.Files.Count, Is.EqualTo(1));
            Assert.That(batch.Files[0].LinesInserted, Is.EqualTo(3));
            Assert.That(_written[absolute], Is.EqualTo("first\na\nafter a\nb\nc\nafter c\n"));

            _fileSystem.Verify(f => f.ReadAllTextWithDetectedEncodingAsync(absolute, It.IsAny<CancellationToken>()), Times.Once);
            _fileSystem.Verify(f => f.WriteAllBytesWithEncodingAsync(absolute, It.IsAny<string>(), It.IsAny<Encoding>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Once);
            Assert.That(_snapshots, Is.EqualTo(1), "one snapshot per file");
            Assert.That(_checker.Checked.Count, Is.EqualTo(1), "one syntax check of the final text");
            Assert.That(_checker.Checked[0], Is.EqualTo(_written[absolute]));
        }

        [Test]
        public async Task Batch_SeveralFiles_DifferentSpellingsOfOnePath_AreOneFile()
        {
            string a = AddFile(@"src\A.cs", "a\nb");
            string b = AddFile(@"src\B.cs", "x\ny");

            var result = await CreateTool().ExecuteAsync(Batch(
                @"[{""file_path"":""src/A.cs"",""position"":1,""new_lines"":""A1""}," +
                @"{""file_path"":""src\\B.cs"",""position"":0,""new_lines"":""B0""}," +
                @"{""file_path"":""C:/solution/src/A.cs"",""position"":2,""new_lines"":""A2""}]"));

            var batch = result as InsertLinesBatchResponse;
            Assert.That(batch.Success, Is.True, batch.ErrorMessage);
            Assert.That(batch.Files.Count, Is.EqualTo(2), "two spellings of src/A.cs are one file");
            Assert.That(batch.Files[0].FilePath, Is.EqualTo("src/A.cs"));
            Assert.That(batch.Files[0].Inserts.Count, Is.EqualTo(2));

            Assert.That(_written[a], Is.EqualTo("a\nA1\nb\nA2\n"));
            Assert.That(_written[b], Is.EqualTo("B0\nx\ny"));
            Assert.That(_snapshots, Is.EqualTo(2));
        }

        // ── Anchors are resolved against the file as read ─────────────────────

        [Test]
        public async Task Batch_EveryAnchor_IsCheckedAgainstTheOriginalText()
        {
            string absolute = AddFile("test.cs", "a\nb\nanchor\nc");

            var result = await CreateTool().ExecuteAsync(Batch(
                @"[{""file_path"":""test.cs"",""position"":1,""new_lines"":""X1"",""expected_line"":""anchor""}," +
                @"{""file_path"":""test.cs"",""position"":2,""new_lines"":""X2"",""expected_line"":""c""}]"));

            var batch = result as InsertLinesBatchResponse;
            Assert.That(batch.Success, Is.True, batch.ErrorMessage);
            Assert.That(batch.Files[0].Inserts[0].AppliedPosition, Is.EqualTo(3), "the anchor is line 3 of the file as read");
            Assert.That(batch.Files[0].Inserts[1].AppliedPosition, Is.EqualTo(4), "the first insert must not shift the second anchor");
            Assert.That(_written[absolute], Is.EqualTo("a\nb\nanchor\nX1\nc\nX2\n"));
        }

        [Test]
        public async Task Batch_AnchorInNormalizedForm_ReportsNormalization()
        {
            string absolute = AddFile("test.cs", "a\nlabel\u00A0x\nc");

            var result = await CreateTool().ExecuteAsync(Batch(
                @"[{""file_path"":""test.cs"",""position"":3,""new_lines"":""X"",""expected_line"":""label x""}]"));

            var batch = result as InsertLinesBatchResponse;
            Assert.That(batch.Success, Is.True, batch.ErrorMessage);
            Assert.That(batch.Files[0].Inserts[0].MatchedWithNormalization, Is.True);
            Assert.That(batch.Files[0].Inserts[0].AutoCorrected, Is.True);
            Assert.That(_written[absolute], Is.EqualTo("a\nlabel\u00A0x\nX\nc"));
        }

        // ── Preparation errors write nothing ──────────────────────────────────

        [Test]
        public async Task Batch_TwoInsertsAtTheSamePosition_IsRejectedBeforeWriting()
        {
            AddFile("test.cs", "a\nb\nc");

            var result = await CreateTool().ExecuteAsync(Batch(
                @"[{""file_path"":""test.cs"",""position"":2,""new_lines"":""X1""}," +
                @"{""file_path"":""test.cs"",""position"":2,""new_lines"":""X2""}]"));

            var batch = result as InsertLinesBatchResponse;
            Assert.That(batch.Success, Is.False);
            Assert.That(batch.ErrorMessage, Does.Contain("Merge their text into one insert"));
            Assert.That(batch.FailedInsert, Is.EqualTo("inserts[1]"));
            Assert.That(_written, Is.Empty);
            Assert.That(_snapshots, Is.Zero);
        }

        [Test]
        public async Task Batch_TwoInsertionsAtPosition0OfAnEmptyFile_IsRejected()
        {
            AddFile("test.cs", "");

            var result = await CreateTool().ExecuteAsync(Batch(
                @"[{""file_path"":""test.cs"",""position"":0,""new_lines"":""X1""}," +
                @"{""file_path"":""test.cs"",""position"":0,""new_lines"":""X2""}]"));

            Assert.That(((InsertLinesBatchResponse)result).Success, Is.False);
            Assert.That(_written, Is.Empty);
        }

        [Test]
        public async Task Batch_InvalidItem_IsRejectedWithItsIndexBeforeWriting()
        {
            AddFile("test.cs", "a");

            var result = await CreateTool().ExecuteAsync(Batch(
                @"[{""file_path"":""test.cs"",""position"":1,""new_lines"":""X""},{""file_path"":""test.cs"",""new_lines"":""Y""}]"));

            var batch = result as InsertLinesBatchResponse;
            Assert.That(batch.Success, Is.False);
            Assert.That(batch.ErrorMessage, Does.StartWith("inserts[1]: position is required"));
            Assert.That(_written, Is.Empty);
        }

        [Test]
        public async Task Batch_OverTheLimit_IsRejected()
        {
            AddFile("test.cs", string.Join("\n", Enumerable.Range(1, 25).Select(i => "l" + i)));

            string items = string.Join(",", Enumerable.Range(1, 21)
                .Select(i => @"{""file_path"":""test.cs"",""position"":" + i + @",""new_lines"":""X" + i + @"""}"));

            var result = await CreateTool().ExecuteAsync(Batch("[" + items + "]"));

            var batch = result as InsertLinesBatchResponse;
            Assert.That(batch.Success, Is.False);
            Assert.That(batch.ErrorMessage, Does.Contain("At most 20 inserts per call (got 21)"));
        }

        [Test]
        public async Task Batch_EmptyArray_IsAValidationError()
        {
            var result = await CreateTool().ExecuteAsync(Batch("[]"));

            Assert.That(((InsertLinesBatchResponse)result).ErrorMessage, Is.EqualTo("Parameter 'inserts' has no inserts."));
        }

        [Test]
        public async Task Batch_AnchorFailureInTheLastFile_WritesNoFile()
        {
            AddFile("a.cs", "a\nb");
            AddFile("b.cs", "x\ny");

            var result = await CreateTool().ExecuteAsync(Batch(
                @"[{""file_path"":""a.cs"",""position"":1,""new_lines"":""X""}," +
                @"{""file_path"":""b.cs"",""position"":1,""new_lines"":""Y"",""expected_line"":""not in the file""}]"));

            var batch = result as InsertLinesBatchResponse;
            Assert.That(batch.Success, Is.False);
            Assert.That(batch.FailedInsert, Is.EqualTo("inserts[1]"));
            Assert.That(_written, Is.Empty, "the first file is not written either");
            Assert.That(_snapshots, Is.Zero);
            Assert.That(batch.Files.Select(f => f.ErrorMessage),
                Is.All.EqualTo("Not attempted: inserts[1] could not be applied, so no file was written."));
        }

        [Test]
        public async Task Batch_JsonEscapedExpectedLine_NamesTheEntryAndWritesNoFile()
        {
            AddFile("a.cs", "a\nb");
            AddFile("b.cs", "x\n    call(\"a\");\ny");

            var items = new JArray(
                new JObject { ["file_path"] = "a.cs", ["position"] = 1, ["new_lines"] = "X" },
                new JObject
                {
                    ["file_path"] = "b.cs", ["position"] = 2, ["new_lines"] = "Y",
                    ["expected_line"] = "    call(\\\"a\\\");"
                });

            var result = await CreateTool().ExecuteAsync(new Dictionary<string, object> { ["inserts"] = items });

            var batch = result as InsertLinesBatchResponse;
            Assert.That(batch.Success, Is.False);
            Assert.That(batch.FailedInsert, Is.EqualTo("inserts[1]"));
            Assert.That(batch.ExpectedLineJsonEscaped, Is.True);
            Assert.That(batch.ErrorMessage, Does.Contain("looks JSON-escaped"));
            Assert.That(_written, Is.Empty);
            Assert.That(_snapshots, Is.Zero);
        }

        // ── Top-level insert and duplicates ───────────────────────────────────

        [Test]
        public async Task Batch_TopLevelInsert_IsAppliedAsTheFirstEntry()
        {
            string absolute = AddFile("test.cs", "a\nb");

            var parameters = Batch(@"[{""file_path"":""test.cs"",""position"":1,""new_lines"":""X""}]");
            parameters["file_path"] = "test.cs";
            parameters["position"] = 2L;
            parameters["new_lines"] = "Y";

            var result = await CreateTool().ExecuteAsync(parameters);

            var batch = result as InsertLinesBatchResponse;
            Assert.That(batch.Success, Is.True, batch.ErrorMessage);
            Assert.That(_written[absolute], Is.EqualTo("a\nX\nb\nY\n"));
            Assert.That(batch.Files[0].Inserts[0].TopLevel, Is.True);
            Assert.That(batch.Files[0].Inserts[0].Index, Is.Null);
            Assert.That(batch.Files[0].Inserts[1].Index, Is.EqualTo(0));
        }

        [Test]
        public async Task Batch_TopLevelInsertWithoutPosition_IsRejectedWithItsLabel()
        {
            AddFile("test.cs", "a");

            var parameters = Batch(@"[{""file_path"":""test.cs"",""position"":1,""new_lines"":""X""}]");
            parameters["file_path"] = "test.cs";
            parameters["new_lines"] = "Y";

            var result = await CreateTool().ExecuteAsync(parameters);

            var batch = result as InsertLinesBatchResponse;
            Assert.That(batch.Success, Is.False);
            Assert.That(batch.ErrorMessage, Does.StartWith("the top-level insert: position is required"));
            Assert.That(_written, Is.Empty);
        }

        [Test]
        public async Task Batch_TopLevelNewLinesOfSpaces_IsAnInsert()
        {
            string absolute = AddFile("test.cs", "a\nb");

            var parameters = Batch(@"[{""file_path"":""test.cs"",""position"":2,""new_lines"":""Y""}]");
            parameters["file_path"] = "test.cs";
            parameters["position"] = 1L;
            parameters["new_lines"] = "   ";

            var result = await CreateTool().ExecuteAsync(parameters);

            var batch = result as InsertLinesBatchResponse;
            Assert.That(batch.Success, Is.True, batch.ErrorMessage);
            Assert.That(_written[absolute], Is.EqualTo("a\n   \nb\nY\n"));
        }

        [Test]
        public async Task Batch_TopLevelInsertRepeatedInTheArray_IsAppliedOnce()
        {
            string absolute = AddFile("test.cs", "a");

            var parameters = Batch(@"[{""file_path"":""test.cs"",""position"":1,""new_lines"":""X""}]");
            parameters["file_path"] = "test.cs";
            parameters["position"] = 1L;
            parameters["new_lines"] = "X";

            var result = await CreateTool().ExecuteAsync(parameters);

            var batch = result as InsertLinesBatchResponse;
            Assert.That(batch.Success, Is.True, batch.ErrorMessage);
            Assert.That(_written[absolute], Is.EqualTo("a\nX\n"));
            Assert.That(batch.Note, Does.Contain("inserts[0] repeats the top-level insert"));
        }

        [Test]
        public async Task Batch_ExactDuplicates_AreAppliedOnce()
        {
            string absolute = AddFile("test.cs", "a\nb");

            var result = await CreateTool().ExecuteAsync(Batch(
                @"[{""file_path"":""test.cs"",""position"":1,""new_lines"":""X""}," +
                @"{""file_path"":""test.cs"",""position"":1,""new_lines"":""X""}," +
                @"{""file_path"":""test.cs"",""position"":2,""new_lines"":""Y""}]"));

            var batch = result as InsertLinesBatchResponse;
            Assert.That(batch.Success, Is.True, batch.ErrorMessage);
            Assert.That(_written[absolute], Is.EqualTo("a\nX\nb\nY\n"));
            Assert.That(batch.Note, Does.Contain("inserts[1] repeats inserts[0]"));
            Assert.That(batch.Files[0].Inserts.Select(i => i.Index), Is.EqualTo(new int?[] { 0, 2 }));
        }

        [Test]
        public async Task Batch_LimitCountsInsertsAfterExactDuplicates()
        {
            AddFile("test.cs", string.Join("\n", Enumerable.Range(1, 25).Select(i => "l" + i)));

            string items = string.Join(",", Enumerable.Range(1, 20)
                .Select(i => @"{""file_path"":""test.cs"",""position"":" + i + @",""new_lines"":""X" + i + @"""}"));
            items += @",{""file_path"":""test.cs"",""position"":1,""new_lines"":""X1""}";

            var result = await CreateTool().ExecuteAsync(Batch("[" + items + "]"));

            var batch = result as InsertLinesBatchResponse;
            Assert.That(batch.Success, Is.True, batch.ErrorMessage);
            Assert.That(batch.Note, Does.Contain("inserts[20] repeats inserts[0]"));
        }

        [Test]
        public async Task Batch_SameTextAtTheSamePlace_ThroughAnotherPathSpelling_IsAppliedOnce()
        {
            string absolute = AddFile("test.cs", "a");

            var result = await CreateTool().ExecuteAsync(Batch(
                @"[{""file_path"":""test.cs"",""position"":1,""new_lines"":""X""}," +
                @"{""file_path"":""./test.cs"",""position"":1,""new_lines"":""X""}]"));

            var batch = result as InsertLinesBatchResponse;
            Assert.That(batch.Success, Is.True, batch.ErrorMessage);
            Assert.That(_written[absolute], Is.EqualTo("a\nX\n"));
            Assert.That(batch.Note, Does.Contain("inserts[1] inserts the same text as inserts[0]"));
            Assert.That(batch.Files[0].Inserts.Count, Is.EqualTo(1));
        }

        [Test]
        public async Task Batch_TopLevelFilePathPlaceholder_IsIgnoredWithANote()
        {
            string absolute = AddFile("test.cs", "a");

            var parameters = Batch(@"[{""file_path"":""test.cs"",""position"":1,""new_lines"":""X""}]");
            parameters["file_path"] = "test.cs";

            var result = await CreateTool().ExecuteAsync(parameters);

            var batch = result as InsertLinesBatchResponse;
            Assert.That(batch.Success, Is.True, batch.ErrorMessage);
            Assert.That(batch.Note, Does.Contain("top-level file_path was ignored"));
            Assert.That(_written[absolute], Is.EqualTo("a\nX\n"));
        }

        [Test]
        public async Task Batch_DefaultsOfTheSingleForm_AreIgnoredWithoutANote()
        {
            string absolute = AddFile("test.cs", "a");

            var parameters = Batch(@"[{""file_path"":""test.cs"",""position"":1,""new_lines"":""X""}]");
            parameters["file_path"] = "";
            parameters["position"] = 0L;
            parameters["new_lines"] = "";
            parameters["expected_line"] = "";

            var result = await CreateTool().ExecuteAsync(parameters);

            var batch = result as InsertLinesBatchResponse;
            Assert.That(batch.Success, Is.True, batch.ErrorMessage);
            Assert.That(batch.Note, Is.Null);
            Assert.That(_written[absolute], Is.EqualTo("a\nX\n"));
        }

        [Test]
        public async Task Batch_TopLevelPositionWithoutNewLines_IsIgnoredWithANote()
        {
            string absolute = AddFile("test.cs", "a\nb");

            var parameters = Batch(@"[{""file_path"":""test.cs"",""position"":1,""new_lines"":""X""}]");
            parameters["position"] = 5L;
            parameters["expected_line"] = "b";
            parameters["new_lines"] = "";

            var result = await CreateTool().ExecuteAsync(parameters);

            var batch = result as InsertLinesBatchResponse;
            Assert.That(batch.Success, Is.True, batch.ErrorMessage);
            Assert.That(batch.Note, Does.Contain("top-level position, expected_line were ignored"));
            Assert.That(_written[absolute], Is.EqualTo("a\nX\nb"));
        }

        // ── Padding ───────────────────────────────────────────────────────────

        [Test]
        public async Task Batch_PaddingUpToTheCap_IsAllowed_PastItIsRejected()
        {
            AddFile("test.cs", "a");

            var allowed = await CreateTool().ExecuteAsync(Batch(@"[{""file_path"":""test.cs"",""position"":51,""new_lines"":""X""}]"));
            Assert.That(((InsertLinesBatchResponse)allowed).Success, Is.True);

            var rejected = await CreateTool().ExecuteAsync(Batch(@"[{""file_path"":""test.cs"",""position"":52,""new_lines"":""X""}]"));
            var batch = rejected as InsertLinesBatchResponse;
            Assert.That(batch.Success, Is.False);
            Assert.That(batch.ErrorMessage, Does.Contain("at most 50"));
        }

        [Test]
        public async Task Batch_SeveralPositionsPastTheEnd_PadToTheLargestOnce()
        {
            string absolute = AddFile("test.cs", "a");

            var result = await CreateTool().ExecuteAsync(Batch(
                @"[{""file_path"":""test.cs"",""position"":3,""new_lines"":""A3""}," +
                @"{""file_path"":""test.cs"",""position"":5,""new_lines"":""A5""}]"));

            Assert.That(((InsertLinesBatchResponse)result).Success, Is.True);
            Assert.That(_written[absolute], Is.EqualTo("a\n\n\nA3\n\n\nA5\n"));
        }

        [Test]
        public async Task Batch_EarlyInsertDoesNotWidenThePaddingOfALaterOne()
        {
            // 40 lines of text: position 80 needs 40 empty lines on its own, but the second insert would need 70.
            AddFile("test.cs", string.Join("\n", Enumerable.Range(1, 40).Select(i => "l" + i)));

            var result = await CreateTool().ExecuteAsync(Batch(
                @"[{""file_path"":""test.cs"",""position"":80,""new_lines"":""X""}," +
                @"{""file_path"":""test.cs"",""position"":110,""new_lines"":""Y""}]"));

            var batch = result as InsertLinesBatchResponse;
            Assert.That(batch.Success, Is.False);
            Assert.That(batch.ErrorMessage, Does.Contain("70 line(s) past the end"));
            Assert.That(_written, Is.Empty);
        }

        // ── Encoding, BOM and line endings ────────────────────────────────────

        [Test]
        public async Task Batch_PreservesEncodingBomAndLineEndings()
        {
            Encoding windows1251 = Encoding.GetEncoding(1251);
            string absolute = AddFile("test.cs", "a\r\nb\r\n", windows1251, bom: true);

            var result = await CreateTool().ExecuteAsync(Batch(
                @"[{""file_path"":""test.cs"",""position"":1,""new_lines"":""X""}," +
                @"{""file_path"":""test.cs"",""position"":2,""new_lines"":""Y""}]"));

            Assert.That(((InsertLinesBatchResponse)result).Success, Is.True);
            Assert.That(_written[absolute], Is.EqualTo("a\r\nX\r\nb\r\nY\r\n"));
            _fileSystem.Verify(f => f.WriteAllBytesWithEncodingAsync(
                absolute, It.IsAny<string>(), windows1251, true, It.IsAny<CancellationToken>()), Times.Once);
        }

        // ── Partial results ───────────────────────────────────────────────────

        [Test]
        public async Task Batch_WriteFailureAfterTheFirstFile_ReportsThePartialResult()
        {
            AddFile("a.cs", "a\nb");
            string b = AddFile("b.cs", "x\ny");
            AddFile("c.cs", "q\nr");
            FailWrite(b, new IOException("The process cannot access the file."));

            var result = await CreateTool().ExecuteAsync(Batch(
                @"[{""file_path"":""a.cs"",""position"":1,""new_lines"":""X""}," +
                @"{""file_path"":""b.cs"",""position"":1,""new_lines"":""Y""}," +
                @"{""file_path"":""c.cs"",""position"":1,""new_lines"":""Z""}]"));

            var batch = result as InsertLinesBatchResponse;
            Assert.That(batch.Success, Is.False);
            Assert.That(batch.PartialSuccess, Is.True);
            Assert.That(batch.Files[0].Status, Is.EqualTo(InsertFileResult.StatusWritten));
            Assert.That(batch.Files[1].Status, Is.EqualTo(InsertFileResult.StatusFailed));
            Assert.That(batch.Files[1].ErrorMessage, Does.Contain("cannot access the file").And.Contain("Re-read the file"));
            Assert.That(batch.Files[2].Status, Is.EqualTo(InsertFileResult.StatusNotAttempted));
            Assert.That(_written.Keys, Is.EquivalentTo(new[] { Abs("a.cs") }), "the third file is not written");
            Assert.That(batch.Files[2].LinesInserted, Is.Zero);
            Assert.That(batch.Files[1].ErrorMessage, Does.Not.Contain("No other file"), "a.cs was written before b.cs failed");
            Assert.That(batch.ErrorMessage, Does.StartWith("'b.cs': Writing failed: The process cannot access the file")
                .And.EndWith("Written: a.cs. Not attempted: c.cs."));
        }

        [Test]
        public async Task Batch_CancellationDuringTheFirstWrite_StopsWithoutTouchingTheRest()
        {
            AddFile("a.cs", "a\nb");
            AddFile("b.cs", "x\ny");
            FailWrite(Abs("a.cs"), new OperationCanceledException());

            var result = await CreateTool().ExecuteAsync(Batch(
                @"[{""file_path"":""a.cs"",""position"":1,""new_lines"":""X""}," +
                @"{""file_path"":""b.cs"",""position"":1,""new_lines"":""Y""}]"));

            var batch = result as InsertLinesBatchResponse;
            Assert.That(batch.Success, Is.False);
            Assert.That(batch.PartialSuccess, Is.Null, "nothing was written");
            Assert.That(batch.Files[0].Status, Is.EqualTo(InsertFileResult.StatusFailed));
            Assert.That(batch.Files[1].Status, Is.EqualTo(InsertFileResult.StatusNotAttempted));
            Assert.That(_written, Is.Empty);
        }

        [Test]
        public async Task Batch_CancellationAfterTheFirstWrite_MarksTheRestNotAttempted()
        {
            string a = AddFile("a.cs", "a\nb");
            AddFile("b.cs", "x\ny");
            AddFile("c.cs", "q\nr");

            using (var cts = new CancellationTokenSource())
            {
                _fileSystem
                    .Setup(f => f.WriteAllBytesWithEncodingAsync(a, It.IsAny<string>(), It.IsAny<Encoding>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                    .Callback<string, string, Encoding, bool, CancellationToken>((path, text, enc, hasBom, ct) =>
                    {
                        _written[path] = text;
                        cts.Cancel();
                    })
                    .Returns(Task.CompletedTask);

                var result = await CreateTool().ExecuteAsync(Batch(
                    @"[{""file_path"":""a.cs"",""position"":1,""new_lines"":""X""}," +
                    @"{""file_path"":""b.cs"",""position"":1,""new_lines"":""Y""}," +
                    @"{""file_path"":""c.cs"",""position"":1,""new_lines"":""Z""}]"), cts.Token);

                var batch = result as InsertLinesBatchResponse;
                Assert.That(batch.Success, Is.False);
                Assert.That(batch.PartialSuccess, Is.True);
                Assert.That(batch.Files.Select(f => f.Status), Is.EqualTo(new[]
                {
                    InsertFileResult.StatusWritten, InsertFileResult.StatusNotAttempted, InsertFileResult.StatusNotAttempted
                }));
                Assert.That(batch.Files[1].ErrorMessage, Does.Contain("cancelled").And.Contain("not changed"));
                Assert.That(batch.ErrorMessage, Is.EqualTo("The call was cancelled. Written: a.cs. Not attempted: b.cs, c.cs."));
                Assert.That(_written.Keys, Is.EquivalentTo(new[] { a }));
                Assert.That(_snapshots, Is.EqualTo(1));
            }
        }

        [Test]
        public async Task Batch_SnapshotFailure_ReportsTheFileUnchanged()
        {
            string a = AddFile("a.cs", "a\nb");
            string b = AddFile("b.cs", "x\ny");
            AddFile("c.cs", "q\nr");
            _snapshot
                .Setup(s => s.SnapshotFileAsync(b, SnapshotChangeStatus.BeforeModify, It.IsAny<CancellationToken>()))
                .ThrowsAsync(new IOException("Snapshot storage is full."));

            var result = await CreateTool().ExecuteAsync(Batch(
                @"[{""file_path"":""a.cs"",""position"":1,""new_lines"":""X""}," +
                @"{""file_path"":""b.cs"",""position"":1,""new_lines"":""Y""}," +
                @"{""file_path"":""c.cs"",""position"":1,""new_lines"":""Z""}]"));

            var batch = result as InsertLinesBatchResponse;
            Assert.That(batch.PartialSuccess, Is.True);
            Assert.That(batch.Files[1].Status, Is.EqualTo(InsertFileResult.StatusFailed));
            Assert.That(batch.Files[1].ErrorMessage, Does.Contain("Snapshot storage is full").And.Contain("The file was not changed"));
            Assert.That(batch.Files[2].Status, Is.EqualTo(InsertFileResult.StatusNotAttempted));
            Assert.That(_written.Keys, Is.EquivalentTo(new[] { a }));
        }

        [Test]
        public async Task Batch_CompletionMessage_NamesFilesInsertsAndLines()
        {
            AddFile("a.cs", "a\nb");
            AddFile("b.cs", "x\ny");

            var result = await CreateTool().ExecuteAsync(Batch(
                @"[{""file_path"":""a.cs"",""position"":1,""new_lines"":""X""}," +
                @"{""file_path"":""b.cs"",""position"":1,""new_lines"":""Y1\nY2""}]"));

            Assert.That(CreateTool().GetCompletionMessage(result),
                Is.EqualTo("2 inserts applied to 2 files, 3 lines inserted."));
        }
    }
}
