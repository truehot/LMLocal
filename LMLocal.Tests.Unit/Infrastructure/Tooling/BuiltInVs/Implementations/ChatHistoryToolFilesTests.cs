using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.ChatHistory;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    [TestFixture]
    public class ChatHistoryToolFilesTests
    {
        private const string Successful = "{\"success\":true}";

        // ---------------------------------------------------------------
        // Helpers
        // ---------------------------------------------------------------

        private static ChatToolCall Call(string name, string arguments)
        {
            return new ChatToolCall { Id = "call-1", Name = name, Arguments = arguments };
        }

        private static ChatHistoryTurn Turn()
        {
            return new ChatHistoryTurn { Question = "question" };
        }

        private static ChatHistoryTurn Collected(string name, string arguments, string result)
        {
            var turn = Turn();
            ChatHistoryToolFiles.Collect(Call(name, arguments), result, turn);
            return turn;
        }

        // ---------------------------------------------------------------
        // Built-in tools that name the file in their arguments.
        // ---------------------------------------------------------------

        [Test]
        public void Collect_ReadFileLines_AddsThePath()
        {
            var turn = Collected("read_file_lines", "{\"file_path\":\"src/App.cs\"}", "{\"success\":true,\"file_path\":\"src/App.cs\"}");

            Assert.That(turn.ToolFiles, Is.EqualTo(new[] { "src/App.cs" }));
        }

        [Test]
        public void Collect_ReadFileLinesWithFilesArray_AddsEachInOrder()
        {
            var turn = Collected(
                "read_file_lines",
                "{\"files\":[{\"file_path\":\"src/A.cs\"},{\"file_path\":\"src/B.cs\"}]}",
                "{\"success\":true}");

            Assert.That(turn.ToolFiles, Is.EqualTo(new[] { "src/A.cs", "src/B.cs" }));
        }

        [Test]
        public void Collect_WriteTools_AddThePath()
        {
            foreach (string name in new[] { "create_file", "replace_file_content", "replace_file_lines", "insert_file_lines" })
            {
                var turn = Collected(name, "{\"file_path\":\"src/App.cs\"}", Successful);

                Assert.That(turn.ToolFiles, Is.EqualTo(new[] { "src/App.cs" }), name);
            }
        }

        [Test]
        public void Collect_ReplaceFileLinesWithEdits_AddsOnePath()
        {
            var turn = Collected(
                "replace_file_lines",
                "{\"file_path\":\"src/App.cs\",\"edits\":[{\"start_line\":1,\"old_lines\":\"a\",\"new_lines\":\"b\"},{\"start_line\":5,\"old_lines\":\"c\",\"new_lines\":\"d\"}]}",
                "{\"success\":true}");

            Assert.That(turn.ToolFiles, Is.EqualTo(new[] { "src/App.cs" }));
        }

        [Test]
        public void Collect_GetActiveDocument_TakesThePathFromTheResult()
        {
            var turn = Collected("get_active_document", "{}", "{\"success\":true,\"file_path\":\"src/Doc.cs\"}");

            Assert.That(turn.ToolFiles, Is.EqualTo(new[] { "src/Doc.cs" }));
        }

        [Test]
        public void Collect_FailedCall_AddsNothing()
        {
            var turn = Collected("replace_file_content", "{\"file_path\":\"src/App.cs\"}", "{\"success\":false,\"error_message\":\"File not found\"}");

            Assert.That(turn.ToolFiles, Is.Empty);
            Assert.That(turn.DeletedFiles, Is.Empty);
        }

        [Test]
        public void Collect_DeleteFile_MarksThePathDeleted()
        {
            var turn = Collected("delete_file", "{\"file_path\":\"src/Old.cs\"}", Successful);

            Assert.That(turn.DeletedFiles, Is.EqualTo(new[] { "src/Old.cs" }));
            Assert.That(turn.ToolFiles, Is.Empty);
        }

        [Test]
        public void Collect_DeleteThenCreate_LeavesNothingDeleted()
        {
            var turn = Turn();

            ChatHistoryToolFiles.Collect(Call("delete_file", "{\"file_path\":\"src/Old.cs\"}"), Successful, turn);
            ChatHistoryToolFiles.Collect(Call("create_file", "{\"file_path\":\"src/Old.cs\"}"), Successful, turn);

            Assert.That(turn.DeletedFiles, Is.Empty, "the file exists again");
            Assert.That(turn.ToolFiles, Is.EqualTo(new[] { "src/Old.cs" }));
        }

        [Test]
        public void Collect_SamePathInAnotherCase_IsAddedOnce()
        {
            var turn = Turn();

            ChatHistoryToolFiles.Collect(Call("read_file_lines", "{\"file_path\":\"src/App.cs\"}"), Successful, turn);
            ChatHistoryToolFiles.Collect(Call("read_file_lines", "{\"file_path\":\"SRC\\\\App.cs\"}"), Successful, turn);

            Assert.That(turn.ToolFiles, Is.EqualTo(new[] { "src/App.cs" }));
        }

        // ---------------------------------------------------------------
        // Subagent answers: markdown text instead of JSON.
        // ---------------------------------------------------------------

        [Test]
        public void Collect_SubAgentAnswer_AddsItsFileHeaders()
        {
            var text = "Intro\n\nFile: LMLocal/A.cs, lines 10-20\n````csharp\nvar a = 1;\n````\n\nFile: Docs/plan.md, lines 1-5\n````markdown\n# Plan\n````";

            var turn = Collected("code_explorer_subagent", "{\"task\":\"explore\"}", text);

            Assert.That(turn.ToolFiles, Is.EqualTo(new[] { "LMLocal/A.cs", "Docs/plan.md" }));
        }

        [Test]
        public void Collect_SubAgentAnswer_AddsFileHeadersInsideALine()
        {
            var text = "`HandleAsync`: Found at File: src/A.cs, lines 7-9\n````csharp\nx\n````\n"
                + "- File: src/B.cs, lines 1-2\n````csharp\ny\n````\n"
                + "        File: src/C.cs, lines 3-4\n````csharp\nz\n````\n"
                + "**File Path:** File: src/D.cs, lines 5-6\n````csharp\nw\n````";

            var turn = Collected("code_explorer_subagent", "{}", text);

            Assert.That(turn.ToolFiles, Is.EqualTo(new[] { "src/A.cs", "src/B.cs", "src/C.cs", "src/D.cs" }));
        }

        [Test]
        public void Collect_SubAgentAnswerWithoutHeaders_UsesPathAndLineLines()
        {
            var text = "Findings:\n- `src/App.cs:12` — the entry point\n* Docs/plan.md:5 — the plan";

            var turn = Collected("code_explorer_subagent", "{}", text);

            Assert.That(turn.ToolFiles, Is.EqualTo(new[] { "src/App.cs", "Docs/plan.md" }));
        }

        [Test]
        public void Collect_FileHeadersWinOverPathAndLineLines()
        {
            var text = "File: src/App.cs, lines 1-3\n````csharp\nvar a = 1;\n````\nsee also src/Other.cs:42";

            var turn = Collected("code_explorer_subagent", "{}", text);

            Assert.That(turn.ToolFiles, Is.EqualTo(new[] { "src/App.cs" }));
        }

        [Test]
        public void Collect_ProsePathsAndLineForms_AddNothing()
        {
            var text = "I looked at Foo.cs and Bar.cs (line 42) while reading the plan.";

            var turn = Collected("reviewer_subagent", "{}", text);

            Assert.That(turn.ToolFiles, Is.Empty);
        }

        [Test]
        public void Collect_OrphanToolResult_IsStillReadAsText()
        {
            var turn = Turn();

            ChatHistoryToolFiles.Collect(null, "File: src/App.cs, lines 1-2", turn);

            Assert.That(turn.ToolFiles, Is.EqualTo(new[] { "src/App.cs" }));
        }

        // ---------------------------------------------------------------
        // Tools that report no file, and JSON that must not be read as text.
        // ---------------------------------------------------------------

        [Test]
        public void Collect_FormatDocumentAndSearches_AddNothing()
        {
            foreach (string name in new[] { "format_document", "search_file_content", "find_files", "get_symbol_info" })
            {
                var turn = Collected(name, "{\"file_path\":\"src/App.cs\"}", "{\"success\":true,\"file_path\":\"src/App.cs\"}");

                Assert.That(turn.ToolFiles, Is.Empty, name);
            }
        }

        [Test]
        public void Collect_JsonResultOfABuiltInTool_IsNotScannedAsText()
        {
            var result = "{\"success\":true,\"text\":\"File: src/App.cs, lines 1-2\\nsrc/B.cs:3\"}";

            var turn = Collected("search_file_content", "{\"query\":\"App\"}", result);

            Assert.That(turn.ToolFiles, Is.Empty);
        }

        // ---------------------------------------------------------------
        // A write makes the path a changed file; a read does not.
        // ---------------------------------------------------------------

        [Test]
        public void Collect_WriteCall_MakesThePathAChangedFile()
        {
            var turn = Collected("replace_file_content", "{\"file_path\":\"src/App.cs\"}", Successful);

            Assert.That(turn.ToolFiles, Is.EqualTo(new[] { "src/App.cs" }));
            Assert.That(turn.ChangedFiles, Is.EqualTo(new[] { "src/App.cs" }));
        }

        [Test]
        public void Collect_ReadCall_LeavesTheChangedFilesEmpty()
        {
            var turn = Collected("read_file_lines", "{\"file_path\":\"src/App.cs\"}", Successful);

            Assert.That(turn.ToolFiles, Is.EqualTo(new[] { "src/App.cs" }));
            Assert.That(turn.ChangedFiles, Is.Empty);
        }

        [Test]
        public void Collect_InsertBulk_AddsOnlyTheWrittenFiles()
        {
            var turn = Collected(
                "insert_file_lines",
                @"{""inserts"":[{""file_path"":""src/A.cs"",""position"":1,""new_lines"":""x""}," +
                @"{""file_path"":""src/B.cs"",""position"":1,""new_lines"":""y""}]}",
                @"{""success"":false,""partial_success"":true,""files"":[" +
                @"{""file_path"":""src/A.cs"",""success"":true,""status"":""written""}," +
                @"{""file_path"":""src/B.cs"",""success"":false,""status"":""failed""}," +
                @"{""file_path"":""src/C.cs"",""success"":false,""status"":""not_attempted""}]}");

            Assert.That(turn.ToolFiles, Is.EqualTo(new[] { "src/A.cs" }));
            Assert.That(turn.ChangedFiles, Is.EqualTo(new[] { "src/A.cs" }));
        }
    }
}
