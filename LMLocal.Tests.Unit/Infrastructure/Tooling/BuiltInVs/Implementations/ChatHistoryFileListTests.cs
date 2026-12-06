using System.Collections.Generic;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.ChatHistory;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    [TestFixture]
    public class ChatHistoryFileListTests
    {
        // ---------------------------------------------------------------
        // Helpers
        // ---------------------------------------------------------------

        private static ChatHistoryTurn Turn(string question = "question")
        {
            return new ChatHistoryTurn { Question = question };
        }

        private static ChatHistorySession Session(params ChatHistoryTurn[] turns)
        {
            return new ChatHistorySession
            {
                SessionId = "session-1",
                Turns = new List<ChatHistoryTurn>(turns)
            };
        }

        private static ChatHistoryFileSelection Build(ChatHistorySession session, ChatHistoryTurn turn, string query)
        {
            return ChatHistoryFileList.Build(session, turn, ChatHistoryQuery.Create(query));
        }

        private static ChatToolCall Call(string name, string arguments)
        {
            return new ChatToolCall { Id = "call-1", Name = name, Arguments = arguments };
        }

        // ---------------------------------------------------------------
        // Bare names become the path the turn worked with.
        // ---------------------------------------------------------------

        [Test]
        public void Build_BareNameWithOneTurnFile_IsReplacedByThePath()
        {
            var turn = Turn();
            turn.AnswerFiles = new List<string> { "app.css" };
            turn.ToolFiles = new List<string> { "LMLocal/Resources/css/app.css" };

            var files = Build(Session(turn), turn, "app.css");

            Assert.That(files.Context, Is.EqualTo(new[] { "LMLocal/Resources/css/app.css" }));
        }

        [Test]
        public void Build_BareNameWithSeveralMatches_StaysAsIs()
        {
            var turn = Turn();
            turn.AnswerFiles = new List<string> { "Service.cs" };
            turn.ToolFiles = new List<string> { "A/Service.cs", "B/Service.cs" };

            var files = Build(Session(turn), turn, "unrelated");

            Assert.That(files.Context, Is.EqualTo(new[] { "Service.cs" }));
        }

        [Test]
        public void Build_BareNameWithoutMatch_StaysAsIs()
        {
            var turn = Turn();
            turn.AnswerFiles = new List<string> { "Helper.cs" };
            turn.ToolFiles = new List<string> { "src/Service.cs" };

            var files = Build(Session(turn), turn, "unrelated");

            Assert.That(files.Context, Is.EqualTo(new[] { "Helper.cs" }));
        }

        [Test]
        public void Build_DuplicateSpellings_AreCollapsed()
        {
            var turn = Turn();
            turn.QuestionFiles = new List<string> { "src/App.cs" };
            turn.AnswerFiles = new List<string> { "App.cs" };

            var files = Build(Session(turn), turn, "unrelated");

            Assert.That(files.Context, Is.EqualTo(new[] { "src/App.cs" }));
        }

        // ---------------------------------------------------------------
        // Query words put a file first.
        // ---------------------------------------------------------------

        [Test]
        public void Build_TurnFileWithAQueryWord_GoesFirst()
        {
            var turn = Turn();
            turn.ToolFiles = new List<string> { "src/Parser.cs" };
            turn.AnswerFiles = new List<string> { "Docs/plan.md" };

            var files = Build(Session(turn), turn, "parser");

            Assert.That(files.Context, Is.EqualTo(new[] { "src/Parser.cs", "Docs/plan.md" }),
                "a file of the turn is lifted even though the result did not list it");
        }

        [Test]
        public void Build_AnswerOnlyNameWithAQueryWord_IsLifted()
        {
            var turn = Turn();
            turn.QuestionFiles = new List<string> { "Docs/other.md" };
            turn.AnswerFiles = new List<string> { "src/Orchestrator.cs" };

            var files = Build(Session(turn), turn, "orchestrator");

            Assert.That(files.Context, Is.EqualTo(new[] { "src/Orchestrator.cs", "Docs/other.md" }));
        }

        [Test]
        public void Build_QueryWordInAFolder_IsEnough()
        {
            var turn = Turn();
            turn.QuestionFiles = new List<string> { "src/App.cs", "Docs/plan.md" };

            var files = Build(Session(turn), turn, "docs");

            Assert.That(files.Context, Is.EqualTo(new[] { "Docs/plan.md", "src/App.cs" }));
        }

        [Test]
        public void Build_MoreMatchedWordsRankHigher()
        {
            var turn = Turn();
            turn.QuestionFiles = new List<string> { "a/History.cs" };
            turn.ToolFiles = new List<string> { "b/ChatHistoryScorer.cs" };

            var files = Build(Session(turn), turn, "chat history");

            Assert.That(files.Context, Is.EqualTo(new[] { "b/ChatHistoryScorer.cs", "a/History.cs" }));
        }

        [Test]
        public void Build_NoMatchingWord_KeepsTheCurrentOrder()
        {
            var turn = Turn();
            turn.QuestionFiles = new List<string> { "Docs/plan.md", "src/App.cs" };
            turn.ToolFiles = new List<string> { "src/Other.cs" };

            var files = Build(Session(turn), turn, "zebra");

            Assert.That(files.Context, Is.EqualTo(new[] { "Docs/plan.md", "src/App.cs" }));
        }

        [Test]
        public void Build_WordsShorterThanThreeLetters_DoNotLift()
        {
            var turn = Turn();
            turn.QuestionFiles = new List<string> { "Docs/plan.md" };
            turn.ToolFiles = new List<string> { "LMLocal/Resources/js/app.js" };

            var files = Build(Session(turn), turn, "js");

            Assert.That(files.Context, Is.EqualTo(new[] { "Docs/plan.md" }));
        }

        // ---------------------------------------------------------------
        // Files the turn deleted.
        // ---------------------------------------------------------------

        [Test]
        public void Build_DeletedFile_IsNotReturned()
        {
            var turn = Turn();
            turn.AnswerFiles = new List<string> { "src/Old.cs" };
            turn.DeletedFiles = new List<string> { "src/Old.cs" };

            Assert.That(Build(Session(turn), turn, "old"), Is.Null, "an answer naming a deleted file does not bring it back");
        }

        [Test]
        public void Build_DeletedBareName_RemovesThePathItResolvedTo()
        {
            var turn = Turn();
            turn.AnswerFiles = new List<string> { "Old.cs" };
            turn.ToolFiles = new List<string> { "src/Old.cs" };
            turn.DeletedFiles = new List<string> { "Old.cs" };

            Assert.That(Build(Session(turn), turn, "unrelated"), Is.Null);
        }

        [Test]
        public void Build_DeletedAndCreatedAgain_IsReturned()
        {
            var turn = Turn();
            turn.QuestionFiles = new List<string> { "src/New.cs" };

            ChatHistoryToolFiles.Collect(Call("delete_file", "{\"file_path\":\"src/New.cs\"}"), "{\"success\":true}", turn);
            Assert.That(Build(Session(turn), turn, "unrelated"), Is.Null);

            ChatHistoryToolFiles.Collect(Call("create_file", "{\"file_path\":\"src/New.cs\"}"), "{\"success\":true}", turn);
            Assert.That(Build(Session(turn), turn, "unrelated").Changed, Is.EqualTo(new[] { "src/New.cs" }));
        }

        // ---------------------------------------------------------------
        // Changed files: a cap, a total, and no repetition in the context.
        // ---------------------------------------------------------------

        [Test]
        public void Build_ChangedFile_IsNotRepeatedAsContext()
        {
            var turn = Turn();
            turn.QuestionFiles = new List<string> { "src/App.cs" };
            turn.ChangedFiles = new List<string> { "src/App.cs" };

            var files = Build(Session(turn), turn, "unrelated");

            Assert.That(files.Changed, Is.EqualTo(new[] { "src/App.cs" }));
            Assert.That(files.Context, Is.Null);
        }

        [Test]
        public void Build_SixChangedFiles_ListFiveAndCountAll()
        {
            var turn = Turn();
            for (int i = 0; i < 6; i++)
                turn.ChangedFiles.Add($"src/File{i}.cs");

            var files = Build(Session(turn), turn, "zebra");

            Assert.That(files.Changed, Has.Count.EqualTo(ChatHistoryFileList.MaxChangedFiles));
            Assert.That(files.ChangedTotal, Is.EqualTo(6));
        }

        [Test]
        public void Build_FiveChangedFiles_HaveNoTotal()
        {
            var turn = Turn();
            for (int i = 0; i < ChatHistoryFileList.MaxChangedFiles; i++)
                turn.ChangedFiles.Add($"src/File{i}.cs");

            var files = Build(Session(turn), turn, "zebra");

            Assert.That(files.Changed, Has.Count.EqualTo(ChatHistoryFileList.MaxChangedFiles));
            Assert.That(files.ChangedTotal, Is.Null);
        }

        [Test]
        public void Build_ChangedFiles_PutQueryMatchingPathsFirst()
        {
            var turn = Turn();
            turn.ChangedFiles = new List<string> { "Docs/plan.md", "src/Parser.cs" };

            var files = Build(Session(turn), turn, "parser");

            Assert.That(files.Changed, Is.EqualTo(new[] { "src/Parser.cs", "Docs/plan.md" }));
        }

        [Test]
        public void Build_DeletedChangedFile_IsNotListed()
        {
            var turn = Turn();
            turn.ChangedFiles = new List<string> { "src/Gone.cs" };
            turn.DeletedFiles = new List<string> { "src/Gone.cs" };

            Assert.That(Build(Session(turn), turn, "gone"), Is.Null);
        }

        [Test]
        public void Build_ContextIsCappedAtThreeWhenSomethingChanged()
        {
            var turn = Turn();
            turn.ChangedFiles = new List<string> { "src/Changed.cs" };
            for (int i = 0; i < 5; i++)
                turn.QuestionFiles.Add($"Docs/doc{i}.md");

            var files = Build(Session(turn), turn, "zebra");

            Assert.That(files.Changed, Is.EqualTo(new[] { "src/Changed.cs" }));
            Assert.That(files.Context, Has.Count.EqualTo(ChatHistoryFileList.MaxContextFiles));
        }

        // ---------------------------------------------------------------
        // Composition and limit.
        // ---------------------------------------------------------------

        [Test]
        public void Build_FirstQuestionFiles_AreKept()
        {
            var first = Turn("implement the plan");
            first.QuestionFiles = new List<string> { "Docs/plan.md" };
            var matched = Turn("now add logging");

            var files = Build(Session(first, matched), matched, "logging");

            Assert.That(files.Context, Is.EqualTo(new[] { "Docs/plan.md" }));
        }

        [Test]
        public void Build_WithoutChanges_ContextIsCappedAtEight()
        {
            var turn = Turn();
            for (int i = 0; i < ChatHistoryFileList.MaxContextFilesWithoutChanges + 4; i++)
                turn.QuestionFiles.Add($"Docs/plan{i}.md");

            var files = Build(Session(turn), turn, "zebra");

            Assert.That(files.Context, Has.Count.EqualTo(ChatHistoryFileList.MaxContextFilesWithoutChanges));
            Assert.That(files.ChangedTotal, Is.Null);
        }

        [Test]
        public void Build_NothingKnown_ReturnsNull()
        {
            var turn = Turn();

            Assert.That(Build(Session(turn), turn, "query"), Is.Null);
        }
    }
}
