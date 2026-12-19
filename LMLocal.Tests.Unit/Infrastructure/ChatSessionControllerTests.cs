using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Chat;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.WebView.Controllers;
using Moq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    [TestFixture]
    public class ChatSessionControllerTests
    {
        private Mock<IChatHistoryManager> _chatHistoryManagerMock;
        private Mock<IChatPersistenceService> _chatPersistenceServiceMock;
        private Mock<ISearchResultCache> _searchResultCacheMock;
        private ChatSessionController _controller;

        [SetUp]
        public void SetUp()
        {
            _chatHistoryManagerMock = new Mock<IChatHistoryManager>();
            _chatPersistenceServiceMock = new Mock<IChatPersistenceService>();
            _chatPersistenceServiceMock
                .Setup(p => p.ListSolutionsAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new List<SolutionListing>());
            _searchResultCacheMock = new Mock<ISearchResultCache>();
            _controller = new ChatSessionController(
                _chatHistoryManagerMock.Object,
                _chatPersistenceServiceMock.Object,
                _searchResultCacheMock.Object);
        }

        [TearDown]
        public void TearDown()
        {
            _controller = null;
            _chatHistoryManagerMock = null;
            _chatPersistenceServiceMock = null;
            _searchResultCacheMock = null;
        }

        [Test]
        public void Constructor_NullHistoryManager_Throws()
        {
            Assert.That(
                () => new ChatSessionController(null, _chatPersistenceServiceMock.Object, _searchResultCacheMock.Object),
                Throws.ArgumentNullException);
        }

        [Test]
        public void Constructor_NullPersistenceService_Throws()
        {
            Assert.That(
                () => new ChatSessionController(_chatHistoryManagerMock.Object, null, _searchResultCacheMock.Object),
                Throws.ArgumentNullException);
        }

        [Test]
        public void Constructor_NullSearchResultCache_Throws()
        {
            Assert.That(
                () => new ChatSessionController(_chatHistoryManagerMock.Object, _chatPersistenceServiceMock.Object, null),
                Throws.ArgumentNullException);
        }

        [Test]
        public async Task GetEarlierHistoryStateAsync_WithHourlyLogs_ReportsPending()
        {
            _chatPersistenceServiceMock.Setup(p => p.HasEarlierVersionLogs()).Returns(true);

            var result = JObject.Parse(await _controller.GetEarlierHistoryStateAsync());

            Assert.That((bool)result["pending"], Is.True);
        }

        [Test]
        public async Task GetEarlierHistoryStateAsync_WithoutHourlyLogs_ReportsNoPending()
        {
            _chatPersistenceServiceMock.Setup(p => p.HasEarlierVersionLogs()).Returns(false);

            var result = JObject.Parse(await _controller.GetEarlierHistoryStateAsync());

            Assert.That((bool)result["pending"], Is.False);
        }

        [Test]
        public async Task GetEarlierHistoryStateAsync_WhenThrows_ReportsNoPending()
        {
            _chatPersistenceServiceMock.Setup(p => p.HasEarlierVersionLogs()).Throws<InvalidOperationException>();

            var result = JObject.Parse(await _controller.GetEarlierHistoryStateAsync());

            Assert.That((bool)result["pending"], Is.False);
        }

        [Test]
        public async Task ImportEarlierHistoryAsync_ReturnsTheNumberOfImportedSessions()
        {
            _chatPersistenceServiceMock
                .Setup(p => p.ImportEarlierVersionLogsAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(ChatHistoryImportResult.Done(42));

            var result = JObject.Parse(await _controller.ImportEarlierHistoryAsync());

            Assert.That(result["error"], Is.Null);
            Assert.That((int)result["imported"], Is.EqualTo(42));
            Assert.That((bool)result["nothingToImport"], Is.False);
            Assert.That((bool)result["oldLogsLeft"], Is.False);
            _searchResultCacheMock.Verify(cache => cache.Clear(), Times.Once);
        }

        [Test]
        public async Task ImportEarlierHistoryAsync_OldLogsLeft_ReportsThem_AndDropsTheSearchCache()
        {
            _chatPersistenceServiceMock
                .Setup(p => p.ImportEarlierVersionLogsAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(ChatHistoryImportResult.Done(3, oldLogsLeft: true));

            var result = JObject.Parse(await _controller.ImportEarlierHistoryAsync());

            Assert.That(result["error"], Is.Null);
            Assert.That((int)result["imported"], Is.EqualTo(3));
            Assert.That((bool)result["oldLogsLeft"], Is.True);
            _searchResultCacheMock.Verify(cache => cache.Clear(), Times.Once);
        }

        [Test]
        public async Task ImportEarlierHistoryAsync_NothingLeftToImport_KeepsTheSearchCache()
        {
            _chatPersistenceServiceMock
                .Setup(p => p.ImportEarlierVersionLogsAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(ChatHistoryImportResult.Nothing());

            var result = JObject.Parse(await _controller.ImportEarlierHistoryAsync());

            Assert.That(result["error"], Is.Null);
            Assert.That((int)result["imported"], Is.Zero);
            Assert.That((bool)result["nothingToImport"], Is.True);
            _searchResultCacheMock.Verify(cache => cache.Clear(), Times.Never);
        }

        [Test]
        public async Task ImportEarlierHistoryAsync_WhenTheImportFails_ReturnsTheError_AndKeepsTheSearchCache()
        {
            _chatPersistenceServiceMock
                .Setup(p => p.ImportEarlierVersionLogsAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(ChatHistoryImportResult.Failed("the old log files could not be read or the session files could not be written"));

            var result = JObject.Parse(await _controller.ImportEarlierHistoryAsync());

            Assert.That((string)result["error"], Is.EqualTo("the old log files could not be read or the session files could not be written"));
            Assert.That((int)result["imported"], Is.Zero);
            _searchResultCacheMock.Verify(cache => cache.Clear(), Times.Never);
        }

        [Test]
        public async Task ImportEarlierHistoryAsync_WhenThrows_ReturnsTheFailure()
        {
            _chatPersistenceServiceMock
                .Setup(p => p.ImportEarlierVersionLogsAsync(It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("boom"));

            var result = JObject.Parse(await _controller.ImportEarlierHistoryAsync());

            Assert.That((string)result["error"], Is.EqualTo("boom"));
        }

        [Test]
        public async Task GetLastChatSessionAsync_WhenMessagesExist_ReturnsJsonWithHasSessionTrue()
        {
            var toolCalls = new List<ChatToolCall>
            {
                new ChatToolCall { Id = "call_1", Name = "read_file", Arguments = "{}" }
            };
            _chatHistoryManagerMock
                .Setup(h => h.LoadLastSessionAsync())
                .ReturnsAsync(new List<ChatMessage>
                {
                    new ChatMessage("user", "hello"),
                    new ChatMessage("assistant", "hi", toolCallId: null) { ToolCalls = toolCalls }
                });

            var json = await _controller.GetLastChatSessionAsync();
            var result = JObject.Parse(json);

            Assert.That((bool)result["hasSession"], Is.True);
            Assert.That(result["messages"], Has.Count.EqualTo(2));
            Assert.That((string)result["messages"][0]["role"], Is.EqualTo("user"));
            Assert.That((string)result["messages"][0]["content"], Is.EqualTo("hello"));
            Assert.That((string)result["messages"][1]["role"], Is.EqualTo("assistant"));
            Assert.That(result["messages"][1]["content"].Type, Is.EqualTo(JTokenType.Null), "a step carries no text");
            Assert.That((string)result["messages"][1]["toolCalls"][0]["id"], Is.EqualTo("call_1"));
        }

        [Test]
        public async Task GetLastChatSessionAsync_WhenNoMessages_ReturnsJsonWithHasSessionFalse()
        {
            _chatHistoryManagerMock
                .Setup(h => h.LoadLastSessionAsync())
                .ReturnsAsync(new List<ChatMessage>());

            var json = await _controller.GetLastChatSessionAsync();
            var result = JObject.Parse(json);

            Assert.That((bool)result["hasSession"], Is.False);
            Assert.That(result["messages"], Has.Count.EqualTo(0));
        }

        [Test]
        public async Task GetLastChatSessionAsync_WhenLoadThrows_ReturnsEmptyJson()
        {
            _chatHistoryManagerMock
                .Setup(h => h.LoadLastSessionAsync())
                .ThrowsAsync(new InvalidOperationException("boom"));

            var json = await _controller.GetLastChatSessionAsync();
            var result = JObject.Parse(json);

            Assert.That((bool)result["hasSession"], Is.False);
            Assert.That(result["messages"], Has.Count.EqualTo(0));
        }

        [Test]
        public async Task GetCurrentChatHistoryAsync_WhenMemoryHasMessages_ReturnsJsonWithHasSessionTrue()
        {
            _chatHistoryManagerMock
                .Setup(h => h.GetHistoryCopy())
                .Returns(new List<ChatMessage>
                {
                    new ChatMessage("user", "hello"),
                    new ChatMessage("assistant", "hi")
                });

            var json = await _controller.GetCurrentChatHistoryAsync();
            var result = JObject.Parse(json);

            Assert.That((bool)result["hasSession"], Is.True);
            Assert.That(result["messages"], Has.Count.EqualTo(2));
            Assert.That((string)result["messages"][0]["role"], Is.EqualTo("user"));
            Assert.That((string)result["messages"][0]["content"], Is.EqualTo("hello"));

            // Memory-only path must not touch persistence.
            _chatHistoryManagerMock.Verify(h => h.LoadLastSessionAsync(), Times.Never);
        }

        [Test]
        public async Task GetCurrentChatHistoryAsync_WhenMemoryEmpty_ReturnsHasSessionFalse()
        {
            _chatHistoryManagerMock
                .Setup(h => h.GetHistoryCopy())
                .Returns(new List<ChatMessage>());

            var json = await _controller.GetCurrentChatHistoryAsync();
            var result = JObject.Parse(json);

            Assert.That((bool)result["hasSession"], Is.False);
            Assert.That(result["messages"], Has.Count.EqualTo(0));
        }

        [Test]
        public void GetCurrentChatHistoryAsync_WhenReadingFails_PassesTheFailureOn()
        {
            _chatHistoryManagerMock
                .Setup(h => h.GetHistoryCopy())
                .Throws(new InvalidOperationException("boom"));

            Assert.ThrowsAsync<InvalidOperationException>(() => _controller.GetCurrentChatHistoryAsync(),
                "an empty answer would look like an empty chat");
        }

        [Test]
        public async Task GetChatSessionsAsync_ReturnsJsonWithSessions()
        {
            _chatHistoryManagerMock
                .Setup(h => h.GetChatSessionsAsync(It.IsAny<string>()))
                .ReturnsAsync(new List<ChatSessionSummary>
                {
                    new ChatSessionSummary { SessionId = "s1", Prompt = "hello", Timestamp = "2025-01-01T00:00:00Z", MessageCount = 2 }
                });

            var json = await _controller.GetChatSessionsAsync(null, true);
            var result = JObject.Parse(json);

            Assert.That(result["sessions"], Has.Count.EqualTo(1));
            Assert.That((string)result["sessions"][0]["sessionId"], Is.EqualTo("s1"));
            Assert.That((string)result["sessions"][0]["prompt"], Is.EqualTo("hello"));
            Assert.That((int)result["sessions"][0]["messageCount"], Is.EqualTo(2));
        }

        [Test]
        public async Task GetChatSessionsAsync_ReadsTheFolderOfTheKey()
        {
            _chatHistoryManagerMock
                .Setup(h => h.GetChatSessionsAsync("9f2c4a1b"))
                .ReturnsAsync(new List<ChatSessionSummary> { new ChatSessionSummary { SessionId = "s1", Prompt = "hello" } });

            var result = JObject.Parse(await _controller.GetChatSessionsAsync("9f2c4a1b", true));

            Assert.That(result["sessions"], Has.Count.EqualTo(1));
            _chatHistoryManagerMock.Verify(h => h.GetChatSessionsAsync("9f2c4a1b"), Times.Once);
        }

        [Test]
        public async Task GetChatSessionsAsync_WithAnEmptyKey_ReadsEveryFolder()
        {
            _chatHistoryManagerMock
                .Setup(h => h.GetChatSessionsAsync(null))
                .ReturnsAsync(new List<ChatSessionSummary>());

            await _controller.GetChatSessionsAsync(string.Empty, true);

            _chatHistoryManagerMock.Verify(h => h.GetChatSessionsAsync(null), Times.Once,
                "the key of the selection of all solutions reads every folder");
        }

        [Test]
        public async Task GetChatSessionsAsync_WithTheKeyOfTheOpenSolution_ReadsTheFolderOfThatSolution()
        {
            _chatPersistenceServiceMock
                .Setup(p => p.CurrentSolution)
                .Returns(new SolutionListing { Key = "9f2c4a1b", Name = "LMLocal", Path = @"D:\Work\lmlocal\LMLocal.sln" });
            _chatHistoryManagerMock
                .Setup(h => h.GetChatSessionsAsync("9f2c4a1b"))
                .ReturnsAsync(new List<ChatSessionSummary>());

            await _controller.GetChatSessionsAsync(ChatSessionController.CurrentSolutionKey, true);

            _chatHistoryManagerMock.Verify(h => h.GetChatSessionsAsync("9f2c4a1b"), Times.Once,
                "the dialog does not know the folder of the open solution yet");
        }

        [Test]
        public async Task GetChatSessionsAsync_WithTheKeyOfTheOpenSolution_WithoutASolution_ReadsEveryFolder()
        {
            _chatHistoryManagerMock
                .Setup(h => h.GetChatSessionsAsync(null))
                .ReturnsAsync(new List<ChatSessionSummary>());

            await _controller.GetChatSessionsAsync(ChatSessionController.CurrentSolutionKey, true);

            _chatHistoryManagerMock.Verify(h => h.GetChatSessionsAsync(null), Times.Once);
        }

        [Test]
        public async Task GetChatSessionsAsync_CarriesTheSolutionOfTheSession()
        {
            _chatHistoryManagerMock
                .Setup(h => h.GetChatSessionsAsync(It.IsAny<string>()))
                .ReturnsAsync(new List<ChatSessionSummary>
                {
                    new ChatSessionSummary
                    {
                        SessionId = "s1",
                        Prompt = "hello",
                        Solution = new SolutionIdentity { Name = "LMLocal", Path = @"D:\Work\lmlocal\LMLocal.sln" }
                    }
                });

            var result = JObject.Parse(await _controller.GetChatSessionsAsync(null, true));

            Assert.That((string)result["sessions"][0]["solution"]["name"], Is.EqualTo("LMLocal"));
            Assert.That((string)result["sessions"][0]["solution"]["path"], Is.EqualTo(@"D:\Work\lmlocal\LMLocal.sln"));
        }

        [Test]
        public async Task GetChatSessionsAsync_SessionWithoutSolution_HasNoSolution()
        {
            _chatHistoryManagerMock
                .Setup(h => h.GetChatSessionsAsync(It.IsAny<string>()))
                .ReturnsAsync(new List<ChatSessionSummary> { new ChatSessionSummary { SessionId = "s1", Prompt = "hello" } });

            var result = JObject.Parse(await _controller.GetChatSessionsAsync(null, true));

            Assert.That(result["sessions"][0]["solution"].Type, Is.EqualTo(JTokenType.Null), "a session that records no solution shows no badge");
        }

        [Test]
        public async Task GetChatSessionsAsync_CarriesTheOpenSolutionAndTheSolutionsOfTheSelection()
        {
            _chatPersistenceServiceMock
                .Setup(p => p.CurrentSolution)
                .Returns(new SolutionListing { Key = "9f2c4a1b", Name = "LMLocal", Path = @"D:\Work\lmlocal\LMLocal.sln" });
            _chatPersistenceServiceMock
                .Setup(p => p.ListSolutionsAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new List<SolutionListing>
                {
                    new SolutionListing { Key = "1a2b3c4d", Name = "BuildFixture", Path = @"D:\Work\build\BuildFixture.sln" },
                    new SolutionListing { Key = "9f2c4a1b", Name = "LMLocal", Path = @"D:\Work\lmlocal\LMLocal.sln" }
                });

            _chatHistoryManagerMock
                .Setup(h => h.GetChatSessionsAsync(null))
                .ReturnsAsync(new List<ChatSessionSummary> { new ChatSessionSummary { SessionId = "s1", Prompt = "hello" } });

            var result = JObject.Parse(await _controller.GetChatSessionsAsync(null, true));

            Assert.That((string)result["currentSolution"]["key"], Is.EqualTo("9f2c4a1b"));
            Assert.That((string)result["currentSolution"]["name"], Is.EqualTo("LMLocal"));
            Assert.That((string)result["currentSolution"]["path"], Is.EqualTo(@"D:\Work\lmlocal\LMLocal.sln"));
            Assert.That(result["solutions"].Select(solution => (string)solution["name"]), Is.EqualTo(new[] { "BuildFixture", "LMLocal" }));
            Assert.That((string)result["solutions"][0]["key"], Is.EqualTo("1a2b3c4d"));
            _chatPersistenceServiceMock.Verify(p => p.ListSolutionsAsync(It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public async Task GetChatSessionsAsync_WithoutTheSolutions_SkipsTheListing()
        {
            _chatHistoryManagerMock
                .Setup(h => h.GetChatSessionsAsync("9f2c4a1b"))
                .ReturnsAsync(new List<ChatSessionSummary> { new ChatSessionSummary { SessionId = "s1", Prompt = "hello" } });

            var result = JObject.Parse(await _controller.GetChatSessionsAsync("9f2c4a1b", false));

            Assert.That(result["sessions"], Has.Count.EqualTo(1), "the cards of the chosen folder are carried");
            Assert.That(result["solutions"], Has.Count.EqualTo(0));
            Assert.That(result["currentSolution"].Type, Is.EqualTo(JTokenType.Null));
            _chatPersistenceServiceMock.Verify(p => p.ListSolutionsAsync(It.IsAny<CancellationToken>()), Times.Never,
                "the dialog keeps the selection it already shows");
        }

        [Test]
        public async Task GetChatSessionsAsync_WithoutAnOpenSolution_CarriesNoCurrentSolution()
        {
            _chatHistoryManagerMock
                .Setup(h => h.GetChatSessionsAsync(null))
                .ReturnsAsync(new List<ChatSessionSummary> { new ChatSessionSummary { SessionId = "s1", Prompt = "hello" } });

            var result = JObject.Parse(await _controller.GetChatSessionsAsync(null, true));

            Assert.That(result["currentSolution"].Type, Is.EqualTo(JTokenType.Null));
            Assert.That(result["sessions"], Has.Count.EqualTo(1), "the cards are carried without an open solution");
        }

        [Test]
        public async Task GetChatSessionsAsync_WhenThrows_ReturnsEmptyJson()
        {
            _chatHistoryManagerMock
                .Setup(h => h.GetChatSessionsAsync(It.IsAny<string>()))
                .ThrowsAsync(new InvalidOperationException("boom"));

            var json = await _controller.GetChatSessionsAsync(null, true);
            var result = JObject.Parse(json);

            Assert.That(result["sessions"], Has.Count.EqualTo(0));
        }

        [Test]
        public async Task GetChatSessionByIdAsync_ReturnsMessages()
        {
            _chatHistoryManagerMock
                .Setup(h => h.LoadSessionByIdAsync("s1"))
                .ReturnsAsync(new List<ChatMessage>
                {
                    new ChatMessage("user", "q"),
                    new ChatMessage("assistant", "a")
                });

            var json = await _controller.GetChatSessionByIdAsync("s1");
            var result = JObject.Parse(json);

            Assert.That((bool)result["hasSession"], Is.True);
            Assert.That(result["messages"], Has.Count.EqualTo(2));
            Assert.That((string)result["messages"][0]["content"], Is.EqualTo("q"));
        }

        [Test]
        public async Task GetChatSessionByIdAsync_WhenNullId_ReturnsEmptyJson()
        {
            var json = await _controller.GetChatSessionByIdAsync(null);
            var result = JObject.Parse(json);

            Assert.That((bool)result["hasSession"], Is.False);
            Assert.That(result["messages"], Has.Count.EqualTo(0));
        }

        [Test]
        public async Task GetChatSessionByIdAsync_WhenThrows_ReturnsEmptyJson()
        {
            _chatHistoryManagerMock
                .Setup(h => h.LoadSessionByIdAsync("s1"))
                .ThrowsAsync(new InvalidOperationException("boom"));

            var json = await _controller.GetChatSessionByIdAsync("s1");
            var result = JObject.Parse(json);

            Assert.That((bool)result["hasSession"], Is.False);
            Assert.That(result["messages"], Has.Count.EqualTo(0));
        }

        [Test]
        public async Task GetLastChatSessionAsync_MessageWithModel_ReturnsModelId()
        {
            _chatHistoryManagerMock
                .Setup(h => h.LoadLastSessionAsync())
                .ReturnsAsync(new List<ChatMessage>
                {
                    new ChatMessage("user", "hello"),
                    new ChatMessage("assistant", "hi") { ModelId = "qwen3-coder" }
                });

            var json = await _controller.GetLastChatSessionAsync();
            var result = JObject.Parse(json);

            Assert.That((string)result["messages"][1]["modelId"], Is.EqualTo("qwen3-coder"));
            Assert.That(result["messages"][0]["modelId"], Is.Null, "user messages carry no model");
        }

        [Test]
        public async Task GetLastChatSessionAsync_MessageWithoutModel_OmitsModelId()
        {
            _chatHistoryManagerMock
                .Setup(h => h.LoadLastSessionAsync())
                .ReturnsAsync(new List<ChatMessage> { new ChatMessage("assistant", "legacy answer") });

            var json = await _controller.GetLastChatSessionAsync();
            var message = (JObject)JObject.Parse(json)["messages"][0];

            Assert.That(message.ContainsKey("modelId"), Is.False,
                "an unknown model must not be serialized at all, so legacy logs keep the old payload shape");
        }

        [Test]
        public async Task GetChatSessionsAsync_ReturnsSessionModels()
        {
            _chatHistoryManagerMock
                .Setup(h => h.GetChatSessionsAsync(It.IsAny<string>()))
                .ReturnsAsync(new List<ChatSessionSummary>
                {
                    new ChatSessionSummary
                    {
                        SessionId = "s1",
                        Prompt = "hello",
                        Timestamp = "2025-01-01T00:00:00Z",
                        MessageCount = 2,
                        Models = new List<string> { "alpha", "beta" }
                    },
                    new ChatSessionSummary
                    {
                        SessionId = "s2",
                        Prompt = "legacy",
                        Timestamp = "2025-01-01T00:00:00Z",
                        MessageCount = 1
                    }
                });

            var json = await _controller.GetChatSessionsAsync(null, true);
            var result = JObject.Parse(json);

            Assert.That(result["sessions"][0]["models"].ToObject<List<string>>(), Is.EqualTo(new[] { "alpha", "beta" }));
            Assert.That(result["sessions"][1]["models"].ToObject<List<string>>(), Is.Empty,
                "sessions without model information must still serialize an empty list");
        }

        // ================ Golden UI payload: toolCalls wire shape (expected JSON must not change) ================

        private async Task<string> GetLastSessionJsonAsync(List<ChatMessage> messages)
        {
            _chatHistoryManagerMock
                .Setup(h => h.LoadLastSessionAsync())
                .ReturnsAsync(messages);

            return await _controller.GetLastChatSessionAsync();
        }

        private static void AssertPayload(string expectedJson, string actualJson)
        {
            var expected = JToken.Parse(expectedJson);
            var actual = JToken.Parse(actualJson);

            Assert.That(JToken.DeepEquals(expected, actual), Is.True,
                "session payload changed" + Environment.NewLine +
                "expected: " + expected.ToString() + Environment.NewLine +
                "actual:   " + actual.ToString());
        }

        [Test]
        public async Task GetLastChatSessionAsync_GoldenPayload_MessageWithoutToolCalls()
        {
            var json = await GetLastSessionJsonAsync(new List<ChatMessage>
            {
                new ChatMessage("user", "hello")
            });

            AssertPayload(@"{
                ""hasSession"": true,
                ""messages"": [
                    { ""role"": ""user"", ""content"": ""hello"", ""toolCallId"": null, ""toolCalls"": null }
                ]
            }", json);
        }

        [Test]
        public async Task GetLastChatSessionAsync_GoldenPayload_ToolCallWithoutExtraContent()
        {
            var json = await GetLastSessionJsonAsync(new List<ChatMessage>
            {
                new ChatMessage("assistant", null)
                {
                    ToolCalls = new List<ChatToolCall>
                    {
                        new ChatToolCall
                        {
                            Id = "call_1",
                            Name = "read_file",
                            Arguments = "{\"path\":\"a.cs\"}"
                        }
                    }
                }
            });

            AssertPayload(@"{
                ""hasSession"": true,
                ""messages"": [
                    {
                        ""role"": ""assistant"",
                        ""content"": null,
                        ""toolCallId"": null,
                        ""toolCalls"": [
                            { ""id"": ""call_1"", ""name"": ""read_file"" }
                        ]
                    }
                ]
            }", json);
        }

        [Test]
        public async Task GetLastChatSessionAsync_GoldenPayload_ToolCallWithExtraContent()
        {
            var json = await GetLastSessionJsonAsync(new List<ChatMessage>
            {
                new ChatMessage("assistant", null)
                {
                    ToolCalls = new List<ChatToolCall>
                    {
                        new ChatToolCall
                        {
                            Id = "call_1",
                            Name = "check_flight",
                            Arguments = "{\"flight\":\"AA100\"}",
                            ExtraContentJson = "{\"google\":{\"thought_signature\":\"sigA\"}}"
                        }
                    }
                }
            });

            AssertPayload(@"{
                ""hasSession"": true,
                ""messages"": [
                    {
                        ""role"": ""assistant"",
                        ""content"": null,
                        ""toolCallId"": null,
                        ""toolCalls"": [
                            { ""id"": ""call_1"", ""name"": ""check_flight"" }
                        ]
                    }
                ]
            }", json);
        }

        [Test]
        public async Task GetLastChatSessionAsync_GoldenPayload_TwoToolCallsKeepOrder()
        {
            var json = await GetLastSessionJsonAsync(new List<ChatMessage>
            {
                new ChatMessage("assistant", null)
                {
                    ToolCalls = new List<ChatToolCall>
                    {
                        new ChatToolCall
                        {
                            Id = "call_1",
                            Name = "read_file",
                            Arguments = "{\"path\":\"a.cs\"}"
                        },
                        new ChatToolCall
                        {
                            Id = "call_2",
                            Name = "list_dir",
                            Arguments = "{\"path\":\"src\"}"
                        }
                    }
                }
            });

            AssertPayload(@"{
                ""hasSession"": true,
                ""messages"": [
                    {
                        ""role"": ""assistant"",
                        ""content"": null,
                        ""toolCallId"": null,
                        ""toolCalls"": [
                            { ""id"": ""call_1"", ""name"": ""read_file"" },
                            { ""id"": ""call_2"", ""name"": ""list_dir"" }
                        ]
                    }
                ]
            }", json);
        }

        [Test]
        public async Task GetLastChatSessionAsync_GoldenPayload_ToolResultsAreNotSent()
        {
            // The page draws the prompts, the answers and the number of steps: the results of the tool calls never reach it.
            var json = await GetLastSessionJsonAsync(new List<ChatMessage>
            {
                new ChatMessage("user", "q"),
                new ChatMessage("assistant", "thinking out loud")
                {
                    ToolCalls = new List<ChatToolCall> { new ChatToolCall { Id = "call_1", Name = "read_file" } }
                },
                new ChatMessage("tool", "file contents", toolCallId: "call_1"),
                new ChatMessage("assistant", "answer")
            });

            AssertPayload(@"{
                ""hasSession"": true,
                ""messages"": [
                    { ""role"": ""user"", ""content"": ""q"", ""toolCallId"": null, ""toolCalls"": null },
                    {
                        ""role"": ""assistant"",
                        ""content"": null,
                        ""toolCallId"": null,
                        ""toolCalls"": [ { ""id"": ""call_1"", ""name"": ""read_file"" } ]
                    },
                    { ""role"": ""assistant"", ""content"": ""answer"", ""toolCallId"": null, ""toolCalls"": null }
                ]
            }", json);
        }
    }
}
