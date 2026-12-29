using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Chat;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi.Provider;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit
{
    /// <summary>
    /// "Consolidate last completed exchange" carries the files read in the step, one block per file, without the
    /// reads a later write made stale, and names the files the step changed.
    /// </summary>
    [TestFixture]
    public class ConsolidateLastExchangeTests
    {
        private const string Answer = "done";

        [Test]
        public async Task SameFileReadTwice_OneBlock_LaterReadWinsForTheSameLine()
        {
            var user = await ConsolidateAsync(
                ("read_file_lines", "{\"file_path\":\"a.cs\",\"content\":[[\"1\",\"one\"],[\"2\",\"two\"]],\"success\":true}"),
                ("read_file_lines", "{\"file_path\":\"a.cs\",\"content\":[[\"2\",\"two-new\"],[\"3\",\"three\"]],\"success\":true}"));

            Assert.That(Count(user, "**`a.cs`**"), Is.EqualTo(1), "one copy per file");
            Assert.That(user, Does.Contain("1: one\n2: two-new\n3: three"), "the union of both reads, the later one winning");
        }

        [Test]
        public async Task TwoFiles_TwoBlocks_InOrderOfFirstRead()
        {
            var user = await ConsolidateAsync(
                ("read_file_lines", "{\"files\":[{\"file_path\":\"a.cs\",\"content\":[[\"1\",\"a1\"]],\"success\":true},"
                                    + "{\"file_path\":\"b.cs\",\"content\":[[\"2\",\"b2\"]],\"success\":true}],\"success\":true}"));

            Assert.That(user, Does.Contain("1: a1").And.Contain("2: b2"));
            Assert.That(user.IndexOf("**`a.cs`**", StringComparison.Ordinal),
                Is.LessThan(user.IndexOf("**`b.cs`**", StringComparison.Ordinal)), "order of first read");
        }

        [Test]
        public async Task ReadThenSuccessfulWrite_BlockDropped_AndFileListedAsChanged()
        {
            var user = await ConsolidateAsync(
                ("read_file_lines", "{\"file_path\":\"a.cs\",\"content\":[[\"1\",\"one\"]],\"success\":true}"),
                ("replace_file_lines", "{\"success\":true,\"file_path\":\"a.cs\",\"lines_replaced\":1}"));

            Assert.That(user, Does.Not.Contain("1: one"), "a read the step made stale shows the wrong content and line numbers");
            Assert.That(user, Does.Contain("Changed in this step (re-read before use): a.cs"));
        }

        [Test]
        public async Task ReadWriteReadAgain_OnlyTheReadAfterTheWriteIsKept()
        {
            var user = await ConsolidateAsync(
                ("read_file_lines", "{\"file_path\":\"a.cs\",\"content\":[[\"1\",\"one\"]],\"success\":true}"),
                ("replace_file_content", "{\"success\":true,\"file_path\":\"a.cs\"}"),
                ("read_file_lines", "{\"file_path\":\"a.cs\",\"content\":[[\"5\",\"five\"]],\"success\":true}"));

            Assert.That(user, Does.Contain("5: five"));
            Assert.That(user, Does.Not.Contain("1: one"));
            Assert.That(Count(user, "**`a.cs`**"), Is.EqualTo(1));
        }

        [Test]
        public async Task FailedWrite_ReadKept_NoChangedLine()
        {
            var user = await ConsolidateAsync(
                ("read_file_lines", "{\"file_path\":\"a.cs\",\"content\":[[\"1\",\"one\"]],\"success\":true}"),
                ("replace_file_lines", "{\"success\":false,\"file_path\":\"a.cs\",\"error_message\":\"old_lines not found\"}"));

            Assert.That(user, Does.Contain("1: one"), "a failed write does not change the file");
            Assert.That(user, Does.Not.Contain("Changed in this step"));
        }

        [Test]
        public async Task FormatDocumentBatch_SkippedFileKeepsItsRead_FormattedFileDoesNot()
        {
            var user = await ConsolidateAsync(
                ("read_file_lines", "{\"files\":[{\"file_path\":\"a.cs\",\"content\":[[\"1\",\"a1\"]],\"success\":true},"
                                    + "{\"file_path\":\"b.md\",\"content\":[[\"1\",\"b1\"]],\"success\":true}],\"success\":true}"),
                ("format_document", "{\"success\":true,\"total_files\":2,\"succeeded\":2,\"files\":["
                                    + "{\"file_path\":\"a.cs\",\"success\":true},"
                                    + "{\"file_path\":\"b.md\",\"success\":true,\"skipped\":true}]}"));

            Assert.That(user, Does.Not.Contain("a1"), "the formatted file changed after it was read");
            Assert.That(user, Does.Contain("b1"), "a skipped file was left unchanged");
            Assert.That(user, Does.EndWith("Changed in this step (re-read before use): a.cs"),
                "only the formatted file is listed as changed, not the skipped one");
        }

        [Test]
        public async Task DeleteFile_DropsTheReadAndMarksTheFileDeleted()
        {
            var user = await ConsolidateAsync(
                ("read_file_lines", "{\"file_path\":\"a.cs\",\"content\":[[\"1\",\"one\"]],\"success\":true}"),
                ("delete_file", "{\"success\":true,\"file_path\":\"a.cs\",\"deleted_successfully\":true}"));

            Assert.That(user, Does.Not.Contain("1: one"));
            Assert.That(user, Does.Contain("Changed in this step (re-read before use): a.cs (deleted)"));
        }

        [Test]
        public async Task PathsDifferingInCaseAndSlashDirection_AreOneFile()
        {
            var user = await ConsolidateAsync(
                ("read_file_lines", "{\"file_path\":\"src/Program.cs\",\"content\":[[\"1\",\"one\"]],\"success\":true}"),
                ("replace_file_content", "{\"success\":true,\"file_path\":\"src\\\\program.cs\"}"));

            Assert.That(user, Does.Not.Contain("1: one"));
            Assert.That(user, Does.Contain("Changed in this step (re-read before use): src\\program.cs"));
        }

        [Test]
        public async Task PlainStringContentReadTwice_OnlyTheLatestBlock()
        {
            var user = await ConsolidateAsync(
                ("read_file_lines", "{\"file_path\":\"a.cs\",\"content\":\"version one\",\"success\":true}"),
                ("read_file_lines", "{\"file_path\":\"a.cs\",\"content\":\"version two\",\"success\":true}"));

            Assert.That(user, Does.Contain("version two"));
            Assert.That(user, Does.Not.Contain("version one"));
            Assert.That(Count(user, "**`a.cs`**"), Is.EqualTo(1));
        }

        [Test]
        public async Task ActiveDocumentWrittenAfterwards_IsDropped()
        {
            var user = await ConsolidateAsync(
                ("get_active_document", "{\"file_path\":\"a.cs\",\"content\":\"class A { }\",\"success\":true}"),
                ("insert_file_lines", "{\"success\":true,\"file_path\":\"a.cs\",\"lines_inserted\":1}"));

            Assert.That(user, Does.Not.Contain("Active Document"), "the active document text was replaced by the write");
            Assert.That(user, Does.Contain("Changed in this step (re-read before use): a.cs"));
        }

        [Test]
        public async Task ActiveDocumentWithoutWrite_IsKept()
        {
            var user = await ConsolidateAsync(
                ("get_active_document", "{\"file_path\":\"a.cs\",\"content\":\"class A { }\",\"success\":true}"));

            Assert.That(user, Does.Contain("Active Document").And.Contain("class A { }"));
            Assert.That(user, Does.Not.Contain("Changed in this step"));
        }

        [Test]
        public async Task ChangedLine_ListsEachFileOnce_InOrderOfFirstWrite()
        {
            var user = await ConsolidateAsync(
                ("create_file", "{\"success\":true,\"file_path\":\"c.cs\"}"),
                ("replace_file_content", "{\"success\":true,\"file_path\":\"b.cs\"}"),
                ("replace_file_lines", "{\"success\":true,\"file_path\":\"c.cs\",\"lines_replaced\":2}"),
                ("delete_file", "{\"success\":true,\"file_path\":\"d.cs\"}"));

            Assert.That(user, Does.Contain("Changed in this step (re-read before use): c.cs, b.cs, d.cs (deleted)"));
        }

        [Test]
        public async Task ReplaceFileLinesBatchOfNoOps_IsNotAWrite()
        {
            var user = await ConsolidateAsync(
                ("read_file_lines", "{\"file_path\":\"a.cs\",\"content\":[[\"1\",\"one\"]],\"success\":true}"),
                ("replace_file_lines", "{\"success\":true,\"file_path\":\"a.cs\",\"edits\":[{\"start_line\":1,\"no_op\":true}]}"));

            Assert.That(user, Does.Contain("1: one"), "nothing was written, the read is still current");
            Assert.That(user, Does.Not.Contain("Changed in this step"));
        }

        [Test]
        public async Task NoReadsAndNoWrites_NoToolResultsSection()
        {
            var user = await ConsolidateAsync(("build_subagent", "Build succeeded."));

            Assert.That(user, Is.EqualTo("do the work"));
        }

        [Test]
        public async Task OnlyFailedOrNoOpWrites_NoToolResultsSection()
        {
            var user = await ConsolidateAsync(
                ("replace_file_lines", "{\"success\":false,\"file_path\":\"a.cs\",\"error_message\":\"old_lines not found\"}"),
                ("replace_file_lines", "{\"success\":true,\"file_path\":\"b.cs\",\"edits\":[{\"start_line\":1,\"no_op\":true}]}"),
                ("format_document", "{\"success\":true,\"file_path\":\"c.md\",\"skipped\":true}"));

            Assert.That(user, Is.EqualTo("do the work"), "nothing was written or read, so nothing is appended");
        }

        [Test]
        public async Task FailedActiveDocument_NotCarried()
        {
            var user = await ConsolidateAsync(
                ("get_active_document", "{\"file_path\":null,\"content\":\"\",\"success\":false,\"error_message\":\"No active document found.\"}"));

            Assert.That(user, Is.EqualTo("do the work"));
        }

        [Test]
        public async Task FailedSolutionOverview_NotCarried()
        {
            var user = await ConsolidateAsync(
                ("get_solution_overview", "{\"success\":false,\"error_message\":\"No solution is open.\"}"),
                ("read_file_lines", "{\"file_path\":\"a.cs\",\"content\":[[\"1\",\"one\"]],\"success\":true}"));

            Assert.That(user, Does.Not.Contain("**Solution:**"));
            Assert.That(user, Does.Contain("1: one"));
        }

        [Test]
        public async Task ResultsOfOtherTools_AreIgnored()
        {
            var user = await ConsolidateAsync(
                ("code_explorer_subagent", "File: src/Program.cs, lines 1-2\nusing System;"),
                ("search_file_content", "{\"results\":[{\"file_path\":\"a.cs\"}],\"success\":true}"),
                ("read_file_lines", "{\"file_path\":\"a.cs\",\"content\":[[\"1\",\"one\"]],\"success\":true}"));

            Assert.That(user, Does.Not.Contain("using System;").And.Not.Contain("code_explorer_subagent"));
            Assert.That(user, Does.Contain("1: one"));
        }

        // ---------- what the new session receives ----------

        [Test]
        public async Task PromptSentThroughASkill_KeepsItsShortText_Label_AndTime()
        {
            var manager = CreateManager(new Mock<IChatPersistenceService>(), new ToolResultMarkdownFormatter());
            manager.AddUserMessage("skill text\n\ndo the work", null, null, "do the work", "review", "request-1");
            manager.AddAssistantMessage(null, new List<ToolCallRecord>
            {
                new ToolCallRecord { Index = 0, CallId = "c1", FunctionName = "read_file_lines", ArgumentsJson = "{}" }
            });
            manager.AddToolExecutionResultMessages(new[] { new ChatMessage("tool", "{\"file_path\":\"a.cs\",\"content\":[[\"1\",\"one\"]],\"success\":true}", "c1") });
            manager.AddAssistantMessage(Answer);
            ChatMessage sent = manager.GetHistoryCopy()[0];

            await manager.ConsolidateLastExchangeAsync();

            ChatMessage carried = manager.GetHistoryCopy()[0];
            Assert.That(carried.DisplayText, Is.EqualTo("do the work"), "the chat shows what the user typed");
            Assert.That(carried.SkillName, Is.EqualTo("review"));
            Assert.That(carried.Timestamp, Is.Not.Null.And.EqualTo(sent.Timestamp));
            Assert.That((string)carried.Content, Does.StartWith("skill text\n\ndo the work").And.Contain("1: one"),
                "the model still gets the whole prompt and the tool results");
        }

        [Test]
        public async Task EmptyHistory_StartsNoSession_ForBothMoveAndConsolidate()
        {
            var persistence = new Mock<IChatPersistenceService>();
            var manager = CreateManager(persistence);

            await manager.MoveLastExchangeToNewSessionAsync();
            await manager.ConsolidateLastExchangeAsync();

            persistence.Verify(
                p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
                Times.Never,
                "an empty chat keeps the session it has");
        }

        [Test]
        public void FormatterThrows_LeavesTheChatAsItWas_AndStartsNoSession()
        {
            var persistence = new Mock<IChatPersistenceService>();
            var formatter = new Mock<IToolResultMarkdownFormatter>();
            formatter
                .Setup(f => f.FormatToolResults(It.IsAny<IEnumerable<(string FunctionName, string JsonContent)>>()))
                .Throws(new InvalidOperationException("the formatter failed"));
            var manager = CreateManager(persistence, formatter.Object);

            manager.AddUserMessage("do the work");
            manager.AddAssistantMessage(null, new List<ToolCallRecord>
            {
                new ToolCallRecord { Index = 0, CallId = "c1", FunctionName = "read_file_lines", ArgumentsJson = "{}" }
            });
            manager.AddToolExecutionResultMessages(new[] { new ChatMessage("tool", "{\"file_path\":\"a.cs\",\"content\":[[\"1\",\"one\"]],\"success\":true}", "c1") });
            manager.AddAssistantMessage(Answer);

            Assert.ThrowsAsync<InvalidOperationException>(() => manager.ConsolidateLastExchangeAsync());

            Assert.That(manager.GetHistoryCopy().Count, Is.EqualTo(4), "a failed consolidation does not clear the chat");
            persistence.Verify(
                p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Test]
        public async Task LastAnswerBehindTheLookback_Move_CarriesNothing_AndStartsAnEmptyChat()
        {
            var persistence = new Mock<IChatPersistenceService>();
            var manager = WithAnOldExchangeBehindTheLookback(CreateManager(persistence));

            await manager.MoveLastExchangeToNewSessionAsync();

            Assert.That(manager.GetHistoryCopy(), Is.Empty);
            persistence.Verify(
                p => p.StartSessionWithMessagesAsync(It.Is<IReadOnlyList<ChatMessage>>(m => m.Count == 0), false, It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Test]
        public async Task LastAnswerBehindTheLookback_Consolidate_CarriesNothing_AndStartsAnEmptyChat()
        {
            var persistence = new Mock<IChatPersistenceService>();
            var manager = WithAnOldExchangeBehindTheLookback(CreateManager(persistence));

            await manager.ConsolidateLastExchangeAsync();

            Assert.That(manager.GetHistoryCopy(), Is.Empty);
            persistence.Verify(
                p => p.StartSessionWithMessagesAsync(It.Is<IReadOnlyList<ChatMessage>>(m => m.Count == 0), false, It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Test]
        public async Task PromptWithImages_Consolidate_TakesTheTextOnly()
        {
            var persistence = new Mock<IChatPersistenceService>();
            var manager = CreateManager(persistence);

            manager.AddUserMessage("what is on the screen", null, new List<string> { "data:image/png;base64,AAAA" });
            manager.AddAssistantMessage(Answer);

            await manager.ConsolidateLastExchangeAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history[0].Content, Is.EqualTo("what is on the screen"), "the consolidated prompt is the text of the step");
            Assert.That(history[1].Content, Is.EqualTo(Answer));
        }

        [Test]
        public async Task PromptWithImages_Move_KeepsTheMessageAsItIs()
        {
            var persistence = new Mock<IChatPersistenceService>();
            var manager = CreateManager(persistence);

            manager.AddUserMessage("what is on the screen", null, new List<string> { "data:image/png;base64,AAAA" });
            manager.AddAssistantMessage(Answer);
            var original = manager.GetHistoryCopy()[0];

            await manager.MoveLastExchangeToNewSessionAsync();

            Assert.That(manager.GetHistoryCopy()[0], Is.SameAs(original), "the exchange is carried by reference, images included");
        }

        [Test]
        public async Task ToolResultWithoutACall_IsNotPassedToTheFormatter()
        {
            var persistence = new Mock<IChatPersistenceService>();
            var formatter = new Mock<IToolResultMarkdownFormatter>();
            var manager = CreateManager(persistence, formatter.Object);

            manager.AddUserMessage("do the work");
            manager.AddAssistantMessage(null, new List<ToolCallRecord>
            {
                new ToolCallRecord { Index = 0, CallId = "c1", FunctionName = "read_file_lines", ArgumentsJson = "{}" }
            });
            manager.AddToolExecutionResultMessages(new[] { new ChatMessage("tool", "{\"file_path\":\"a.cs\",\"content\":[[\"1\",\"one\"]],\"success\":true}", "unknown-call") });
            manager.AddAssistantMessage(Answer);

            await manager.ConsolidateLastExchangeAsync();

            formatter.Verify(
                f => f.FormatToolResults(It.IsAny<IEnumerable<(string FunctionName, string JsonContent)>>()),
                Times.Never,
                "a result that answers no call of the step cannot be named");
            Assert.That(manager.GetHistoryCopy()[0].Content, Is.EqualTo("do the work"));
        }

        [Test]
        public async Task Consolidate_WritesTheSameTwoMessagesThatRemainInHistory()
        {
            var persistence = new Mock<IChatPersistenceService>();
            IReadOnlyList<ChatMessage> written = null;
            persistence
                .Setup(p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Callback<IReadOnlyList<ChatMessage>, bool, CancellationToken>((messages, _, __) => written = messages)
                .ReturnsAsync(true);
            var manager = CreateManager(persistence, new ToolResultMarkdownFormatter());

            manager.AddUserMessage("do the work");
            manager.AddAssistantMessage(null, new List<ToolCallRecord>
            {
                new ToolCallRecord { Index = 0, CallId = "c1", FunctionName = "read_file_lines", ArgumentsJson = "{}" }
            });
            manager.AddToolExecutionResultMessages(new[]
            {
                new ChatMessage("tool", "{\"file_path\":\"a.cs\",\"content\":[[\"1\",\"one\"]],\"success\":true}", "c1")
            });
            manager.AddAssistantMessage(Answer);

            await manager.ConsolidateLastExchangeAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(written, Is.Not.Null);
            Assert.That(written.Count, Is.EqualTo(history.Count));
            Assert.That(written[0], Is.SameAs(history[0]));
            Assert.That(written[1], Is.SameAs(history[1]));
        }

        // ---------- helpers ----------

        private static ChatHistoryManager CreateManager(Mock<IChatPersistenceService> persistence, IToolResultMarkdownFormatter formatter = null)
        {
            var settings = new Mock<ISettingsManager>();
            settings.Setup(s => s.SystemPrompt).Returns("sys");

            return new ChatHistoryManager(settings.Object, persistence.Object, new ProviderPolicy(), formatter);
        }

        /// <summary>An answered exchange followed by more tool steps than the lookback window holds.</summary>
        private static ChatHistoryManager WithAnOldExchangeBehindTheLookback(ChatHistoryManager manager)
        {
            manager.AddUserMessage("old prompt");
            manager.AddAssistantMessage("old answer");

            for (int i = 0; i < 801; i++)
                manager.AddToolExecutionResultMessages(new[] { new ChatMessage("tool", "step " + i, "c" + i) });

            return manager;
        }

        /// <summary>
        /// Consolidates one step made of the given tool results (in call order) and returns the user content of
        /// the consolidated history.
        /// </summary>
        private static async Task<string> ConsolidateAsync(params (string FunctionName, string Json)[] results)
        {
            var settings = new Mock<ISettingsManager>();
            settings.Setup(s => s.SystemPrompt).Returns("sys");

            var manager = new ChatHistoryManager(
                settings.Object,
                new Mock<IChatPersistenceService>().Object,
                new ProviderPolicy(),
                new ToolResultMarkdownFormatter());

            manager.AddUserMessage("do the work");

            if (results.Length > 0)
            {
                var calls = new List<ToolCallRecord>();
                var messages = new List<ChatMessage>();

                for (int i = 0; i < results.Length; i++)
                {
                    string callId = "c" + (i + 1);
                    calls.Add(new ToolCallRecord
                    {
                        Index = i,
                        CallId = callId,
                        FunctionName = results[i].FunctionName,
                        ArgumentsJson = "{}"
                    });
                    messages.Add(new ChatMessage("tool", results[i].Json, callId));
                }

                manager.AddAssistantMessage(null, calls);
                manager.AddToolExecutionResultMessages(messages);
            }

            manager.AddAssistantMessage(Answer);

            await manager.ConsolidateLastExchangeAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));
            Assert.That(history[1].Content, Is.EqualTo(Answer), "the final answer is kept as is");

            // The formatter builds its lines with StringBuilder.AppendLine (Environment.NewLine).
            return ((string)history[0].Content).Replace("\r\n", "\n");
        }

        private static int Count(string text, string value)
        {
            int count = 0;
            int index = text.IndexOf(value, StringComparison.Ordinal);

            while (index >= 0)
            {
                count++;
                index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal);
            }

            return count;
        }
    }
}
