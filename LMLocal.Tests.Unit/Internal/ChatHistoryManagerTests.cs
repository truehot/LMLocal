using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using System.Linq;
using LMLocal.Application.Chat;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.LlmApi.Provider;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Infrastructure.Tooling;
using Newtonsoft.Json.Linq;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit
{
    [TestFixture]
    public class ChatHistoryManagerTests
    {
        [Test]
        public async Task ReplaceHistoryWithNewSessionAsync_ReplacesHistory_SkipsNulls_AndStartsNewSession()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var mockPersistence = new Mock<IChatPersistenceService>();
            mockPersistence
                .Setup(p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);
            var manager = new ChatHistoryManager(mockSettings.Object, mockPersistence.Object, new ProviderPolicy());
            manager.AddUserMessage("first");

            var saved = await manager.ReplaceHistoryWithNewSessionAsync(new List<ChatMessage>
            {
                new ChatMessage("user", "prompt"),
                null,
                new ChatMessage("assistant", "answer")
            });

            Assert.That(saved, Is.True);
            Assert.That(manager.GetHistoryCopy().Select(m => m.Content), Is.EqualTo(new[] { "prompt", "answer" }));
            mockPersistence.Verify(
                p => p.StartSessionWithMessagesAsync(It.Is<IReadOnlyList<ChatMessage>>(m => m.Count == 2), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Test]
        public void AddUserMessage_AddsMessageToHistory()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("hello");
            var history = manager.GetHistoryCopy();

            Assert.That(history.Count, Is.EqualTo(1));
            Assert.That(history[0].Role, Is.EqualTo("user"));
            Assert.That(history[0].Content, Is.EqualTo("hello"));
        }

        [Test]
        public void AddUserMessage_WithImages_BuildsMultimodalContent()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            var images = new List<string>
            {
                "data:image/png;base64,AAAA",
                "data:image/png;base64,BBBB"
            };
            manager.AddUserMessage("describe", null, images);
            var history = manager.GetHistoryCopy();

            Assert.That(history.Count, Is.EqualTo(1));
            var parts = history[0].Content as List<ContentPart>;
            Assert.That(parts, Is.Not.Null);
            Assert.That(parts.Count, Is.EqualTo(3)); // text + 2 images
            Assert.That(parts[0].Type, Is.EqualTo("text"));
            Assert.That(parts[0].Text, Is.EqualTo("describe"));
            Assert.That(parts[1].Type, Is.EqualTo("image_url"));
            Assert.That(parts[1].ImageUrl.Url, Is.EqualTo("data:image/png;base64,AAAA"));
            Assert.That(parts[2].Type, Is.EqualTo("image_url"));
        }

        [Test]
        public void AddUserMessage_WithImagesAndNoText_OmitsTextPart()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("", null, new List<string> { "data:image/png;base64,AAAA" });
            var history = manager.GetHistoryCopy();

            var parts = history[0].Content as List<ContentPart>;
            Assert.That(parts, Is.Not.Null);
            Assert.That(parts.Count, Is.EqualTo(1));
            Assert.That(parts[0].Type, Is.EqualTo("image_url"));
        }

        [Test]
        public void AddUserMessage_WithoutImages_StillUsesPlainString()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("hello", null, null);
            var history = manager.GetHistoryCopy();

            Assert.That(history[0].Content, Is.EqualTo("hello"));
        }

        [Test]
        public void ContentTextExtractor_ExtractTextContent_HandlesAllShapes()
        {
            Assert.That(ContentTextExtractor.ExtractTextContent("hello"), Is.EqualTo("hello"));
            Assert.That(ContentTextExtractor.ExtractTextContent(null), Is.EqualTo(""));

            var parts = new List<ContentPart>
            {
                new ContentPart { Type = "text", Text = "a" },
                new ContentPart { Type = "image_url", ImageUrl = new ImageUrlInfo { Url = "data:image/png;base64,x" } },
                new ContentPart { Type = "text", Text = "b" }
            };
            Assert.That(ContentTextExtractor.ExtractTextContent(parts), Is.EqualTo("ab"));
        }

        [Test]
        public void ReplaceHistory_ReturnsFalse_WhenSizeMismatch()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("a");

            var result = manager.ReplaceHistoryAndPersistAsync("summary", new System.Collections.Generic.List<ChatMessage> { new ChatMessage("user", "recent") }, expectedSize: 0, summaryModelId: "m").GetAwaiter().GetResult();

            Assert.That(result, Is.False);
            Assert.That(manager.GetHistoryCopy().Count, Is.EqualTo(1));
        }


        [Test]
        public void AddAssistantMessage_DoesNotAddEmpty()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddAssistantMessage("");
            var history = manager.GetHistoryCopy();

            Assert.That(history.Count, Is.EqualTo(0));
        }

        [Test]
        public void AddAssistantMessage_CallsPersistenceService()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var mockPersistence = new Mock<IChatPersistenceService>();
            var manager = new ChatHistoryManager(mockSettings.Object, mockPersistence.Object, new ProviderPolicy());

            manager.AddUserMessage("hello");
            manager.AddAssistantMessage("response");

            mockPersistence.Verify(p => p.SaveLastMessageAsync(It.IsAny<ChatMessage>(), It.IsAny<System.Threading.CancellationToken>()), Times.Exactly(2));
        }

        [Test]
        public void AddUserMessage_WithDynamicSettings_DoesNotStripContent()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            mockSettings.Setup(s => s.Current).Returns(new AppSettings());
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("**bold**");
            var history = manager.GetHistoryCopy();

            Assert.That(history[0].Content, Does.Contain("**"));
        }

        [Test]
        public void AddAssistantMessage_WithDynamicSettings_DoesNotStripContent()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            mockSettings.Setup(s => s.Current).Returns(new AppSettings());
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddAssistantMessage("**bold**");
            var history = manager.GetHistoryCopy();

            Assert.That(history[0].Content, Does.Contain("**"));
        }

        [Test]
        public void Clear_RemovesAllMessages()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());
            manager.AddUserMessage("a");
            manager.AddAssistantMessage("b");

            manager.Clear();
            var history = manager.GetHistoryCopy();

            Assert.That(history.Count, Is.EqualTo(0));
        }

        [Test]
        public void Clear_MarksNewSession()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var mockPersistence = new Mock<IChatPersistenceService>();
            var manager = new ChatHistoryManager(mockSettings.Object, mockPersistence.Object, new ProviderPolicy());

            manager.Clear();

            mockPersistence.Verify(
                p => p.MarkNewSessionAsync(It.IsAny<System.Threading.CancellationToken>()),
                Times.Once);
        }

        [Test]
        public void DependencyInjection_ChatHistoryManager_CreatesSuccessfullyWithDependencies()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("Test system prompt");

            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            Assert.That(manager, Is.Not.Null);
            Assert.That(manager, Is.InstanceOf<ChatHistoryManager>());
        }

        [Test]
        public void AddAssistantMessage_WithContentAndToolCalls_AddsSingleMessage()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var mockPersistence = new Mock<IChatPersistenceService>();

            var manager = new ChatHistoryManager(mockSettings.Object, mockPersistence.Object, new ProviderPolicy());

            var toolCalls = new System.Collections.Generic.List<ToolCallRecord>
            {
                new ToolCallRecord { CallId = "c1", FunctionName = "search", ArgumentsJson = "{}" },
                new ToolCallRecord { CallId = "c2", FunctionName = "read", ArgumentsJson = "{\"path\":\"/x\"}" }
            };

            manager.AddAssistantMessage("Here is the result", toolCalls);

            var history = manager.GetHistoryCopy();

            Assert.That(history.Count, Is.EqualTo(1));
            Assert.That(history[0].Role, Is.EqualTo("assistant"));
            Assert.That(history[0].Content, Is.EqualTo("Here is the result"));

            var toolCallsObj = history[0].ToolCalls;
            Assert.That(toolCallsObj, Is.Not.Null);
            Assert.That(toolCallsObj.Count, Is.EqualTo(2));
            Assert.That(toolCallsObj[0].Id, Is.EqualTo("c1"));
            Assert.That(toolCallsObj[0].Name, Is.EqualTo("search"));
            Assert.That(toolCallsObj[1].Id, Is.EqualTo("c2"));
            Assert.That(toolCallsObj[1].Arguments, Is.EqualTo("{\"path\":\"/x\"}"));

            mockPersistence.Verify(
                p => p.SaveLastMessageAsync(It.IsAny<ChatMessage>(), It.IsAny<System.Threading.CancellationToken>()),
                Times.Once);
        }


        [Test]
        public void AddUserMessage_WithActiveDocumentContent_MergesContent()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("Explain this code", "public class Foo { }");

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(1));
            Assert.That(history[0].Role, Is.EqualTo("user"));
            Assert.That(history[0].Content as string, Does.Not.Contain("Reference code:"));
            Assert.That(history[0].Content as string, Does.Contain("public class Foo { }"));
            Assert.That(history[0].Content as string, Does.Contain("Explain this code"));
        }


        [Test]
        public async Task LoadSessionByIdAsync_PopulatesHistoryAndForksNewSession()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            mockSettings.Setup(s => s.Current).Returns(new AppSettings());

            var mockPersistence = new Mock<IChatPersistenceService>();
            mockPersistence
                .Setup(p => p.LoadSessionByIdAsync("sid", It.IsAny<bool>(), It.IsAny<System.Threading.CancellationToken>()))
                .ReturnsAsync(new List<ChatMessage>
                {
                    new ChatMessage("user", "q1"),
                    new ChatMessage("assistant", "a1")
                });

            var manager = new ChatHistoryManager(mockSettings.Object, mockPersistence.Object, new ProviderPolicy());

            var messages = await manager.LoadSessionByIdAsync("sid");

            // History must contain the loaded messages (regression: AddRange was missing)
            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));
            Assert.That(history[0].Content, Is.EqualTo("q1"));
            Assert.That(history[1].Content, Is.EqualTo("a1"));

            // Returned list matches history
            Assert.That(messages.Count, Is.EqualTo(2));

            // Must fork into a new session that carries the loaded messages with it (regression: the fork
            // used to write only a marker, so after a restart it contained nothing of the loaded history)
            mockPersistence.Verify(
                p => p.StartSessionWithMessagesAsync(
                    It.Is<IReadOnlyList<ChatMessage>>(m =>
                        m.Count == 2
                        && (string)m[0].Content == "q1"
                        && (string)m[1].Content == "a1"),
                    false,
                    It.IsAny<System.Threading.CancellationToken>()),
                Times.Once,
                "Must fork a new session with the loaded messages so continuation does not mutate the loaded session");
            mockPersistence.Verify(
                p => p.MarkNewSessionAsync(It.IsAny<System.Threading.CancellationToken>()),
                Times.Never);
        }

        [Test]
        public async Task LoadSessionByIdAsync_EmptyResult_DoesNotForkNorClear()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            mockSettings.Setup(s => s.Current).Returns(new AppSettings());

            var mockPersistence = new Mock<IChatPersistenceService>();
            mockPersistence
                .Setup(p => p.LoadSessionByIdAsync("empty", It.IsAny<bool>(), It.IsAny<System.Threading.CancellationToken>()))
                .ReturnsAsync(new List<ChatMessage>());

            var manager = new ChatHistoryManager(mockSettings.Object, mockPersistence.Object, new ProviderPolicy());
            manager.AddUserMessage("existing");

            var messages = await manager.LoadSessionByIdAsync("empty");

            Assert.That(messages.Count, Is.EqualTo(0));

            // Existing history must be untouched
            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(1));

            // No fork for empty result
            mockPersistence.Verify(
                p => p.MarkNewSessionAsync(It.IsAny<System.Threading.CancellationToken>()),
                Times.Never);
        }

        [Test]
        public void AddUserMessage_WithActiveDocumentContent_PreservesRoundTrip()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("base");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("tell a joke", "some reference code");
            manager.AddAssistantMessage("Why did the chicken...", new List<ToolCallRecord>());

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));
            Assert.That(history[0].Role, Is.EqualTo("user"));
            Assert.That(history[1].Role, Is.EqualTo("assistant"));
        }

        // ---------- BuildUserMessagesWithHistory / LlamaCpp normalization ----------

        [Test]
        public void BuildMessages_NonLlamaCpp_ReturnsHistoryUnchanged()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            mockSettings.Setup(s => s.Current).Returns(new AppSettings { Provider = "openai" });
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("hello");
            manager.AddAssistantMessage("world");
            manager.AddUserMessage("next");

            var messages = manager.BuildUserMessagesWithHistory();

            Assert.That(messages.Count, Is.EqualTo(4)); // system, user, assistant, user
            Assert.That(messages[0].Role, Is.EqualTo("system"));
            Assert.That(messages[1].Role, Is.EqualTo("user"));
            Assert.That(messages[1].Content, Is.EqualTo("hello"));
            Assert.That(messages[2].Role, Is.EqualTo("assistant"));
            Assert.That(messages[3].Role, Is.EqualTo("user"));
            Assert.That(messages[3].Content, Is.EqualTo("next"));
        }

        [Test]
        public void BuildMessages_LlamaCpp_EmptyHistory_NoPlaceholder()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            mockSettings.Setup(s => s.Current).Returns(new AppSettings { Provider = "llamacpp" });
            mockSettings.Setup(s => s.AssistantPlaceholder).Returns("INTERRUPTED");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.EnsureHistoryNormalized();
            manager.AddUserMessage("first prompt");
            var messages = manager.BuildUserMessagesWithHistory();

            Assert.That(messages.Count, Is.EqualTo(2)); // system + user, no placeholder needed
            Assert.That(messages[0].Role, Is.EqualTo("system"));
            Assert.That(messages[1].Role, Is.EqualTo("user"));
            Assert.That(messages[1].Content, Is.EqualTo("first prompt"));
        }

        [Test]
        public void BuildMessages_LlamaCpp_DanglingAssistantToolCalls_Removed()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            mockSettings.Setup(s => s.Current).Returns(new AppSettings { Provider = "llamacpp" });
            mockSettings.Setup(s => s.AssistantPlaceholder).Returns("INTERRUPTED");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("search for files");
            manager.AddAssistantMessage("ok searching", new List<ToolCallRecord>
            {
                new ToolCallRecord { CallId = "c1", FunctionName = "find", ArgumentsJson = "{}" }
            });
            manager.EnsureHistoryNormalized();
            manager.AddUserMessage("retry");
            var messages = manager.BuildUserMessagesWithHistory();

            // Dangling assistant(tc) → placeholder after user.
            // Result: system, user, assistant(pl), user("retry")
            Assert.That(messages.Count, Is.EqualTo(4));
            Assert.That(messages[0].Role, Is.EqualTo("system"));
            Assert.That(messages[1].Role, Is.EqualTo("user"));
            Assert.That(messages[1].Content, Is.EqualTo("search for files"));
            Assert.That(messages[2].Role, Is.EqualTo("assistant"));
            Assert.That(messages[2].Content, Is.EqualTo("INTERRUPTED"));
            Assert.That(messages[2].ToolCalls, Is.Null);
            Assert.That(messages[3].Role, Is.EqualTo("user"));
            Assert.That(messages[3].Content, Is.EqualTo("retry"));
        }

        [Test]
        public void BuildMessages_LlamaCpp_ConsecutiveUsers_InsertsPlaceholder()
        {
            // Regression: consecutive user messages without assistant between them.
            // EnsureHistoryNormalized removes the first lone user (no assistant follows)
            // and processes the second through the isInsidePrompt path.
            // The last user added after normalization appears via the raw tail.
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            mockSettings.Setup(s => s.Current).Returns(new AppSettings { Provider = "llamacpp" });
            mockSettings.Setup(s => s.AssistantPlaceholder).Returns("INTERRUPTED");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("first");
            manager.AddUserMessage("second");
            manager.EnsureHistoryNormalized();
            manager.AddUserMessage("third");
            var messages = manager.BuildUserMessagesWithHistory();

            var roles = messages.Select(m => m.Role).ToList();
            // "first" removed (no assistant follows), "second" consumed by isInsidePrompt,
            // "third" added via AddUserMessage after normalization → appears in raw tail.
            Assert.That(roles, Is.EqualTo(new List<string>
                { "system", "user" }));
            Assert.That(messages[1].Content, Is.EqualTo("third"));
        }

        [Test]
        public void BuildMessages_LlamaCpp_NormalToolRound_Preserved()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            mockSettings.Setup(s => s.Current).Returns(new AppSettings { Provider = "llamacpp" });
            mockSettings.Setup(s => s.AssistantPlaceholder).Returns("INTERRUPTED");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("find files");
            manager.AddAssistantMessage("using tool", new List<ToolCallRecord>
            {
                new ToolCallRecord { CallId = "c1", FunctionName = "find", ArgumentsJson = "{}" }
            });
            manager.AddToolExecutionResultMessages(new[]
            {
                new ChatMessage("tool", "result1", "c1")
            });
            manager.AddAssistantMessage("found file.txt");
            manager.EnsureHistoryNormalized();
            manager.AddUserMessage("thanks");
            var messages = manager.BuildUserMessagesWithHistory();

            var roles = messages.Select(m => m.Role).ToList();
            Assert.That(roles, Is.EqualTo(new List<string>
                { "system", "user", "assistant", "tool", "assistant", "user" }));
            Assert.That(messages[2].ToolCalls, Is.Not.Null);
        }

        [Test]
        public void BuildMessages_LlamaCpp_CacheHit_NoReNormalization()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            mockSettings.Setup(s => s.Current).Returns(new AppSettings { Provider = "llamacpp" });
            mockSettings.Setup(s => s.AssistantPlaceholder).Returns("INTERRUPTED");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("hello");
            manager.AddAssistantMessage("world");
            manager.EnsureHistoryNormalized();
            manager.AddUserMessage("one");
            var first = manager.BuildUserMessagesWithHistory();
            manager.EnsureHistoryNormalized();
            manager.AddUserMessage("two");
            var second = manager.BuildUserMessagesWithHistory();

            Assert.That(first.Select(m => m.Role).ToList(),
                Is.EqualTo(second.Select(m => m.Role).ToList()));
        }

        [Test]
        public void BuildMessages_LlamaCpp_CacheExtend_AfterAppend()
        {
            // Regression: incremental cache extension after new messages appended to history.
            // EnsureHistoryNormalized only processes the tail from _lastCheckedVersion.
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            mockSettings.Setup(s => s.Current).Returns(new AppSettings { Provider = "llamacpp" });
            mockSettings.Setup(s => s.AssistantPlaceholder).Returns("INTERRUPTED");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            // Populate cache
            manager.AddUserMessage("u1");
            manager.AddAssistantMessage("a1");
            manager.EnsureHistoryNormalized();
            manager.AddUserMessage("u2");
            manager.BuildUserMessagesWithHistory();

            // Append: real flow is AddUserMessage → BuildMessages → AddAssistantMessage
            manager.AddAssistantMessage("a2");
            manager.EnsureHistoryNormalized();
            manager.AddUserMessage("u3");
            var result = manager.BuildUserMessagesWithHistory();

            // All 4 history messages present + system = 5 minimum
            Assert.That(result.Count, Is.GreaterThanOrEqualTo(5));
            Assert.That(result[0].Role, Is.EqualTo("system"));
            Assert.That(result[result.Count - 1].Role, Is.EqualTo("user"));
            Assert.That(result[result.Count - 1].Content, Is.EqualTo("u3"));
        }

        [Test]
        public void BuildMessages_LlamaCpp_ToolToUser_InsertsPlaceholder()
        {
            // Regression: EnsureHistoryNormalized inserts assistant placeholder
            // when tool result is the last message (dangling tool call, no assistant response).
            // The tool message is preserved, placeholder closes the turn.
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            mockSettings.Setup(s => s.Current).Returns(new AppSettings { Provider = "llamacpp" });
            mockSettings.Setup(s => s.AssistantPlaceholder).Returns("INTERRUPTED");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("search files");
            manager.AddAssistantMessage("using tool", new List<ToolCallRecord>
            {
                new ToolCallRecord { CallId = "c1", FunctionName = "find", ArgumentsJson = "{}" }
            });
            manager.AddToolExecutionResultMessages(new[]
            {
                new ChatMessage("tool", "result1", "c1")
            });
            // No assistant response after tool — next is user directly.
            manager.EnsureHistoryNormalized();
            manager.AddUserMessage("next question");
            var messages = manager.BuildUserMessagesWithHistory();

            var roles = messages.Select(m => m.Role).ToList();
            Assert.That(roles, Is.EqualTo(new List<string>
                { "system", "user", "assistant", "tool", "assistant", "user" }));
            Assert.That(messages[2].ToolCalls, Is.Not.Null);
            Assert.That(messages[4].Content, Is.EqualTo("INTERRUPTED"));   // placeholder
            Assert.That(messages[4].ToolCalls, Is.Null);
            Assert.That(messages[5].Content, Is.EqualTo("next question"));
        }

        [Test]
        public void BuildMessages_LlamaCpp_InterruptedPlaceholderBetweenToolAndUser_Removed()
        {
            // Regression: when a previous generation was interrupted, the error handler
            // adds assistant("The previous response was interrupted.") between tool results
            // and a new user message. This stale placeholder must be removed so that
            // the tool→user gap handler can insert a fresh placeholder.
            // History: user → assistant(tc) → tool → assistant(placeholder) → user(new)
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            mockSettings.Setup(s => s.Current).Returns(new AppSettings { Provider = "llamacpp" });
            mockSettings.Setup(s => s.AssistantPlaceholder).Returns("INTERRUPTED");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("search files");
            manager.AddAssistantMessage("using tool", new List<ToolCallRecord>
            {
                new ToolCallRecord { CallId = "c1", FunctionName = "find", ArgumentsJson = "{}" }
            });
            manager.AddToolExecutionResultMessages(new[]
            {
                new ChatMessage("tool", "result1", "c1")
            });
            // Simulate interrupted generation: error handler added placeholder assistant
            manager.AddAssistantMessage("INTERRUPTED");
            manager.EnsureHistoryNormalized();
            manager.AddUserMessage("continue please");
            var messages = manager.BuildUserMessagesWithHistory();

            var roles = messages.Select(m => m.Role).ToList();
            // Stale placeholder removed, fresh placeholder inserted between tool and user.
            // Expected: system, user, assistant(tc), tool, assistant(pl), user
            Assert.That(roles, Is.EqualTo(new List<string>
                { "system", "user", "assistant", "tool", "assistant", "user" }));
            Assert.That(messages[2].ToolCalls, Is.Not.Null);
            Assert.That(messages[4].Content, Is.EqualTo("INTERRUPTED"));   // fresh placeholder
            Assert.That(messages[4].ToolCalls, Is.Null);
            Assert.That(messages[5].Content, Is.EqualTo("continue please"));
        }

        [Test]
        public void BuildMessages_LlamaCpp_LegitimateAssistantAfterTool_Preserved()
        {
            // A real assistant response after tool results (content != placeholder text)
            // must pass through unchanged — only the known interruption placeholder is removed.
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            mockSettings.Setup(s => s.Current).Returns(new AppSettings { Provider = "llamacpp" });
            mockSettings.Setup(s => s.AssistantPlaceholder).Returns("INTERRUPTED");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("search files");
            manager.AddAssistantMessage("using tool", new List<ToolCallRecord>
            {
                new ToolCallRecord { CallId = "c1", FunctionName = "find", ArgumentsJson = "{}" }
            });
            manager.AddToolExecutionResultMessages(new[]
            {
                new ChatMessage("tool", "result1", "c1")
            });
            // Legitimate final response from the model (not the interruption placeholder)
            manager.AddAssistantMessage("found file.txt");
            manager.EnsureHistoryNormalized();
            manager.AddUserMessage("thanks");
            var messages = manager.BuildUserMessagesWithHistory();

            var roles = messages.Select(m => m.Role).ToList();
            // Real assistant response preserved as-is; no placeholder needed.
            // Expected: system, user, assistant(tc), tool, assistant("found file.txt"), user
            Assert.That(roles, Is.EqualTo(new List<string>
                { "system", "user", "assistant", "tool", "assistant", "user" }));
            Assert.That(messages[2].ToolCalls, Is.Not.Null);
            Assert.That(messages[4].Content, Is.EqualTo("found file.txt")); // real response kept
            Assert.That(messages[4].ToolCalls, Is.Null);
            Assert.That(messages[5].Content, Is.EqualTo("thanks"));
        }


        // ---------- EnsureHistoryNormalized edge cases ----------

        [Test]
        public void EnsureHistoryNormalized_SingleUserMessage_SkippedFromCachePresentInTail()
        {
            // Single user message with no assistant response: normalization skips it
            // from cache (it's the last message), and it's also past _lastCheckedVersion
            // so it won't appear in the raw tail — effectively lost.
            // Only the user added _after_ normalization survives.
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            mockSettings.Setup(s => s.Current).Returns(new AppSettings { Provider = "llamacpp" });
            mockSettings.Setup(s => s.AssistantPlaceholder).Returns("INTERRUPTED");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("lone message");
            manager.EnsureHistoryNormalized();
            manager.AddUserMessage("next");
            var messages = manager.BuildUserMessagesWithHistory();

            var roles = messages.Select(m => m.Role).ToList();
            // Lone user skipped from cache (isLast in snapshot), also past _lastCheckedVersion.
            // Only the post-normalization user appears.
            Assert.That(roles, Is.EqualTo(new List<string>
                { "system", "user" }));
            Assert.That(messages[1].Content, Is.EqualTo("next"));
        }

        [Test]
        public void EnsureHistoryNormalized_MultipleToolRounds_Preserved()
        {
            // Multiple sequential assistant(tc)→tool rounds within a single user turn.
            // user → assistant(tc1) → tool1 → assistant(tc2) → tool2 → assistant(final) → user
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            mockSettings.Setup(s => s.Current).Returns(new AppSettings { Provider = "llamacpp" });
            mockSettings.Setup(s => s.AssistantPlaceholder).Returns("INTERRUPTED");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("complex task");
            manager.AddAssistantMessage("step 1", new List<ToolCallRecord>
            {
                new ToolCallRecord { CallId = "c1", FunctionName = "search", ArgumentsJson = "{}" }
            });
            manager.AddToolExecutionResultMessages(new[]
            {
                new ChatMessage("tool", "result1", "c1")
            });
            manager.AddAssistantMessage("step 2", new List<ToolCallRecord>
            {
                new ToolCallRecord { CallId = "c2", FunctionName = "read", ArgumentsJson = "{\"path\":\"/f\"}" }
            });
            manager.AddToolExecutionResultMessages(new[]
            {
                new ChatMessage("tool", "result2", "c2")
            });
            manager.AddAssistantMessage("all done");
            manager.EnsureHistoryNormalized();
            manager.AddUserMessage("thanks");
            var messages = manager.BuildUserMessagesWithHistory();

            var roles = messages.Select(m => m.Role).ToList();
            // Expected: system, user, assistant(tc1), tool, assistant(tc2), tool, assistant(final), user
            Assert.That(roles, Is.EqualTo(new List<string>
                { "system", "user", "assistant", "tool", "assistant", "tool", "assistant", "user" }));
            Assert.That(messages[2].ToolCalls, Is.Not.Null);
            Assert.That(messages[2].ToolCalls.Count, Is.EqualTo(1));
            Assert.That(messages[4].ToolCalls, Is.Not.Null);
            Assert.That(messages[4].ToolCalls.Count, Is.EqualTo(1));
            Assert.That(messages[6].Content, Is.EqualTo("all done"));
            Assert.That(messages[6].ToolCalls, Is.Null);
            Assert.That(messages[7].Content, Is.EqualTo("thanks"));
        }

        [Test]
        public void EnsureHistoryNormalized_DanglingToolResults_PlaceholderAdded()
        {
            // assistant(tc) → tool (last in history, no assistant after).
            // Normalization adds placeholder to close the tool→assistant gap.
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            mockSettings.Setup(s => s.Current).Returns(new AppSettings { Provider = "llamacpp" });
            mockSettings.Setup(s => s.AssistantPlaceholder).Returns("INTERRUPTED");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("find files");
            manager.AddAssistantMessage("using tool", new List<ToolCallRecord>
            {
                new ToolCallRecord { CallId = "c1", FunctionName = "find", ArgumentsJson = "{}" }
            });
            manager.AddToolExecutionResultMessages(new[]
            {
                new ChatMessage("tool", "result1", "c1")
            });
            // No assistant response — tool is last.
            manager.EnsureHistoryNormalized();
            manager.AddUserMessage("next");
            var messages = manager.BuildUserMessagesWithHistory();

            var roles = messages.Select(m => m.Role).ToList();
            Assert.That(roles, Is.EqualTo(new List<string>
                { "system", "user", "assistant", "tool", "assistant", "user" }));
            Assert.That(messages[4].Content, Is.EqualTo("INTERRUPTED"));
            Assert.That(messages[4].ToolCalls, Is.Null);
        }

        [Test]
        public void EnsureHistoryNormalized_NonLlamaCpp_NoOp()
        {
            // EnsureHistoryNormalized is a no-op for non-LlamaCpp providers.
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            mockSettings.Setup(s => s.Current).Returns(new AppSettings { Provider = "openai" });
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("hello");
            manager.AddUserMessage("world"); // consecutive users — would be removed by LlamaCpp normalization
            manager.EnsureHistoryNormalized();
            manager.AddUserMessage("again");
            var messages = manager.BuildUserMessagesWithHistory();

            // Non-LlamaCpp: all messages pass through as-is, no normalization.
            var roles = messages.Select(m => m.Role).ToList();
            Assert.That(roles, Is.EqualTo(new List<string>
                { "system", "user", "user", "user" }));
            Assert.That(messages[1].Content, Is.EqualTo("hello"));
            Assert.That(messages[2].Content, Is.EqualTo("world"));
            Assert.That(messages[3].Content, Is.EqualTo("again"));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("unknown-provider")]
        public void EnsureHistoryNormalized_EmptyOrUnknownProvider_NoOp(string provider)
        {
            var manager = CreateManagerWithConsecutiveUsers(new AppSettings { Provider = provider });

            manager.EnsureHistoryNormalized();
            manager.AddUserMessage("again");
            var roles = manager.BuildUserMessagesWithHistory().Select(m => m.Role).ToList();

            Assert.That(roles, Is.EqualTo(new List<string> { "system", "user", "user", "user" }));
        }

        [Test]
        public void EnsureHistoryNormalized_NoSettings_NoOp()
        {
            var manager = CreateManagerWithConsecutiveUsers(null);

            manager.EnsureHistoryNormalized();
            manager.AddUserMessage("again");
            var roles = manager.BuildUserMessagesWithHistory().Select(m => m.Role).ToList();

            Assert.That(roles, Is.EqualTo(new List<string> { "system", "user", "user", "user" }));
        }

        [TestCase("LlamaCpp")]
        [TestCase("LLAMACPP")]
        public void EnsureHistoryNormalized_LlamaCppInAnyCase_Normalizes(string provider)
        {
            var manager = CreateManagerWithConsecutiveUsers(new AppSettings { Provider = provider });

            manager.EnsureHistoryNormalized();
            manager.AddUserMessage("again");
            var messages = manager.BuildUserMessagesWithHistory();

            Assert.That(messages.Select(m => m.Role).ToList(), Is.EqualTo(new List<string> { "system", "user" }));
            Assert.That(messages[1].Content, Is.EqualTo("again"));
        }

        [Test]
        public void BuildMessages_AfterSwitchFromLlamaCpp_KeepsNormalizedCache()
        {
            // Compose does not look at the provider: the cache built under LlamaCpp outlives a provider switch.
            var settings = new AppSettings { Provider = "llamacpp" };
            var manager = CreateManagerWithConsecutiveUsers(settings);

            manager.EnsureHistoryNormalized();
            settings.Provider = "openai";
            manager.AddUserMessage("again");
            manager.EnsureHistoryNormalized();
            var messages = manager.BuildUserMessagesWithHistory();

            Assert.That(messages.Select(m => m.Role).ToList(), Is.EqualTo(new List<string> { "system", "user" }));
            Assert.That(messages[1].Content, Is.EqualTo("again"));
        }

        private static ChatHistoryManager CreateManagerWithConsecutiveUsers(AppSettings settings)
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            mockSettings.Setup(s => s.Current).Returns(settings);
            mockSettings.Setup(s => s.AssistantPlaceholder).Returns("INTERRUPTED");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("hello");
            manager.AddUserMessage("world");
            return manager;
        }

        // ---------- SetPendingAssistant ----------

        [Test]
        public void SetPendingAssistant_FlushedByAddToolExecutionResultMessages()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("find files");
            manager.SetPendingAssistant("using tool", new List<ToolCallRecord>
            {
                new ToolCallRecord { CallId = "c1", FunctionName = "find", ArgumentsJson = "{}" }
            });

            // Before flush — history has only user
            var before = manager.GetHistoryCopy();
            Assert.That(before.Count, Is.EqualTo(1));
            Assert.That(before[0].Role, Is.EqualTo("user"));

            // Flush via AddToolExecutionResultMessages
            manager.AddToolExecutionResultMessages(new[]
            {
                new ChatMessage("tool", "result1", "c1")
            });

            // After flush — assistant+tc, then tool results
            var after = manager.GetHistoryCopy();
            Assert.That(after.Count, Is.EqualTo(3));
            Assert.That(after[0].Role, Is.EqualTo("user"));
            Assert.That(after[1].Role, Is.EqualTo("assistant"));
            Assert.That(after[1].ToolCalls, Is.Not.Null);
            Assert.That(after[2].Role, Is.EqualTo("tool"));
            Assert.That(after[2].ToolCallId, Is.EqualTo("c1"));
        }

        [Test]
        public void SetPendingAssistant_ClearedOnClear()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.SetPendingAssistant("using tool", new List<ToolCallRecord>
            {
                new ToolCallRecord { CallId = "c1", FunctionName = "find", ArgumentsJson = "{}" }
            });
            manager.Clear();

            // Clear discards pending — AddToolExecutionResultMessages is a no-op for assistant
            manager.AddToolExecutionResultMessages(new[]
            {
                new ChatMessage("tool", "result1", "c1")
            });

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(1)); // only tool result, no assistant
            Assert.That(history[0].Role, Is.EqualTo("tool"));
        }

        [Test]
        public void SetPendingAssistant_NotInHistoryUntilFlushed()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("hello");
            manager.SetPendingAssistant("response", new List<ToolCallRecord>());

            // Pending should not appear in history copy
            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(1));
            Assert.That(history[0].Role, Is.EqualTo("user"));
        }

        // ---------- MoveLastExchangeToNewSession ----------

        [Test]
        public async Task MoveLastExchangeToNewSession_EmptyHistory_DoesNothing()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            await manager.MoveLastExchangeToNewSessionAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(0));
        }

        [Test]
        public async Task MoveLastExchangeToNewSession_NoUser_NothingMoved()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddAssistantMessage("response");
            manager.AddAssistantMessage("response2");

            await manager.MoveLastExchangeToNewSessionAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(0), "No user in history — should clear and keep nothing");
        }

        [Test]
        public async Task MoveLastExchangeToNewSession_UserOnlyNoAssistant_NothingMoved()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("hello");

            await manager.MoveLastExchangeToNewSessionAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(0), "User without assistant — should clear and keep nothing");
        }

        [Test]
        public async Task MoveLastExchangeToNewSession_UserAndAssistant_MovesPair()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("hello");
            manager.AddAssistantMessage("response");

            await manager.MoveLastExchangeToNewSessionAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));
            Assert.That(history[0].Role, Is.EqualTo("user"));
            Assert.That(history[0].Content, Is.EqualTo("hello"));
            Assert.That(history[1].Role, Is.EqualTo("assistant"));
            Assert.That(history[1].Content, Is.EqualTo("response"));
        }

        [Test]
        public async Task MoveLastExchangeToNewSession_MultipleExchanges_MovesOnlyLast()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            // First exchange
            manager.AddUserMessage("q1");
            manager.AddAssistantMessage("a1");
            // Second exchange
            manager.AddUserMessage("q2");
            manager.AddAssistantMessage("a2");

            await manager.MoveLastExchangeToNewSessionAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));
            Assert.That(history[0].Content, Is.EqualTo("q2"));
            Assert.That(history[1].Content, Is.EqualTo("a2"));
        }

        [Test]
        public async Task MoveLastExchangeToNewSession_WithToolCalls_MovesFullExchange()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("do something");
            manager.AddAssistantMessage(null, new List<ToolCallRecord>
            {
                new ToolCallRecord { Index = 0, CallId = "c1", FunctionName = "search", ArgumentsJson = "{}" }
            });
            manager.AddToolExecutionResultMessages(new[]
            {
                new ChatMessage("tool", "found", "c1")
            });
            manager.AddAssistantMessage("done");

            await manager.MoveLastExchangeToNewSessionAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(4));
            Assert.That(history[0].Role, Is.EqualTo("user"));
            Assert.That(history[0].Content, Is.EqualTo("do something"));
            Assert.That(history[1].Role, Is.EqualTo("assistant"));
            Assert.That(history[2].Role, Is.EqualTo("tool"));
            Assert.That(history[3].Role, Is.EqualTo("assistant"));
            Assert.That(history[3].Content, Is.EqualTo("done"));
        }

        [Test]
        public void ReplaceHistory_Success_AddsUserAssistantPair()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            // Fill with messages so expectedSize matches
            manager.AddUserMessage("u1");
            manager.AddAssistantMessage("a1");
            manager.AddUserMessage("u2");
            manager.AddAssistantMessage("a2");

            var recent = new List<ChatMessage>
            {
                new ChatMessage("user", "recent user"),
                new ChatMessage("assistant", "recent assistant")
            };

            var result = manager.ReplaceHistoryAndPersistAsync("compacted summary", recent, expectedSize: 4, summaryModelId: "model-x").GetAwaiter().GetResult();

            Assert.That(result, Is.True);
            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(4));

            // Pair: user prompt → assistant summary
            Assert.That(history[0].Role, Is.EqualTo("user"));
            Assert.That(history[0].Content, Is.EqualTo("Provide a brief summary of our previous session to continue."));
            Assert.That(history[1].Role, Is.EqualTo("assistant"));
            Assert.That(history[1].Content, Is.EqualTo("compacted summary"));
            Assert.That(history[1].ModelId, Is.EqualTo("model-x"), "the summary answer shows the model that wrote it");

            // Recent messages preserved
            Assert.That(history[2].Role, Is.EqualTo("user"));
            Assert.That(history[2].Content, Is.EqualTo("recent user"));
            Assert.That(history[3].Role, Is.EqualTo("assistant"));
            Assert.That(history[3].Content, Is.EqualTo("recent assistant"));
        }

        [Test]
        public void ReplaceHistory_Success_SummaryPairCarriesCreationTime()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("a");
            manager.AddAssistantMessage("b");

            var before = System.DateTime.UtcNow;
            var result = manager.ReplaceHistoryAndPersistAsync("compacted summary", null, expectedSize: 2, summaryModelId: "m").GetAwaiter().GetResult();
            var after = System.DateTime.UtcNow;

            Assert.That(result, Is.True);
            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));

            Assert.That(history[0].Timestamp, Is.Not.Null,
                "the summary is drawn as an answer, so it needs its time before the history is reloaded from the log");
            Assert.That(history[0].Timestamp.Value, Is.InRange(before, after));
            Assert.That(history[1].Timestamp, Is.EqualTo(history[0].Timestamp),
                "the request and its answer are one exchange and share the moment");
        }

        [Test]
        public void ReplaceHistory_Success_NullSummary_OnlyAddsRecent()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("a");
            manager.AddAssistantMessage("b");

            var recent = new List<ChatMessage>
            {
                new ChatMessage("user", "recent")
            };

            var result = manager.ReplaceHistoryAndPersistAsync(null, recent, expectedSize: 2, summaryModelId: null).GetAwaiter().GetResult();

            Assert.That(result, Is.True);
            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(1));
            Assert.That(history[0].Role, Is.EqualTo("user"));
            Assert.That(history[0].Content, Is.EqualTo("recent"));
        }

        // ---------- ConsolidateLastExchange ----------

        [Test]
        public async Task ConsolidateLastExchange_EmptyHistory_DoesNothing()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            await manager.ConsolidateLastExchangeAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(0));
        }

        [Test]
        public async Task ConsolidateLastExchange_NoUser_NothingMoved()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddAssistantMessage("response");

            await manager.ConsolidateLastExchangeAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(0), "No user in history — should clear and keep nothing");
        }

        [Test]
        public async Task ConsolidateLastExchange_UserOnlyNoAssistant_NothingMoved()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("hello");

            await manager.ConsolidateLastExchangeAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(0), "User without assistant — should clear and keep nothing");
        }

        [Test]
        public async Task ConsolidateLastExchange_UserAndAssistant_NoTools_KeepsBoth()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("hello");
            manager.AddAssistantMessage("response");

            await manager.ConsolidateLastExchangeAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));
            Assert.That(history[0].Role, Is.EqualTo("user"));
            Assert.That(history[0].Content, Is.EqualTo("hello"));
            Assert.That(history[1].Role, Is.EqualTo("assistant"));
            Assert.That(history[1].Content, Is.EqualTo("response"));
        }

        [Test]
        public async Task ConsolidateLastExchange_WithToolResults_MergesIntoUser()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy(), new ToolResultMarkdownFormatter());

            // Simulate: user → tool call → tool result → final assistant
            manager.AddUserMessage("read file Program.cs");
            manager.AddAssistantMessage(null, new List<ToolCallRecord>
            {
                new ToolCallRecord { Index = 0, CallId = "c1", FunctionName = "read_file_lines", ArgumentsJson = "{}" }
            });
            manager.AddToolExecutionResultMessages(new[]
            {
                new ChatMessage("tool",
                    "{\"file_path\":\"src/Program.cs\",\"content\":\"using System;\\nclass Program {}\",\"success\":true}",
                    "c1")
            });
            manager.AddAssistantMessage("Here is the file content.");

            await manager.ConsolidateLastExchangeAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));
            Assert.That(history[0].Role, Is.EqualTo("user"));
            Assert.That(history[1].Role, Is.EqualTo("assistant"));
            Assert.That(history[1].Content, Is.EqualTo("Here is the file content."));

            // User message should contain original text + formatted tool results
            var userContent = history[0].Content as string;
            Assert.That(userContent, Does.Contain("read file Program.cs"));
            Assert.That(userContent, Does.Contain("## Tool Results"));
            Assert.That(userContent, Does.Contain("src/Program.cs"));
            Assert.That(userContent, Does.Contain("```csharp"));
            Assert.That(userContent, Does.Contain("using System;"));
        }

        [Test]
        public async Task ConsolidateLastExchange_MultipleExchanges_ConsolidatesOnlyLast()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            // First exchange
            manager.AddUserMessage("q1");
            manager.AddAssistantMessage("a1");
            // Second exchange
            manager.AddUserMessage("q2");
            manager.AddAssistantMessage("a2");

            await manager.ConsolidateLastExchangeAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));
            Assert.That(history[0].Content, Is.EqualTo("q2"));
            Assert.That(history[1].Content, Is.EqualTo("a2"));
        }

        [Test]
        public async Task ConsolidateLastExchange_MultipleToolResults_AllMerged()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy(), new ToolResultMarkdownFormatter());

            // Simulate multiple tool results (e.g., read_file + get_solution_overview)
            manager.AddUserMessage("analyze the project");
            manager.AddAssistantMessage(null, new List<ToolCallRecord>
            {
                new ToolCallRecord { Index = 0, CallId = "c1", FunctionName = "get_solution_overview", ArgumentsJson = "{}" },
                new ToolCallRecord { Index = 1, CallId = "c2", FunctionName = "read_file_lines", ArgumentsJson = "{}" }
            });
            manager.AddToolExecutionResultMessages(new[]
            {
                new ChatMessage("tool",
                    "{\"solution_name\":\"MyApp\",\"total_projects\":2,\"total_files\":100,\"projects\":[{\"name\":\"MyApp\",\"language\":\"C#\",\"file_count\":80}],\"success\":true}",
                    "c1"),
                new ChatMessage("tool",
                    "{\"file_path\":\"src/Program.cs\",\"content\":\"using System;\",\"success\":true}",
                    "c2")
            });
            manager.AddAssistantMessage("Here is the analysis.");

            await manager.ConsolidateLastExchangeAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));
            var userContent = history[0].Content as string;

            // Both tool results should be present
            Assert.That(userContent, Does.Contain("analyze the project"));
            Assert.That(userContent, Does.Contain("MyApp"));
            Assert.That(userContent, Does.Contain("src/Program.cs"));
            Assert.That(userContent, Does.Contain("```csharp"));

            // Final assistant preserved
            Assert.That(history[1].Content, Is.EqualTo("Here is the analysis."));
        }

        [Test]
        public async Task ConsolidateLastExchange_UnknownToolJson_Skipped()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy(), new ToolResultMarkdownFormatter());

            manager.AddUserMessage("run custom tool");
            manager.AddAssistantMessage(null, new List<ToolCallRecord>
            {
                new ToolCallRecord { Index = 0, CallId = "c1", FunctionName = "custom_tool", ArgumentsJson = "{}" }
            });
            manager.AddToolExecutionResultMessages(new[]
            {
                new ChatMessage("tool",
                    "{\"custom_key\":\"custom_value\",\"status\":\"ok\"}",
                    "c1")
            });
            manager.AddAssistantMessage("Done.");

            await manager.ConsolidateLastExchangeAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));
            var userContent = history[0].Content as string;

            // Unknown tool JSON is silently skipped — no raw JSON block
            Assert.That(userContent, Does.Not.Contain("custom_key"));
            Assert.That(userContent, Does.Not.Contain("```json"));
            Assert.That(userContent, Is.EqualTo("run custom tool"));
        }


        [Test]
        public async Task ConsolidateLastExchange_ActiveDocument_MergedIntoUser()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy(), new ToolResultMarkdownFormatter());

            // Simulate: user → assistant with tool call → tool result (get_active_document) → final assistant
            manager.AddUserMessage("what is in the active file?");
            manager.AddAssistantMessage(null, new List<ToolCallRecord>
            {
                new ToolCallRecord { Index = 0, CallId = "c1", FunctionName = "get_active_document", ArgumentsJson = "{}" }
            });
            manager.AddToolExecutionResultMessages(new[]
            {
                new ChatMessage("tool",
                    "{\"file_path\":\"src/Program.cs\",\"content\":\"using System;\\nclass Program {}\",\"success\":true}",
                    "c1")
            });
            manager.AddAssistantMessage("Here is the active document content.");

            await manager.ConsolidateLastExchangeAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));
            Assert.That(history[0].Role, Is.EqualTo("user"));
            Assert.That(history[1].Role, Is.EqualTo("assistant"));
            Assert.That(history[1].Content, Is.EqualTo("Here is the active document content."));

            var userContent = history[0].Content as string;
            Assert.That(userContent, Does.Contain("what is in the active file?"));
            Assert.That(userContent, Does.Contain("## Tool Results"));
            Assert.That(userContent, Does.Contain("Active Document"));
            Assert.That(userContent, Does.Contain("src/Program.cs"));
            Assert.That(userContent, Does.Contain("```csharp"));
            Assert.That(userContent, Does.Contain("using System;"));
        }

        [Test]
        public async Task ConsolidateLastExchange_SearchResults_Skipped()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy(), new ToolResultMarkdownFormatter());

            // Simulate: user → assistant with tool call → tool result (search_file_content) → final assistant
            manager.AddUserMessage("find references");
            manager.AddAssistantMessage(null, new List<ToolCallRecord>
            {
                new ToolCallRecord { Index = 0, CallId = "c1", FunctionName = "search_file_content", ArgumentsJson = "{\"text\":\"Program\"}" }
            });
            manager.AddToolExecutionResultMessages(new[]
            {
                new ChatMessage("tool",
                    "{\"results\":[{\"file_path\":\"src/Program.cs\",\"matches\":[{\"line\":1,\"text\":\"class Program\"}],\"match_count\":1}],\"total_matches\":1,\"total_files\":1,\"success\":true}",
                    "c1")
            });
            manager.AddAssistantMessage("Found 1 match.");

            await manager.ConsolidateLastExchangeAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));
            var userContent = history[0].Content as string;

            // search_file_content is NOT an allowed tool — should be skipped entirely
            Assert.That(userContent, Does.Not.Contain("Program.cs"));
            Assert.That(userContent, Does.Not.Contain("class Program"));
            Assert.That(userContent, Does.Not.Contain("## Tool Results"));
            Assert.That(userContent, Is.EqualTo("find references"));
        }

        // ================ Gemini extra_content (thought_signature echo-back) ================

        private static ChatHistoryManager CreateManager()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            mockSettings.Setup(s => s.Current).Returns(new AppSettings());
            return new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());
        }

        private static JToken Sig(string name) => JToken.Parse("{\"google\":{\"thought_signature\":\"" + name + "\"}}");

        [Test]
        public void AddAssistantMessage_WithExtraContentJson_SetsToolCallExtraContent()
        {
            var manager = CreateManager();

            var toolCalls = new List<ToolCallRecord>
            {
                new ToolCallRecord { CallId = "c1", FunctionName = "check_flight", ArgumentsJson = "{\"flight\":\"AA100\"}", ExtraContentJson = "{\"google\":{\"thought_signature\":\"sigA\"}}" }
            };

            manager.AddAssistantMessage("using tool", toolCalls);

            var history = manager.GetHistoryCopy();
            var stored = history[0].ToolCalls;

            Assert.That(stored, Is.Not.Null);
            Assert.That(stored.Count, Is.EqualTo(1));
            Assert.That(stored[0].ExtraContentJson, Is.Not.Null);
            Assert.That(JToken.DeepEquals(JToken.Parse(stored[0].ExtraContentJson), Sig("sigA")), Is.True);
        }

        [Test]
        public void NextAssistantReasoning_GoesToTheNextCommittedMessageOnly()
        {
            var manager = CreateManager();

            manager.SetNextAssistantMetadata("think A", null);
            manager.AddAssistantMessage("answer A", null);
            manager.AddAssistantMessage("answer B", null);

            var history = manager.GetHistoryCopy();
            Assert.That(history[0].ReasoningContent, Is.EqualTo("think A"));
            Assert.That(history[1].ReasoningContent, Is.Null);
        }

        [Test]
        public void NextAssistantReasoning_ReachesPendingToolCallMessageOnFlush()
        {
            var manager = CreateManager();
            var toolCalls = new List<ToolCallRecord> { new ToolCallRecord { CallId = "c1", FunctionName = "f", ArgumentsJson = "{}" } };

            manager.SetNextAssistantMetadata("think tools", null);
            manager.SetPendingAssistant(null, toolCalls);
            manager.AddToolExecutionResultMessages(new[] { new ChatMessage("tool", "result", "c1") });

            var assistant = manager.GetHistoryCopy().Single(m => m.Role == "assistant");
            Assert.That(assistant.ReasoningContent, Is.EqualTo("think tools"));
        }

        [Test]
        public void NextAssistantReasoning_DiscardPendingDropsIt()
        {
            var manager = CreateManager();

            manager.SetNextAssistantMetadata("stale", null);
            manager.DiscardPendingAssistant();
            manager.AddAssistantMessage("answer", null);

            Assert.That(manager.GetHistoryCopy()[0].ReasoningContent, Is.Null);
        }

        [Test]
        public void AddAssistantMessage_WithoutExtraContent_ExtraContentNull()
        {
            var manager = CreateManager();

            var toolCalls = new List<ToolCallRecord>
            {
                new ToolCallRecord { CallId = "c1", FunctionName = "check_flight", ArgumentsJson = "{}" }
            };

            manager.AddAssistantMessage("using tool", toolCalls);

            var stored = manager.GetHistoryCopy()[0].ToolCalls;
            Assert.That(stored[0].ExtraContentJson, Is.Null);
        }

        [Test]
        public void AddAssistantMessage_BrokenExtraContentJson_FallsBackToNullWithoutThrowing()
        {
            var manager = CreateManager();

            var toolCalls = new List<ToolCallRecord>
            {
                new ToolCallRecord { CallId = "c1", FunctionName = "check_flight", ArgumentsJson = "{}", ExtraContentJson = "{not valid json" }
            };

            Assert.DoesNotThrow(() => manager.AddAssistantMessage("using tool", toolCalls));

            // Kept verbatim; dropped only at the wire boundary.
            var stored = manager.GetHistoryCopy()[0].ToolCalls;
            Assert.That(stored[0].ExtraContentJson, Is.EqualTo("{not valid json"));
        }

        [Test]
        public void SetPendingAssistant_FlushOnToolResults_ExtraContentFlowsToHistory()
        {
            var manager = CreateManager();

            var toolCalls = new List<ToolCallRecord>
            {
                new ToolCallRecord { CallId = "c1", FunctionName = "check_flight", ArgumentsJson = "{\"flight\":\"AA100\"}", ExtraContentJson = "{\"google\":{\"thought_signature\":\"sigA\"}}" }
            };

            manager.SetPendingAssistant(null, toolCalls);
            manager.AddToolExecutionResultMessages(new[]
            {
                new ChatMessage("tool", "{\"status\":\"delayed\"}", "c1")
            });

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));
            Assert.That(history[0].Role, Is.EqualTo("assistant"));

            var stored = history[0].ToolCalls;
            Assert.That(stored[0].ExtraContentJson, Is.Not.Null);
            Assert.That(JToken.DeepEquals(JToken.Parse(stored[0].ExtraContentJson), Sig("sigA")), Is.True);
        }

        [Test]
        public async Task MoveLastExchangeToNewSession_ExtraContentSurvives_ByReference()
        {
            var manager = CreateManager();
            manager.AddUserMessage("check flight");
            manager.AddAssistantMessage("using tool", new List<ToolCallRecord>
            {
                new ToolCallRecord { CallId = "c1", FunctionName = "check_flight", ArgumentsJson = "{\"flight\":\"AA100\"}", ExtraContentJson = "{\"google\":{\"thought_signature\":\"sigA\"}}" }
            });

            var before = manager.GetHistoryCopy()[1].ToolCalls;

            await manager.MoveLastExchangeToNewSessionAsync();

            var after = manager.GetHistoryCopy();
            Assert.That(after.Count, Is.EqualTo(2));
            var stored = after[1].ToolCalls;

            // Same message object moved by reference => same ChatToolCall instance with its raw payload.
            Assert.That(stored[0], Is.SameAs(before[0]));
            Assert.That(JToken.DeepEquals(JToken.Parse(stored[0].ExtraContentJson), Sig("sigA")), Is.True);
        }

        [Test]
        public async Task ConsolidateLastExchange_OrphanedToolCallAssistant_StartsNewSession()
        {
            // Interrupted chain (6.11): user → assistant(tool_calls) with no text and no tool results.
            // There is no completed step (assistant reply with text) => nothing is carried over, empty new session.
            var manager = CreateManager();
            manager.AddUserMessage("check flight");
            manager.AddAssistantMessage(null, new List<ToolCallRecord>
            {
                new ToolCallRecord { CallId = "c1", FunctionName = "check_flight", ArgumentsJson = "{\"flight\":\"AA100\"}", ExtraContentJson = "{\"google\":{\"thought_signature\":\"sigA\"}}" }
            });

            await manager.ConsolidateLastExchangeAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(0));
        }

        [Test]
        public async Task ConsolidateLastExchange_FinalTextAnswer_KeepsExtraContent()
        {
            // Valid step: the final assistant has text and carries a tool call with extra content.
            // The final assistant is kept by reference => its ExtraContent survives.
            var manager = CreateManager();
            manager.AddUserMessage("check flight");
            manager.AddAssistantMessage("Done.", new List<ToolCallRecord>
            {
                new ToolCallRecord { CallId = "c1", FunctionName = "check_flight", ArgumentsJson = "{\"flight\":\"AA100\"}", ExtraContentJson = "{\"google\":{\"thought_signature\":\"sigB\"}}" }
            });

            await manager.ConsolidateLastExchangeAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));
            var stored = history[1].ToolCalls;
            Assert.That(stored, Is.Not.Null);
            Assert.That(JToken.DeepEquals(JToken.Parse(stored[0].ExtraContentJson), Sig("sigB")), Is.True);
        }

        // ================ Last completed step selection (assistant with text) ================

        private static Mock<IChatPersistenceService> CreatePersistenceMock()
        {
            var mock = new Mock<IChatPersistenceService>();
            mock.Setup(p => p.MarkNewSessionAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            mock.Setup(p => p.SaveMessagesAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            mock.Setup(p => p.SaveLastMessageAsync(It.IsAny<ChatMessage>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
            return mock;
        }

        private static ChatHistoryManager CreateManager(Mock<IChatPersistenceService> persistence, IToolResultMarkdownFormatter formatter = null)
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            mockSettings.Setup(s => s.Current).Returns(new AppSettings());
            return new ChatHistoryManager(mockSettings.Object, persistence.Object, new ProviderPolicy(), formatter);
        }

        private static List<ToolCallRecord> ToolCalls(params (string CallId, string Name)[] calls)
        {
            var list = new List<ToolCallRecord>();
            foreach (var (CallId, Name) in calls)
            {
                list.Add(new ToolCallRecord { CallId = CallId, FunctionName = Name, ArgumentsJson = "{}" });
            }
            return list;
        }

        [Test]
        public void DiscardPendingAssistant_PendingCallIsNotResurrectedByTheNextToolRound()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("q1");
            manager.SetPendingAssistant(null, ToolCalls(("c1", "read_file_lines")));

            manager.DiscardPendingAssistant();

            manager.AddToolExecutionResultMessages(new[] { new ChatMessage("tool", "{\"ok\":true}", "c1") });

            var roles = manager.GetHistoryCopy().Select(m => m.Role).ToList();

            Assert.That(roles, Is.EqualTo(new[] { "user", "tool" }),
                "The discarded call must not be committed by the next tool round.");
        }

        [Test]
        public void DiscardPendingAssistant_LeavesCommittedHistoryUntouched()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("q1");
            manager.AddAssistantMessage("a1");
            manager.AddUserMessage("q2");
            manager.AddAssistantMessage(null, ToolCalls(("c1", "read_file_lines")));
            manager.AddToolExecutionResultMessages(new[] { new ChatMessage("tool", "{\"ok\":true}", "c1") });

            var before = manager.GetHistoryCopy().Select(m => m.Role + "|" + m.Content).ToList();

            manager.SetPendingAssistant(null, ToolCalls(("c2", "read_file_lines")));
            manager.DiscardPendingAssistant();

            var after = manager.GetHistoryCopy().Select(m => m.Role + "|" + m.Content).ToList();

            Assert.That(after, Is.EqualTo(before),
                "Discarding a pending call must not modify the committed history.");
        }

        [Test]
        public void DiscardPendingAssistant_WithoutPendingState_IsIdempotentNoOp()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("q1");

            Assert.DoesNotThrow(() => manager.DiscardPendingAssistant());
            Assert.DoesNotThrow(() => manager.DiscardPendingAssistant());

            manager.AddToolExecutionResultMessages(new[] { new ChatMessage("tool", "{\"ok\":true}", "c1") });

            Assert.That(manager.GetHistoryCopy().Select(m => m.Role), Is.EqualTo(new[] { "user", "tool" }));
        }

        [Test]
        public void EnsureHistoryNormalized_AssistantClosureBeforeUserNudge_KeepsTheUserMessage()
        {
            // The loop-recovery shape: tool result -> assistant(closure) -> user(nudge).
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            mockSettings.Setup(s => s.Current).Returns(new AppSettings { Provider = "llamacpp" });
            mockSettings.Setup(s => s.AssistantPlaceholder).Returns("INTERRUPTED");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("q1");
            manager.AddAssistantMessage(null, ToolCalls(("c1", "read_file_lines")));
            manager.AddToolExecutionResultMessages(new[] { new ChatMessage("tool", "{\"ok\":true}", "c1") });
            manager.AddAssistantMessage("INTERRUPTED", null);

            // Production sequence of a loop-recovery round: normalize, then the round's prompt is added
            // (see StreamingRoundService: EnsureHistoryNormalized -> AddUserMessage(Prompt) -> Build).
            manager.EnsureHistoryNormalized();
            manager.AddUserMessage("RECOVERY MODE: DATA VALIDATION");

            var messages = manager.BuildUserMessagesWithHistory();

            Assert.That(
                messages.Select(m => m.Role),
                Is.EqualTo(new[] { "system", "user", "assistant", "tool", "assistant", "user" }),
                "The collected work must stay in context and the nudge must reach the model.");
            Assert.That(messages.Last().Content, Does.Contain("RECOVERY MODE"));
        }

        [Test]
        public void EnsureHistoryNormalized_UserMessagePreAddedToHistory_IsNotSentToTheModel()
        {
            // Guards the delivery mechanism: a user message appended directly to history is the TRAILING message,
            // so normalization skips it and nothing re-adds it. This is why SubAgentsService delivers the nudge
            // as the next round's prompt instead of calling AddUserMessage itself.
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            mockSettings.Setup(s => s.Current).Returns(new AppSettings { Provider = "llamacpp" });
            mockSettings.Setup(s => s.AssistantPlaceholder).Returns("INTERRUPTED");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("q1");
            manager.AddAssistantMessage(null, ToolCalls(("c1", "read_file_lines")));
            manager.AddToolExecutionResultMessages(new[] { new ChatMessage("tool", "{\"ok\":true}", "c1") });
            manager.AddAssistantMessage("INTERRUPTED", null);
            manager.AddUserMessage("RECOVERY MODE: DATA VALIDATION");

            manager.EnsureHistoryNormalized();
            var messages = manager.BuildUserMessagesWithHistory();

            Assert.That(
                messages.Select(m => m.Role),
                Is.EqualTo(new[] { "system", "user", "assistant", "tool", "assistant" }),
                "A pre-added trailing user message is dropped by normalization and never reaches the model.");
            Assert.That(messages.Any(m => m.Content != null && m.Content.ToString().Contains("RECOVERY MODE")), Is.False);
        }

        [Test]
        public async Task ConsolidateLastExchange_LastAssistantHasNoText_FallsBackToPreviousStep()
        {
            var persistence = CreatePersistenceMock();
            var manager = CreateManager(persistence);

            // q2's cycle ends with an assistant that has no text (only tool calls) and no tool results.
            manager.AddUserMessage("q1");
            manager.AddAssistantMessage("a1");
            manager.AddUserMessage("q2");
            manager.AddAssistantMessage(null, ToolCalls(("c1", "read_file_lines")));
            manager.AddToolExecutionResultMessages(new[] { new ChatMessage("tool", "{\"ok\":true}", "c1") });

            await manager.ConsolidateLastExchangeAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));
            Assert.That(history[0].Content, Is.EqualTo("q1"));
            Assert.That(history[1].Content, Is.EqualTo("a1"));
        }

        [Test]
        public async Task ConsolidateLastExchange_FallsBackOverUnfinishedMultiRoundCycle()
        {
            var persistence = CreatePersistenceMock();
            var manager = CreateManager(persistence);

            // The unfinished cycle spans several assistant/tool rounds without a text answer.
            manager.AddUserMessage("q1");
            manager.AddAssistantMessage("a1");
            manager.AddUserMessage("q2");
            manager.AddAssistantMessage(null, ToolCalls(("c1", "read_file_lines")));
            manager.AddToolExecutionResultMessages(new[] { new ChatMessage("tool", "{\"ok\":true}", "c1") });
            manager.AddAssistantMessage(null, ToolCalls(("c2", "read_file_lines")));
            manager.AddToolExecutionResultMessages(new[] { new ChatMessage("tool", "{\"ok\":true}", "c2") });

            await manager.ConsolidateLastExchangeAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));
            Assert.That(history[0].Content, Is.EqualTo("q1"));
            Assert.That(history[1].Content, Is.EqualTo("a1"));
        }

        [Test]
        public async Task ConsolidateLastExchange_TrailingUserWithoutAnswer_FallsBack()
        {
            var persistence = CreatePersistenceMock();
            var manager = CreateManager(persistence);

            // q2 is an interrupted prompt: no assistant reply at all.
            manager.AddUserMessage("q1");
            manager.AddAssistantMessage("a1");
            manager.AddUserMessage("q2");

            await manager.ConsolidateLastExchangeAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));
            Assert.That(history[0].Content, Is.EqualTo("q1"));
            Assert.That(history[1].Content, Is.EqualTo("a1"));
        }

        [Test]
        public async Task ConsolidateLastExchange_NoTextAnswerAnywhere_StartsNewSession()
        {
            var persistence = CreatePersistenceMock();
            var manager = CreateManager(persistence);

            // The only assistant has tool calls but no text — no completed step exists.
            manager.AddUserMessage("q1");
            manager.AddAssistantMessage(null, ToolCalls(("c1", "read_file_lines")));
            manager.AddToolExecutionResultMessages(new[] { new ChatMessage("tool", "{\"ok\":true}", "c1") });

            persistence.Invocations.Clear();

            await manager.ConsolidateLastExchangeAsync();

            Assert.That(manager.GetHistoryCopy().Count, Is.EqualTo(0));
            // Marker-only atomic write: nothing is carried over, but the new session still starts.
            persistence.Verify(
                p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
                Times.Once);
            persistence.Verify(
                p => p.MarkNewSessionAsync(It.IsAny<CancellationToken>()),
                Times.Never);
            persistence.Verify(
                p => p.SaveMessagesAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Test]
        public async Task MoveLastExchangeToNewSession_UnfinishedCycleAfterEnd_NotCarried()
        {
            var persistence = CreatePersistenceMock();
            List<ChatMessage> saved = null;
            persistence
                .Setup(p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Callback<IReadOnlyList<ChatMessage>, bool, CancellationToken>((messages, _, __) => saved = new List<ChatMessage>(messages))
                .ReturnsAsync(true);

            var manager = CreateManager(persistence);

            manager.AddUserMessage("q1");
            manager.AddAssistantMessage("a1");
            manager.AddUserMessage("q2");
            manager.AddAssistantMessage(null, ToolCalls(("c1", "read_file_lines")));
            manager.AddToolExecutionResultMessages(new[] { new ChatMessage("tool", "{\"ok\":true}", "c1") });

            await manager.MoveLastExchangeToNewSessionAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));
            Assert.That(history[0].Content, Is.EqualTo("q1"));
            Assert.That(history[1].Content, Is.EqualTo("a1"));

            Assert.That(saved, Is.Not.Null);
            Assert.That(saved.Count, Is.EqualTo(2));
            Assert.That(saved[0].Content, Is.EqualTo("q1"));
            Assert.That(saved[1].Content, Is.EqualTo("a1"));
        }

        [Test]
        public async Task ConsolidateLastExchange_LimitedInfoCarried_OnlyUserAndFinalAssistant()
        {
            var persistence = CreatePersistenceMock();
            var manager = CreateManager(persistence, new ToolResultMarkdownFormatter());

            manager.AddUserMessage("read file");
            manager.AddAssistantMessage(null, ToolCalls(("c1", "read_file_lines")));
            manager.AddToolExecutionResultMessages(new[]
            {
                new ChatMessage("tool",
                    "{\"file_path\":\"src/Program.cs\",\"content\":\"using System;\",\"success\":true}", "c1")
            });
            manager.AddAssistantMessage("Here is the file content.");

            await manager.ConsolidateLastExchangeAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));
            Assert.That(history[0].Role, Is.EqualTo("user"));
            Assert.That(history[1].Role, Is.EqualTo("assistant"));
            Assert.That(history[1].Content, Is.EqualTo("Here is the file content."));

            var userContent = history[0].Content as string;
            Assert.That(userContent, Does.Contain("read file"));
            Assert.That(userContent, Does.Contain("## Tool Results"));
            Assert.That(userContent, Does.Contain("src/Program.cs"));
        }

        [Test]
        public async Task ConsolidateLastExchange_CodeExplorerSubagent_NotCarried()
        {
            var persistence = CreatePersistenceMock();
            var manager = CreateManager(persistence, new ToolResultMarkdownFormatter());

            const string SubagentMarkdown = "File: src/Program.cs, lines 1-2\nusing System;";

            manager.AddUserMessage("read the file");
            manager.AddAssistantMessage(null, ToolCalls(("c1", "code_explorer_subagent")));
            manager.AddToolExecutionResultMessages(new[]
            {
                new ChatMessage("tool", SubagentMarkdown, "c1")
            });
            manager.AddAssistantMessage("The file starts with using System.");

            await manager.ConsolidateLastExchangeAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));
            Assert.That(history[0].Role, Is.EqualTo("user"));
            Assert.That(history[1].Role, Is.EqualTo("assistant"));
            Assert.That(history[1].Content, Is.EqualTo("The file starts with using System."));

            // Explorer output is a summary with code excerpts; the subagent runs locally and can be asked again.
            Assert.That(history[0].Content, Is.EqualTo("read the file"),
                "The code explorer subagent output must not be carried into the consolidated prompt.");
        }

        [Test]
        public async Task ConsolidateLastExchange_OtherSubagent_NotCarried()
        {
            var persistence = CreatePersistenceMock();
            var manager = CreateManager(persistence, new ToolResultMarkdownFormatter());

            manager.AddUserMessage("build the solution");
            manager.AddAssistantMessage(null, ToolCalls(("c1", "build_subagent")));
            manager.AddToolExecutionResultMessages(new[]
            {
                new ChatMessage("tool", "Build succeeded. 0 errors.", "c1")
            });
            manager.AddAssistantMessage("The build succeeded.");

            await manager.ConsolidateLastExchangeAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));
            Assert.That(history[1].Content, Is.EqualTo("The build succeeded."));

            var userContent = history[0].Content as string;
            Assert.That(userContent, Is.EqualTo("build the solution"));
            Assert.That(userContent, Does.Not.Contain("Tool Results"),
                "Only the code explorer subagent output is carried over, other subagents are not.");
        }

        [Test]
        public async Task ConsolidateLastExchange_CodeExplorerSubagentEmpty_NotCarried()
        {
            var persistence = CreatePersistenceMock();
            var manager = CreateManager(persistence, new ToolResultMarkdownFormatter());

            manager.AddUserMessage("read the file");
            manager.AddAssistantMessage(null, ToolCalls(("c1", "code_explorer_subagent")));
            manager.AddToolExecutionResultMessages(new[]
            {
                new ChatMessage("tool", string.Empty, "c1")
            });
            manager.AddAssistantMessage("Nothing was read.");

            await manager.ConsolidateLastExchangeAsync();

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));
            Assert.That(history[1].Content, Is.EqualTo("Nothing was read."));
            Assert.That(history[0].Content as string, Is.EqualTo("read the file"),
                "An empty subagent result must not add a Tool Results block.");
        }

        [Test]
        public async Task MoveLastExchangeToNewSession_DoubleInvocation_IsIdempotent()
        {
            var persistence = CreatePersistenceMock();
            var manager = CreateManager(persistence);

            manager.AddUserMessage("q1");
            manager.AddAssistantMessage("a1");

            await manager.MoveLastExchangeToNewSessionAsync();
            var first = manager.GetHistoryCopy();

            await manager.MoveLastExchangeToNewSessionAsync();
            var second = manager.GetHistoryCopy();

            Assert.That(first.Count, Is.EqualTo(2));
            Assert.That(second.Count, Is.EqualTo(2));
            Assert.That(second[0].Content, Is.EqualTo("q1"));
            Assert.That(second[1].Content, Is.EqualTo("a1"));
            persistence.Verify(
                p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
                Times.Exactly(2));
        }

        [Test]
        public async Task MoveLastExchangeToNewSession_PersistsFragmentExactlyOnce()
        {
            var persistence = CreatePersistenceMock();
            List<ChatMessage> saved = null;
            persistence
                .Setup(p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .Callback<IReadOnlyList<ChatMessage>, bool, CancellationToken>((messages, _, __) => saved = new List<ChatMessage>(messages))
                .ReturnsAsync(true);

            var manager = CreateManager(persistence);

            manager.AddUserMessage("do something");
            manager.AddAssistantMessage(null, ToolCalls(("c1", "read_file_lines")));
            manager.AddToolExecutionResultMessages(new[] { new ChatMessage("tool", "{\"ok\":true}", "c1") });
            manager.AddAssistantMessage("done");

            persistence.Invocations.Clear();

            await manager.MoveLastExchangeToNewSessionAsync();

            persistence.Verify(
                p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
                Times.Once);
            persistence.Verify(
                p => p.MarkNewSessionAsync(It.IsAny<CancellationToken>()),
                Times.Never);
            Assert.That(saved, Is.Not.Null);
            Assert.That(saved.Count, Is.EqualTo(4));
            Assert.That(saved[0].Content, Is.EqualTo("do something"));
            Assert.That(saved[3].Content, Is.EqualTo("done"));
        }

        // ---------- ModelId ----------

        [Test]
        public void AddAssistantMessage_WithModelId_RecordsItInHistoryAndPersistence()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var mockPersistence = new Mock<IChatPersistenceService>();
            var manager = new ChatHistoryManager(mockSettings.Object, mockPersistence.Object, new ProviderPolicy());

            manager.AddAssistantMessage("answer", null, "qwen-7b");

            Assert.That(manager.GetHistoryCopy()[0].ModelId, Is.EqualTo("qwen-7b"));

            mockPersistence.Verify(
                p => p.SaveLastMessageAsync(It.Is<ChatMessage>(m => m.ModelId == "qwen-7b"), It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Test]
        public void AddAssistantMessage_WithoutModelId_LeavesModelIdNull()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddAssistantMessage("answer", new List<ToolCallRecord>());

            Assert.That(manager.GetHistoryCopy()[0].ModelId, Is.Null);
        }

        [Test]
        public void SetPendingAssistant_WithModelId_FlushKeepsModelId()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());

            manager.AddUserMessage("find files");
            manager.SetPendingAssistant("using tool", new List<ToolCallRecord>
            {
                new ToolCallRecord { CallId = "c1", FunctionName = "find", ArgumentsJson = "{}" }
            }, "qwen-7b");

            manager.AddToolExecutionResultMessages(new[] { new ChatMessage("tool", "result1", "c1") });

            var assistant = manager.GetHistoryCopy().First(m => m.Role == "assistant");
            Assert.That(assistant.ModelId, Is.EqualTo("qwen-7b"));
        }

        // ---------- Truncate last exchange (regenerate / edit) ----------

        private static (ChatHistoryManager Manager, Mock<IChatPersistenceService> Persistence) CreateManagerWithPersistence()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");

            var mockPersistence = new Mock<IChatPersistenceService>();
            mockPersistence
                .Setup(p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);

            return (new ChatHistoryManager(mockSettings.Object, mockPersistence.Object, new ProviderPolicy()), mockPersistence);
        }

        private static void SeedExchangeWithToolRound(ChatHistoryManager manager)
        {
            manager.AddUserMessage("first");
            manager.AddAssistantMessage("first answer", null);

            manager.AddUserMessage("second");
            manager.SetPendingAssistant("using tool", new List<ToolCallRecord>
            {
                new ToolCallRecord { CallId = "c1", FunctionName = "find", ArgumentsJson = "{}" }
            });
            manager.AddToolExecutionResultMessages(new[] { new ChatMessage("tool", "result1", "c1") });
            manager.AddAssistantMessage("second answer", null);
        }

        [Test]
        public async Task TruncateLastExchange_KeepUser_RemovesEverythingAfterLastUser()
        {
            var (manager, _) = CreateManagerWithPersistence();
            SeedExchangeWithToolRound(manager);

            var outcome = await manager.TruncateLastExchangeAsync(true).ConfigureAwait(false);

            Assert.That(outcome.Outcome, Is.EqualTo(TruncateLastExchangeOutcome.Replaced));

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(3), "Everything after the last prompt must go, including tool rounds");
            Assert.That(history[2].Role, Is.EqualTo("user"));
            Assert.That(history[2].Content, Is.EqualTo("second"));
        }

        [Test]
        public async Task TruncateLastExchange_DropUser_RemovesPromptToo()
        {
            var (manager, _) = CreateManagerWithPersistence();
            SeedExchangeWithToolRound(manager);

            var outcome = await manager.TruncateLastExchangeAsync(false).ConfigureAwait(false);

            Assert.That(outcome.Outcome, Is.EqualTo(TruncateLastExchangeOutcome.Replaced));

            var history = manager.GetHistoryCopy();
            Assert.That(history.Count, Is.EqualTo(2));
            Assert.That(history[0].Content, Is.EqualTo("first"));
            Assert.That(history[1].Content, Is.EqualTo("first answer"));
        }

        [Test]
        public async Task TruncateLastExchange_ReturnsNothingToReplace_WhenHistoryHasNoUserMessage()
        {
            var (manager, persistence) = CreateManagerWithPersistence();
            manager.AddAssistantMessage("orphan answer", null);
            persistence.Invocations.Clear();

            var outcome = await manager.TruncateLastExchangeAsync(true).ConfigureAwait(false);

            Assert.That(outcome.Outcome, Is.EqualTo(TruncateLastExchangeOutcome.NothingToReplace));
            persistence.Verify(
                p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [TestCase("Provide a brief summary of our previous session to continue.")]
        [TestCase("Summary of the earlier part of this session:")]
        [TestCase("[1 image attached - not available in this session]")]
        [TestCase("[3 images attached - not available in this session]")]
        [TestCase("look at this\n\n[2 images attached - not available in this session]")]
        public async Task TruncateLastExchange_ReturnsNothingToReplace_ForServiceMessages(string serviceText)
        {
            var (manager, _) = CreateManagerWithPersistence();
            manager.AddAssistantMessage("earlier answer", null);
            manager.AddUserMessage(serviceText);

            var outcome = await manager.TruncateLastExchangeAsync(true).ConfigureAwait(false);

            Assert.That(outcome.Outcome, Is.EqualTo(TruncateLastExchangeOutcome.NothingToReplace));
            Assert.That(manager.GetHistoryCopy().Count, Is.EqualTo(2), "A service message must not be dropped");
        }

        [Test]
        public async Task TruncateLastExchange_DropsPendingAssistantOfTheReplacedRound()
        {
            var (manager, _) = CreateManagerWithPersistence();
            manager.AddUserMessage("first");
            manager.SetPendingAssistant("using tool", new List<ToolCallRecord>
            {
                new ToolCallRecord { CallId = "c1", FunctionName = "find", ArgumentsJson = "{}" }
            });

            await manager.TruncateLastExchangeAsync(true).ConfigureAwait(false);
            manager.AddToolExecutionResultMessages(new[] { new ChatMessage("tool", "result1", "c1") });

            Assert.That(manager.GetHistoryCopy().Any(m => m.Role == "assistant"), Is.False,
                "The tool call of the replaced round must not be committed after the truncation");
        }

        [Test]
        public async Task TruncateLastExchange_StartsNewSession()
        {
            var (manager, persistence) = CreateManagerWithPersistence();
            manager.AddUserMessage("first");
            manager.AddAssistantMessage("first answer", null);
            persistence.Invocations.Clear();

            await manager.TruncateLastExchangeAsync(true).ConfigureAwait(false);

            persistence.Verify(
                p => p.StartSessionWithMessagesAsync(
                    It.Is<IReadOnlyList<ChatMessage>>(m => m.Count == 1 && m[0].Role == "user"),
                    true,
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }

        // ---------- The replacement must not depend on the chat log ----------

        [Test]
        public async Task TruncateLastExchange_ReplacesEvenWhenTheLogWriteFails()
        {
            var (manager, persistence) = CreateManagerWithPersistence();
            manager.AddUserMessage("first");
            manager.AddAssistantMessage("first answer", null);
            manager.AddUserMessage("second");
            manager.AddAssistantMessage("second answer", null);

            // Logging is disabled (or the write failed): the log writer reports it, nothing else cares.
            persistence
                .Setup(p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(false);

            var outcome = await manager.TruncateLastExchangeAsync(false).ConfigureAwait(false);

            Assert.That(outcome.Outcome, Is.EqualTo(TruncateLastExchangeOutcome.Replaced),
                "A missing log entry must not turn the replacement into a refusal");
            Assert.That(manager.GetHistoryCopy().Count, Is.EqualTo(2));
        }

        // ---------- The last prompt must be the one the chat is showing ----------

        [Test]
        public async Task TruncateLastExchange_Replaces_WhenExpectedPromptMatches()
        {
            var (manager, _) = CreateManagerWithPersistence();
            manager.AddUserMessage("first");
            manager.AddAssistantMessage("first answer", null);

            var outcome = await manager.TruncateLastExchangeAsync(true, "first").ConfigureAwait(false);

            Assert.That(outcome.Outcome, Is.EqualTo(TruncateLastExchangeOutcome.Replaced));
        }

        [Test]
        public async Task TruncateLastExchange_Replaces_WhenDocumentIsPrependedToThePrompt()
        {
            var (manager, _) = CreateManagerWithPersistence();
            manager.AddUserMessage("fix it", "```cs\nclass A { }\n```");
            manager.AddAssistantMessage("done", null);

            var outcome = await manager.TruncateLastExchangeAsync(true, "fix it").ConfigureAwait(false);

            Assert.That(outcome.Outcome, Is.EqualTo(TruncateLastExchangeOutcome.Replaced));
            Assert.That(manager.GetHistoryCopy().Count, Is.EqualTo(1));
        }

        [Test]
        public async Task TruncateLastExchange_ReturnsOutOfSync_WhenPromptWasNeverWritten()
        {
            var (manager, persistence) = CreateManagerWithPersistence();
            manager.AddUserMessage("previous prompt");
            manager.AddAssistantMessage("previous answer", null);
            persistence.Invocations.Clear();

            // The UI shows a prompt that never reached the history (session never started).
            var outcome = await manager.TruncateLastExchangeAsync(false, "prompt that was never committed").ConfigureAwait(false);

            Assert.That(outcome.Outcome, Is.EqualTo(TruncateLastExchangeOutcome.OutOfSync));
            Assert.That(manager.GetHistoryCopy().Count, Is.EqualTo(2), "Nothing may be dropped when the prompt does not match");
            persistence.Verify(
                p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [TestCase("ok", "that's ok")]
        [TestCase("prompt", "another prompt")]
        public async Task TruncateLastExchange_ReturnsOutOfSync_ForAFalseSuffix(string expected, string stored)
        {
            var (manager, _) = CreateManagerWithPersistence();
            manager.AddUserMessage(stored);
            manager.AddAssistantMessage("answer", null);

            var outcome = await manager.TruncateLastExchangeAsync(true, expected).ConfigureAwait(false);

            Assert.That(outcome.Outcome, Is.EqualTo(TruncateLastExchangeOutcome.OutOfSync),
                "A stored prompt that merely ends with the expected one is a different prompt");
        }

        [Test]
        public async Task TruncateLastExchange_ReturnsOutOfSync_WhenExpectedPromptIsEmptyButTheStoredOneHasText()
        {
            var (manager, _) = CreateManagerWithPersistence();
            manager.AddUserMessage("some prompt");
            manager.AddAssistantMessage("answer", null);

            var outcome = await manager.TruncateLastExchangeAsync(true, string.Empty).ConfigureAwait(false);

            Assert.That(outcome.Outcome, Is.EqualTo(TruncateLastExchangeOutcome.OutOfSync));
        }

        [Test]
        public async Task TruncateLastExchange_Replaces_WhenExpectedPromptIsEmptyAndTheMessageIsImagesOnly()
        {
            var (manager, _) = CreateManagerWithPersistence();
            manager.AddUserMessage(string.Empty, null, new List<string> { "data:image/png;base64,AAA" });
            manager.AddAssistantMessage("answer", null);

            var outcome = await manager.TruncateLastExchangeAsync(true, string.Empty).ConfigureAwait(false);

            Assert.That(outcome.Outcome, Is.EqualTo(TruncateLastExchangeOutcome.Replaced));
        }

        [Test]
        public void ReplaceHistoryInMemory_ReplacesHistory_WhenSizeMatches_WithoutTouchingDisk()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var sessionId = System.Guid.Parse("dddddddd-dddd-dddd-dddd-dddddddddddd");
            var mockPersistence = new Mock<IChatPersistenceService>();
            mockPersistence.SetupGet(p => p.CurrentSessionId).Returns(sessionId);
            var manager = new ChatHistoryManager(mockSettings.Object, mockPersistence.Object, new ProviderPolicy());
            manager.AddUserMessage("first");
            manager.AddUserMessage("second");

            bool replaced = manager.ReplaceHistoryInMemory(new List<ChatMessage>
            {
                new ChatMessage("user", "summary"),
                new ChatMessage("assistant", "compacted")
            }, expectedSize: 2);

            Assert.That(replaced, Is.True);
            Assert.That(manager.GetHistoryCopy().Select(m => m.Content), Is.EqualTo(new[] { "summary", "compacted" }));
            Assert.That(manager.CurrentSessionId, Is.EqualTo(sessionId), "the live session must not change");
            mockPersistence.Verify(
                p => p.StartSessionWithMessagesAsync(It.IsAny<IReadOnlyList<ChatMessage>>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()),
                Times.Never);
            mockPersistence.Verify(
                p => p.SaveMessagesAsync(It.IsAny<IEnumerable<ChatMessage>>(), It.IsAny<CancellationToken>()),
                Times.Never);
            mockPersistence.Verify(
                p => p.SaveLastMessageAsync(It.IsAny<ChatMessage>(), It.IsAny<CancellationToken>()),
                Times.Exactly(2),
                "only the two AddUserMessage calls wrote to disk");
        }

        [Test]
        public void ReplaceHistoryInMemory_ReturnsFalseAndKeepsHistory_WhenSizeChanged()
        {
            var mockSettings = new Mock<ISettingsManager>();
            mockSettings.Setup(s => s.SystemPrompt).Returns("sys");
            var manager = new ChatHistoryManager(mockSettings.Object, new Mock<IChatPersistenceService>().Object, new ProviderPolicy());
            manager.AddUserMessage("a");

            bool replaced = manager.ReplaceHistoryInMemory(new List<ChatMessage>
            {
                new ChatMessage("user", "summary")
            }, expectedSize: 5);

            Assert.That(replaced, Is.False);
            Assert.That(manager.GetHistoryCopy().Select(m => m.Content), Is.EqualTo(new[] { "a" }));
        }
    }
}
