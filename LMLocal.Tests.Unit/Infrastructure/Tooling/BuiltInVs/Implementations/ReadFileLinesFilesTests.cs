using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LMLocal.Application.SubAgents.ReadRefs;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using Moq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>
    /// read_file_lines with 'files': several ranges in one call, one block per range.
    /// </summary>
    [TestFixture]
    public class ReadFileLinesFilesTests
    {
        private string _tempDir;
        private ReadFileLines _reader;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "LMLocalReadFiles", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);

            var vsMock = new Mock<IVsDependencies>();
            vsMock.Setup(v => v.IsSolutionOpen).Returns(true);
            vsMock.Setup(v => v.GetSolutionDirectory()).Returns(_tempDir);

            _reader = new ReadFileLines(vsMock.Object, new PathResolver(), new DefaultFileSystem());

            File.WriteAllText(Path.Combine(_tempDir, "a.txt"), "a1\na2\na3\na4\na5\n");
            File.WriteAllText(Path.Combine(_tempDir, "b.txt"), "b1\nb2\nb3\n");
        }

        [TearDown]
        public void TearDown()
        {
            try { Directory.Delete(_tempDir, true); } catch { }
        }

        private static JObject Range(string file, int start, int end)
        {
            return new JObject { ["file_path"] = file, ["start_line"] = start, ["end_line"] = end };
        }

        private async Task<ReadFileLines.ReadFilesResponse> ReadFilesAsync(object files, Dictionary<string, object> extra = null)
        {
            var parameters = extra ?? new Dictionary<string, object>();
            parameters["files"] = files;
            var result = await _reader.ExecuteAsync(parameters);
            Assert.That(result, Is.TypeOf<ReadFileLines.ReadFilesResponse>());
            return (ReadFileLines.ReadFilesResponse)result;
        }

        [Test]
        public async Task Files_ReturnsOneBlockPerRangeInOrder()
        {
            var response = await ReadFilesAsync(new JArray(Range("b.txt", 2, 3), Range("a.txt", 1, 2), Range("a.txt", 4, 99)));

            Assert.That(response.Success, Is.True);
            Assert.That(response.Files.Select(f => f.FilePath), Is.EqualTo(new[] { "b.txt", "a.txt", "a.txt" }));
            Assert.That(response.Files[0].Content.Select(l => l.Text), Is.EqualTo(new[] { "b2", "b3" }));
            Assert.That(response.Files[1].Content.Select(l => l.LineNumber), Is.EqualTo(new[] { 1, 2 }));
            Assert.That(response.Files[1].HasMoreResults, Is.True);
            Assert.That(response.Files[2].Content.Select(l => l.Text), Is.EqualTo(new[] { "a4", "a5" }));
            Assert.That(response.Files[2].TotalLines, Is.EqualTo(5));
            Assert.That(_reader.GetCompletionMessage(response), Is.EqualTo("Read 6 lines from 3 of 3 ranges."));
        }

        [Test]
        public async Task Files_FailedEntryFailsOnlyItsBlock()
        {
            var response = await ReadFilesAsync(new JArray(Range("missing.txt", 1, 5), Range("a.txt", 1, 1),
                new JObject { ["file_path"] = "b.txt", ["start_line"] = 3, ["end_line"] = 1 }));

            Assert.That(response.Success, Is.True);
            Assert.That(response.Files[0].Success, Is.False);
            Assert.That(response.Files[0].ErrorMessage, Does.Contain("File not found"));
            Assert.That(response.Files[1].Success, Is.True);
            Assert.That(response.Files[2].ErrorMessage, Does.Contain("end_line must be greater"));
            Assert.That(_reader.GetCompletionMessage(response), Does.StartWith("Read 1 line from 1 of 3 ranges (2 failed: File not found"));
        }

        [Test]
        public async Task Files_WrongFolderOfTheOnlyFile_ReadsItAndNamesTheRealPath()
        {
            Directory.CreateDirectory(Path.Combine(_tempDir, "sub"));
            File.WriteAllText(Path.Combine(_tempDir, "sub", "c.txt"), "c1\nc2\n");

            var response = await ReadFilesAsync(new JArray(Range(@"other\c.txt", 2, 2), Range("a.txt", 1, 1)));

            Assert.That(response.Files[0].Success, Is.True);
            Assert.That(response.Files[0].FilePath, Is.EqualTo(@"sub\c.txt"));
            Assert.That(response.Files[0].Content.Select(l => l.Text), Is.EqualTo(new[] { "c2" }));
            Assert.That(response.Files[0].Note, Is.EqualTo(
                @"Path 'other\c.txt' does not exist; used 'sub\c.txt', the only file with that name in the solution. Cite this path."));
            Assert.That(response.Files[1].Note, Is.Null, "a path that exists has no note");
        }

        [Test]
        public async Task SingleCall_WrongFolderOfTheOnlyFile_ReadsItWithTheSameLineRange()
        {
            Directory.CreateDirectory(Path.Combine(_tempDir, "sub"));
            File.WriteAllText(Path.Combine(_tempDir, "sub", "c.txt"), "c1\nc2\nc3\n");

            var result = await _reader.ExecuteAsync(new Dictionary<string, object>
            {
                ["file_path"] = "c.txt", ["start_line"] = 2, ["end_line"] = 3
            });

            var block = (ReadFileLines.FileLinesResponse)result;
            Assert.That(block.Success, Is.True);
            Assert.That(block.FilePath, Is.EqualTo(@"sub\c.txt"));
            Assert.That(block.Content.Select(l => l.LineNumber), Is.EqualTo(new[] { 2, 3 }));
            Assert.That(block.Note, Does.Contain("used 'sub\\c.txt'"));
            Assert.That(JsonConvert.SerializeObject(block), Does.Contain("\"note\":"));
        }

        [Test]
        public async Task Files_WrongFolderOfSeveralFiles_StaysAnErrorThatListsThem()
        {
            Directory.CreateDirectory(Path.Combine(_tempDir, "sub"));
            Directory.CreateDirectory(Path.Combine(_tempDir, "lib"));
            File.WriteAllText(Path.Combine(_tempDir, "sub", "c.txt"), "c1\n");
            File.WriteAllText(Path.Combine(_tempDir, "lib", "c.txt"), "c1\n");

            var response = await ReadFilesAsync(new JArray(Range(@"other\c.txt", 1, 1)));

            Assert.That(response.Files[0].Success, Is.False);
            Assert.That(response.Files[0].ErrorMessage, Does.StartWith("File not found: "));
            Assert.That(response.Files[0].ErrorMessage, Does.Contain("Files named 'c.txt' exist at"));
        }

        [Test]
        public async Task Files_ExistingPath_HasNoNoteInJson()
        {
            var response = await ReadFilesAsync(new JArray(Range("a.txt", 1, 1)));

            Assert.That(response.Files[0].Note, Is.Null);
            Assert.That(JsonConvert.SerializeObject(response), Does.Not.Contain("\"note\""));
        }

        [Test]
        public async Task Files_AllFailed_IsNotSuccess()
        {
            var response = await ReadFilesAsync(new JArray(Range("missing.txt", 1, 5)));

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Does.Contain("No range was read"));
            Assert.That(_reader.GetCompletionMessage(response), Does.StartWith("Read lines failed: File not found"));
        }

        [Test]
        public async Task Files_OneRange_MessageSaysOneRange()
        {
            var response = await ReadFilesAsync(new JArray(Range("a.txt", 1, 3)));

            Assert.That(_reader.GetCompletionMessage(response), Is.EqualTo("Read 3 lines from 1 range."));
        }

        [Test]
        public async Task Files_AsJsonString_IsParsed()
        {
            var response = await ReadFilesAsync("[{\"file_path\":\"a.txt\",\"start_line\":1,\"end_line\":1}]");

            Assert.That(response.Files.Single().Content.Single().Text, Is.EqualTo("a1"));
        }

        [Test]
        public async Task Files_WithTopLevelFilePath_ReadsItFirst()
        {
            var response = await ReadFilesAsync(new JArray(Range("a.txt", 1, 1)), new Dictionary<string, object>
            {
                ["file_path"] = "b.txt",
                ["start_line"] = 1,
                ["end_line"] = 1
            });

            Assert.That(response.Files.Select(f => f.FilePath), Is.EqualTo(new[] { "b.txt", "a.txt" }));
        }

        [Test]
        public async Task Files_EmptyTopLevelFilePath_IsIgnored()
        {
            var response = await ReadFilesAsync(new JArray(Range("a.txt", 1, 1)), new Dictionary<string, object>
            {
                ["file_path"] = "",
                ["start_line"] = 1,
                ["end_line"] = 1
            });

            Assert.That(response.Files.Select(f => f.FilePath), Is.EqualTo(new[] { "a.txt" }));
            Assert.That(response.Files.All(f => f.Success), Is.True);
        }

        [Test]
        public async Task Files_TopLevelRangeRepeatedInFiles_IsReadOnce()
        {
            var response = await ReadFilesAsync(new JArray(Range("a.txt", 1, 1), Range("b.txt", 1, 1)), new Dictionary<string, object>
            {
                ["file_path"] = "A.txt",
                ["start_line"] = 1,
                ["end_line"] = 1
            });

            Assert.That(response.Files.Select(f => f.FilePath), Is.EqualTo(new[] { "a.txt", "b.txt" }));
        }

        [Test]
        public async Task Files_TopLevelSameFileOtherRange_IsStillRead()
        {
            var response = await ReadFilesAsync(new JArray(Range("a.txt", 1, 1)), new Dictionary<string, object>
            {
                ["file_path"] = "a.txt",
                ["start_line"] = 2,
                ["end_line"] = 2
            });

            Assert.That(response.Files, Has.Count.EqualTo(2));
        }

        [Test]
        public async Task Files_TopLevelPathWithoutBoundsNamingAFilesFile_IsNotRead()
        {
            var response = await ReadFilesAsync(new JArray(Range("a.txt", 2, 3)), new Dictionary<string, object>
            {
                ["file_path"] = "A.txt"
            });

            Assert.That(response.Files, Has.Count.EqualTo(1));
            Assert.That(response.Files[0].Content.Select(l => l.Text), Is.EqualTo(new[] { "a2", "a3" }));
        }

        [Test]
        public async Task Files_TopLevelPathWithNullBoundsNamingAFilesFile_IsNotRead()
        {
            foreach (object bound in new object[] { null, JValue.CreateNull(), JValue.CreateUndefined() })
            {
                var response = await ReadFilesAsync(new JArray(Range("a.txt", 2, 3)), new Dictionary<string, object>
                {
                    ["file_path"] = "A.txt",
                    ["start_line"] = bound,
                    ["end_line"] = bound
                });

                Assert.That(response.Files, Has.Count.EqualTo(1), bound == null ? "null" : ((JValue)bound).Type.ToString());
                Assert.That(response.Files[0].Content.Select(l => l.Text), Is.EqualTo(new[] { "a2", "a3" }));
            }
        }

        [Test]
        public async Task Files_TopLevelPathWithoutBoundsOtherFile_IsStillRead()
        {
            var response = await ReadFilesAsync(new JArray(Range("a.txt", 1, 1)), new Dictionary<string, object>
            {
                ["file_path"] = "b.txt"
            });

            Assert.That(response.Files.Select(f => f.FilePath), Is.EqualTo(new[] { "b.txt", "a.txt" }));
        }

        [Test]
        public async Task Files_TopLevelRangeRepeatedWithOtherSlashes_IsReadOnce()
        {
            Directory.CreateDirectory(Path.Combine(_tempDir, "Dir"));
            File.WriteAllText(Path.Combine(_tempDir, "Dir", "c.txt"), "c1\nc2\n");

            var response = await ReadFilesAsync(new JArray(Range("Dir/c.txt", 1, 1)), new Dictionary<string, object>
            {
                ["file_path"] = "Dir\\c.txt",
                ["start_line"] = 1,
                ["end_line"] = 1
            });

            Assert.That(response.Files, Has.Count.EqualTo(1));
        }

        [Test]
        public async Task Files_TopLevelRangeRepeatedWithTextBounds_IsReadOnce()
        {
            var response = await ReadFilesAsync(new JArray(Range("a.txt", 1, 1)), new Dictionary<string, object>
            {
                ["file_path"] = "a.txt",
                ["start_line"] = "1",
                ["end_line"] = " 1 "
            });

            Assert.That(response.Files, Has.Count.EqualTo(1));
            Assert.That(response.Files[0].Success, Is.True, response.Files[0].ErrorMessage);
        }

        [Test]
        public async Task Files_FractionalStartInFiles_DoesNotDropTheTopLevelRange()
        {
            var item = new JObject { ["file_path"] = "a.txt", ["start_line"] = 1.0, ["end_line"] = 1 };
            var response = await ReadFilesAsync(new JArray(item), new Dictionary<string, object>
            {
                ["file_path"] = "a.txt",
                ["start_line"] = 1,
                ["end_line"] = 1
            });

            Assert.That(response.Files, Has.Count.EqualTo(2));
            Assert.That(response.Files[0].Success, Is.True, response.Files[0].ErrorMessage);
            Assert.That(response.Files[0].Content.Select(l => l.Text), Is.EqualTo(new[] { "a1" }));
            Assert.That(response.Files[1].ErrorMessage, Is.EqualTo("start_line parameter must be an integer."));
        }

        [Test]
        public async Task Files_FractionalTopLevelStart_DoesNotDropTheFilesRange()
        {
            var response = await ReadFilesAsync(new JArray(Range("a.txt", 1, 1)), new Dictionary<string, object>
            {
                ["file_path"] = "a.txt",
                ["start_line"] = 1.0,
                ["end_line"] = 1
            });

            Assert.That(response.Files, Has.Count.EqualTo(2));
            Assert.That(response.Files[0].ErrorMessage, Is.EqualTo("start_line parameter must be an integer."));
            Assert.That(response.Files[1].Success, Is.True, response.Files[1].ErrorMessage);
        }

        [Test]
        public async Task Files_FractionalEndInFiles_DoesNotDropTheTopLevelRange()
        {
            var item = new JObject { ["file_path"] = "a.txt", ["start_line"] = 1, ["end_line"] = 1.0 };
            var response = await ReadFilesAsync(new JArray(item), new Dictionary<string, object>
            {
                ["file_path"] = "a.txt",
                ["start_line"] = 1,
                ["end_line"] = 1
            });

            Assert.That(response.Files, Has.Count.EqualTo(2));
            Assert.That(response.Files[0].Success, Is.True, response.Files[0].ErrorMessage);
            Assert.That(response.Files[1].ErrorMessage, Is.EqualTo("end_line parameter must be an integer."));
        }

        [Test]
        public async Task Files_NumericPathInFiles_DoesNotDropTheTopLevelStringPath()
        {
            File.WriteAllText(Path.Combine(_tempDir, "123"), "n1\nn2\n");
            var item = new JObject { ["file_path"] = 123, ["start_line"] = 1, ["end_line"] = 1 };

            var response = await ReadFilesAsync(new JArray(item), new Dictionary<string, object>
            {
                ["file_path"] = "123",
                ["start_line"] = 1,
                ["end_line"] = 1
            });

            Assert.That(response.Files, Has.Count.EqualTo(2));
            Assert.That(response.Files[0].Success, Is.True, response.Files[0].ErrorMessage);
            Assert.That(response.Files[1].Success, Is.False);
        }

        [Test]
        public async Task Files_NumericPathInFiles_DoesNotDropTheUnboundedTopLevelPath()
        {
            File.WriteAllText(Path.Combine(_tempDir, "123"), "n1\nn2\n");
            var item = new JObject { ["file_path"] = 123, ["start_line"] = 1, ["end_line"] = 1 };

            var response = await ReadFilesAsync(new JArray(item), new Dictionary<string, object> { ["file_path"] = "123" });

            Assert.That(response.Files, Has.Count.EqualTo(2));
            Assert.That(response.Files[0].Success, Is.True, response.Files[0].ErrorMessage);
        }

        [Test]
        public async Task Single_EndBelowStartNearInt32Max_HintHasNoNumberBeyondInt32()
        {
            var result = (ReadFileLines.FileLinesResponse)await _reader.ExecuteAsync(new Dictionary<string, object>
            {
                ["file_path"] = "a.txt",
                ["start_line"] = int.MaxValue,
                ["end_line"] = 2
            });

            Assert.That(result.ErrorMessage, Does.EndWith($"not a line count: omit end_line to read from line {int.MaxValue}."));
            Assert.That(result.ErrorMessage, Does.Not.Contain("2147483648"));
        }

        [Test]
        public async Task Single_StartAtInt32Max_DefaultEndStaysWithinInt32()
        {
            var result = (ReadFileLines.FileLinesResponse)await _reader.ExecuteAsync(new Dictionary<string, object> { ["file_path"] = "a.txt", ["start_line"] = int.MaxValue });

            Assert.That(result.ErrorMessage ?? string.Empty, Does.Not.Contain("end_line must be greater than or equal to start_line"));
            Assert.That(_reader.GetProcessingMessage(new Dictionary<string, object> { ["file_path"] = "a.txt", ["start_line"] = int.MaxValue }),
                Does.Contain($"{int.MaxValue}-{int.MaxValue}"));
        }

        [Test]
        public async Task Files_NotArrayOrTooMany_IsTopLevelError()
        {
            var notArray = await ReadFilesAsync(Range("a.txt", 1, 1));
            Assert.That(notArray.Success, Is.False);
            Assert.That(notArray.ErrorMessage, Does.Contain("array of objects"));

            var itemNotObject = await ReadFilesAsync(new JArray("a.txt"));
            Assert.That(itemNotObject.ErrorMessage, Does.Contain("must be an object"));

            var empty = await ReadFilesAsync(new JArray());
            Assert.That(empty.ErrorMessage, Does.Contain("no entries"));

            var many = await ReadFilesAsync(new JArray(Enumerable.Range(1, ReadFileLines.MaxFiles + 1).Select(i => (object)Range("a.txt", 1, 1)).ToArray()));
            Assert.That(many.ErrorMessage, Does.StartWith($"At most {ReadFileLines.MaxFiles} ranges per call (got {ReadFileLines.MaxFiles + 1})."));
        }

        [Test]
        public async Task SingleRead_WithoutFiles_IsUnchanged()
        {
            var result = await _reader.ExecuteAsync(new Dictionary<string, object> { ["file_path"] = "a.txt", ["start_line"] = 1, ["end_line"] = 2 });

            Assert.That(result, Is.TypeOf<ReadFileLines.FileLinesResponse>());
            Assert.That(JObject.FromObject(result).Property("files"), Is.Null);
        }

        [Test]
        public void ProcessingMessage_ListsTheRanges()
        {
            var message = _reader.GetProcessingMessage(new Dictionary<string, object>
            {
                ["files"] = new JArray(Range("a.txt", 1, 20), Range("b.txt", 5, 9))
            });

            Assert.That(message, Is.EqualTo("Reading 'a.txt' 1-20, 'b.txt' 5-9... "));
        }

        // ---- omitted start_line / end_line --------------------------------------------------

        private void WriteLongFile(int lines)
        {
            File.WriteAllText(Path.Combine(_tempDir, "long.txt"),
                string.Join("\n", Enumerable.Range(1, lines).Select(i => "l" + i)) + "\n");
        }

        [Test]
        public async Task Single_NoEndLine_ReadsDefaultWindowFromStart()
        {
            WriteLongFile(450);

            var result = (ReadFileLines.FileLinesResponse)await _reader.ExecuteAsync(new Dictionary<string, object> { ["file_path"] = "long.txt", ["start_line"] = 101 });

            Assert.That(result.Success, Is.True, result.ErrorMessage);
            Assert.That(result.Content.First().LineNumber, Is.EqualTo(101));
            Assert.That(result.Content.Last().LineNumber, Is.EqualTo(100 + ReadFileLines.DefaultWindowLines));
            Assert.That(result.HasMoreResults, Is.True);
            Assert.That(result.TotalLines, Is.EqualTo(450));
        }

        [Test]
        public async Task Single_NoStartAndNoEnd_ReadsDefaultWindowFromLineOne()
        {
            WriteLongFile(450);

            var result = (ReadFileLines.FileLinesResponse)await _reader.ExecuteAsync(new Dictionary<string, object>
            {
                ["file_path"] = "long.txt",
                ["start_line"] = null,
                ["end_line"] = JValue.CreateNull()
            });

            Assert.That(result.Success, Is.True, result.ErrorMessage);
            Assert.That(result.Content.Count, Is.EqualTo(ReadFileLines.DefaultWindowLines));
            Assert.That(result.Content.First().LineNumber, Is.EqualTo(1));
        }

        [Test]
        public async Task Single_NoEndLine_ShortFileReadsToTheEnd()
        {
            var result = (ReadFileLines.FileLinesResponse)await _reader.ExecuteAsync(new Dictionary<string, object> { ["file_path"] = "a.txt" });

            Assert.That(result.Content.Select(l => l.Text), Is.EqualTo(new[] { "a1", "a2", "a3", "a4", "a5" }));
            Assert.That(result.HasMoreResults, Is.False);
            Assert.That(result.TotalLines, Is.EqualTo(5));
        }

        [Test]
        public async Task Single_NonIntegerBound_IsStillError()
        {
            var badEnd = (ReadFileLines.FileLinesResponse)await _reader.ExecuteAsync(new Dictionary<string, object> { ["file_path"] = "a.txt", ["start_line"] = 1, ["end_line"] = "end" });
            Assert.That(badEnd.Success, Is.False);
            Assert.That(badEnd.ErrorMessage, Is.EqualTo("end_line parameter must be an integer."));

            var badStart = (ReadFileLines.FileLinesResponse)await _reader.ExecuteAsync(new Dictionary<string, object> { ["file_path"] = "a.txt", ["start_line"] = "x" });
            Assert.That(badStart.ErrorMessage, Is.EqualTo("start_line parameter must be an integer."));
        }

        [Test]
        public async Task Single_EndLineBelowStart_ErrorExplainsLineNumberNotCount()
        {
            var result = (ReadFileLines.FileLinesResponse)await _reader.ExecuteAsync(new Dictionary<string, object> { ["file_path"] = "a.txt", ["start_line"] = 413, ["end_line"] = 30 });

            Assert.That(result.Success, Is.False);
            Assert.That(result.ErrorMessage, Is.EqualTo(
                "end_line must be greater than or equal to start_line (got start_line 413, end_line 30). " +
                "end_line is the last line number to read, not a line count: to read 30 lines from line 413, pass end_line 442, or omit end_line."));
        }

        [Test]
        public async Task Files_EntryWithoutEndLine_ReadsDefaultWindow()
        {
            var response = await ReadFilesAsync(new JArray(new JObject { ["file_path"] = "b.txt", ["start_line"] = 2 }, Range("a.txt", 1, 1)));

            Assert.That(response.Files[0].Content.Select(l => l.Text), Is.EqualTo(new[] { "b2", "b3" }));
            Assert.That(response.Files[1].Content.Single().Text, Is.EqualTo("a1"));
        }

        [Test]
        public void ProcessingMessage_ShowsTheDefaultWindow()
        {
            Assert.That(_reader.GetProcessingMessage(new Dictionary<string, object> { ["file_path"] = "a.txt" }),
                Is.EqualTo($"Reading lines 1-{ReadFileLines.DefaultWindowLines} of 'a.txt'... "));
            Assert.That(_reader.GetProcessingMessage(new Dictionary<string, object> { ["file_path"] = "a.txt", ["start_line"] = 10 }),
                Is.EqualTo($"Reading lines 10-{9 + ReadFileLines.DefaultWindowLines} of 'a.txt'... "));
            Assert.That(_reader.GetProcessingMessage(new Dictionary<string, object> { ["files"] = new JArray(new JObject { ["file_path"] = "b.txt", ["start_line"] = 5, ["end_line"] = "x" }) }),
                Is.EqualTo("Reading 'b.txt' 5-?... "));
        }

        [Test]
        public async Task Recorder_RecordsEverySuccessfulBlock()
        {
            var response = await ReadFilesAsync(new JArray(Range("a.txt", 1, 2), Range("missing.txt", 1, 2), Range("b.txt", 2, 3)));
            var ledger = new ReadLedger();

            Assert.That(ReadResultRecorder.TryRecord(ledger, response), Is.True);

            Assert.That(ledger.Count, Is.EqualTo(2));
            Assert.That(ledger.TryResolve("a.txt", new LineRange(1, 2), out _), Is.True);
            Assert.That(ledger.TryResolve("b.txt", new LineRange(2, 3), out _), Is.True);
        }

        [Test]
        public async Task MarkdownFormatter_FormatsEverySuccessfulBlock()
        {
            var response = await ReadFilesAsync(new JArray(Range("a.txt", 1, 1), Range("missing.txt", 1, 2), Range("b.txt", 3, 3)));

            var markdown = new ToolResultMarkdownFormatter().FormatToolResults(new[] { ("read_file_lines", JsonConvert.SerializeObject(response)) });

            Assert.That(markdown, Does.Contain("a.txt").And.Contain("a1").And.Contain("b.txt").And.Contain("b3"));
            Assert.That(markdown, Does.Not.Contain("missing.txt"));
        }

        // ---- negative start_line: the last N lines of a file ---------------------------------

        [Test]
        public async Task Tail_Single_ReturnsTheLastLinesWithTheirNumbers()
        {
            WriteLongFile(10);

            var result = (ReadFileLines.FileLinesResponse)await _reader.ExecuteAsync(new Dictionary<string, object> { ["file_path"] = "long.txt", ["start_line"] = -3 });

            Assert.That(result.Success, Is.True, result.ErrorMessage);
            Assert.That(result.Content.Select(l => l.LineNumber), Is.EqualTo(new[] { 8, 9, 10 }));
            Assert.That(result.Content.Select(l => l.Text), Is.EqualTo(new[] { "l8", "l9", "l10" }));
            Assert.That(result.TotalLines, Is.EqualTo(10));
            Assert.That(result.HasMoreResults, Is.False);
        }

        [Test]
        public async Task Tail_OneLine_ReturnsTheLastLine()
        {
            var result = (ReadFileLines.FileLinesResponse)await _reader.ExecuteAsync(new Dictionary<string, object> { ["file_path"] = "a.txt", ["start_line"] = -1 });

            Assert.That(result.Content.Single().LineNumber, Is.EqualTo(5));
            Assert.That(result.Content.Single().Text, Is.EqualTo("a5"));
            Assert.That(result.TotalLines, Is.EqualTo(5));
            Assert.That(result.HasMoreResults, Is.False);
        }

        [Test]
        public async Task Tail_LongerThanTheFile_ReturnsTheWholeFile()
        {
            var result = (ReadFileLines.FileLinesResponse)await _reader.ExecuteAsync(new Dictionary<string, object> { ["file_path"] = "a.txt", ["start_line"] = -60 });

            Assert.That(result.Success, Is.True, result.ErrorMessage);
            Assert.That(result.Content.Select(l => l.LineNumber), Is.EqualTo(new[] { 1, 2, 3, 4, 5 }));
            Assert.That(result.TotalLines, Is.EqualTo(5));
            Assert.That(result.HasMoreResults, Is.False);
        }

        [Test]
        public async Task Tail_MoreThanTheInitialQueueSize_ReturnsAllRequestedLines()
        {
            WriteLongFile(300);

            var result = (ReadFileLines.FileLinesResponse)await _reader.ExecuteAsync(new Dictionary<string, object> { ["file_path"] = "long.txt", ["start_line"] = -260 });

            Assert.That(result.Content, Has.Count.EqualTo(260));
            Assert.That(result.Content.First().LineNumber, Is.EqualTo(41));
            Assert.That(result.Content.Last().LineNumber, Is.EqualTo(300));
            Assert.That(result.TotalLines, Is.EqualTo(300));
            Assert.That(result.HasMoreResults, Is.False);
        }

        [Test]
        public async Task Tail_EmptyFile_ReturnsNoLines()
        {
            File.WriteAllText(Path.Combine(_tempDir, "empty.txt"), "");

            var result = (ReadFileLines.FileLinesResponse)await _reader.ExecuteAsync(new Dictionary<string, object> { ["file_path"] = "empty.txt", ["start_line"] = -10 });

            Assert.That(result.Success, Is.True, result.ErrorMessage);
            Assert.That(result.Content, Is.Empty);
            Assert.That(result.TotalLines, Is.EqualTo(0));
            Assert.That(result.HasMoreResults, Is.False);
        }

        [Test]
        public async Task Tail_InFiles_RunsWithAReadRange()
        {
            var response = await ReadFilesAsync(new JArray(Range("a.txt", 2, 4), new JObject { ["file_path"] = "b.txt", ["start_line"] = -3 }));

            Assert.That(response.Success, Is.True);
            Assert.That(response.Files[0].Content.Select(l => l.LineNumber), Is.EqualTo(new[] { 2, 3, 4 }));
            Assert.That(response.Files[1].Success, Is.True, response.Files[1].ErrorMessage);
            Assert.That(response.Files[1].Content.Select(l => l.LineNumber), Is.EqualTo(new[] { 1, 2, 3 }));
            Assert.That(response.Files[1].TotalLines, Is.EqualTo(3));
            Assert.That(response.Files[1].HasMoreResults, Is.False);
        }

        [Test]
        public async Task Tail_WithEndLine_FailsOnlyItsBlock()
        {
            var response = await ReadFilesAsync(new JArray(
                new JObject { ["file_path"] = "a.txt", ["start_line"] = -60, ["end_line"] = 10 },
                Range("a.txt", 1, 1)));

            Assert.That(response.Files[0].Success, Is.False);
            Assert.That(response.Files[0].ErrorMessage, Does.Contain("end_line cannot be used with a negative start_line"));
            Assert.That(response.Files[1].Success, Is.True, response.Files[1].ErrorMessage);
            Assert.That(response.Files[1].Content.Single().Text, Is.EqualTo("a1"));
        }

        [Test]
        public void ProcessingMessage_ShowsTheLastLines()
        {
            Assert.That(_reader.GetProcessingMessage(new Dictionary<string, object> { ["file_path"] = "a.txt", ["start_line"] = -60 }),
                Is.EqualTo("Reading last 60 lines of 'a.txt'... "));
            Assert.That(_reader.GetProcessingMessage(new Dictionary<string, object>
            {
                ["files"] = new JArray(Range("a.txt", 2, 4), new JObject { ["file_path"] = "b.txt", ["start_line"] = -60 })
            }), Is.EqualTo("Reading 'a.txt' 2-4, 'b.txt' last 60... "));
        }
    }
}
