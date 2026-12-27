using System;
using System.Collections.Generic;
using LMLocal.Application.ChatSession.Messages;
using LMLocal.Infrastructure.WebView;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.WebView
{
    /// <summary>
    /// The wire shape of every session message: what the front end receives must not change when the orchestrator
    /// speaks the protocol-neutral message type.
    /// </summary>
    [TestFixture]
    public class WebView2SessionMessageMapperTests
    {
        private static JObject ToJson(SessionMessage message)
        {
            return JObject.FromObject(WebView2SessionMessageMapper.ToWebView2(message));
        }

        [Test]
        public void Null_ReturnsNull()
        {
            Assert.That(WebView2SessionMessageMapper.ToWebView2(null), Is.Null);
        }

        [Test]
        public void BaseMessage_KeepsTypeAndPayload()
        {
            var json = ToJson(new SessionMessage
            {
                Type = SessionMessageType.ChatSessionError,
                Payload = "boom"
            });

            Assert.That((string)json["Type"], Is.EqualTo("ChatSessionError"));
            Assert.That((string)json["Payload"], Is.EqualTo("boom"));
        }

        [Test]
        public void StreamMessage_KeepsCounters()
        {
            var json = ToJson(new SessionStreamMessage
            {
                Type = SessionMessageType.StreamContent,
                Payload = "text",
                Count = 12,
                TokensPerSecond = 3.5
            });

            Assert.That((string)json["Type"], Is.EqualTo("StreamContent"));
            Assert.That((string)json["Payload"], Is.EqualTo("text"));
            Assert.That((int)json["Count"], Is.EqualTo(12));
            Assert.That((double)json["TokensPerSecond"], Is.EqualTo(3.5));
        }

        [Test]
        public void ToolCallMessage_KeepsEveryField()
        {
            var json = ToJson(new SessionToolCallMessage
            {
                Type = SessionMessageType.StreamToolEnd,
                FunctionName = "read_file_lines",
                CallId = "ui_1",
                ArgumentsJson = "{\"start_line\":1}",
                Message = "read 10 lines",
                IsError = true,
                Step = 2,
                UiData = new { total = 10 }
            });

            Assert.That((string)json["Type"], Is.EqualTo("StreamToolEnd"));
            Assert.That((string)json["FunctionName"], Is.EqualTo("read_file_lines"));
            Assert.That((string)json["CallId"], Is.EqualTo("ui_1"));
            Assert.That((string)json["ArgumentsJson"], Is.EqualTo("{\"start_line\":1}"));
            Assert.That((string)json["Message"], Is.EqualTo("read 10 lines"));
            Assert.That((bool)json["IsError"], Is.True);
            Assert.That((int?)json["Step"], Is.EqualTo(2));
            var uiData = (JObject)json["UiData"];
            Assert.That((int)uiData["total"], Is.EqualTo(10));
        }

        [Test]
        public void ToolCallMessage_WithoutStepAndUiData_KeepsWireShape()
        {
            var json = ToJson(new SessionToolCallMessage
            {
                Type = SessionMessageType.StreamToolCall,
                FunctionName = "tool",
                CallId = "ui_2"
            });

            Assert.That(json["Step"].Type, Is.EqualTo(JTokenType.Null), "Step stays on the wire as null when it is absent.");
            Assert.That(json.ContainsKey("UiData"), Is.False, "UiData is omitted when it is null.");
            Assert.That(json.ContainsKey("Code"), Is.False, "Code is omitted when it is null.");
        }

        [Test]
        public void ToolCodeMessage_KeepsTheCodeAndItsCall()
        {
            var json = ToJson(new SessionToolCallMessage
            {
                Type = SessionMessageType.StreamToolCode,
                FunctionName = "run_csharp_script",
                CallId = "ui_3",
                Code = "Console.WriteLine(1);"
            });

            Assert.That((string)json["Type"], Is.EqualTo("StreamToolCode"));
            Assert.That((string)json["CallId"], Is.EqualTo("ui_3"));
            Assert.That((string)json["Code"], Is.EqualTo("Console.WriteLine(1);"));
        }

        [Test]
        public void ToolApprovalMessage_KeepsTheCallItBelongsTo()
        {
            var json = ToJson(new SessionToolApprovalMessage
            {
                Type = SessionMessageType.StreamToolApproval,
                CallId = "ui_4",
                ServerName = "github",
                ToolName = "create_issue",
                ArgumentsJson = "{\"title\":\"x\"}"
            });

            Assert.That((string)json["Type"], Is.EqualTo("StreamToolApproval"));
            Assert.That((string)json["CallId"], Is.EqualTo("ui_4"));
            Assert.That((string)json["ServerName"], Is.EqualTo("github"));
            Assert.That((string)json["ToolName"], Is.EqualTo("create_issue"));
            Assert.That((string)json["ArgumentsJson"], Is.EqualTo("{\"title\":\"x\"}"));
        }

        [Test]
        public void ScriptApprovalMessage_KeepsTheCodeAndItsNote()
        {
            var json = ToJson(new SessionToolApprovalMessage
            {
                Type = SessionMessageType.StreamToolApproval,
                CallId = "ui_5",
                ToolName = "csharp_script",
                ArgumentsJson = "{\"action\":\"save\",\"path\":\"x.cs\"}",
                Code = "Console.WriteLine(1);",
                CodeNote = "Replaces the existing file 'x.cs'."
            });

            Assert.That((string)json["Code"], Is.EqualTo("Console.WriteLine(1);"));
            Assert.That((string)json["CodeNote"], Is.EqualTo("Replaces the existing file 'x.cs'."));
        }

        [Test]
        public void CommandApprovalMessage_KeepsTheCommandAndExactCallOnly()
        {
            var json = ToJson(new SessionToolApprovalMessage
            {
                Type = SessionMessageType.StreamToolApproval,
                CallId = "ui_6",
                ToolName = "run_command",
                ArgumentsJson = "{\"program\":\"npx\"}",
                Code = "npx eslint src --fix",
                CodeNote = "Folder: D:\\Work\\site\\web",
                ExactCallOnly = true
            });

            Assert.That((string)json["Code"], Is.EqualTo("npx eslint src --fix"));
            Assert.That((string)json["CodeNote"], Is.EqualTo("Folder: D:\\Work\\site\\web"));
            Assert.That((bool)json["ExactCallOnly"], Is.True);
        }

        [Test]
        public void ToolGroupMessage_KeepsProgress()
        {
            var json = ToJson(new SessionToolGroupMessage
            {
                Type = SessionMessageType.StreamToolGroupProgress,
                GroupId = "g1",
                CallIds = new List<string> { "a", "b" },
                Total = 2,
                Completed = 1
            });

            Assert.That((string)json["Type"], Is.EqualTo("StreamToolGroupProgress"));
            Assert.That((string)json["GroupId"], Is.EqualTo("g1"));
            Assert.That(json["CallIds"].ToObject<string[]>(), Is.EqualTo(new[] { "a", "b" }));
            Assert.That((int)json["Total"], Is.EqualTo(2));
            Assert.That((int)json["Completed"], Is.EqualTo(1));
        }

        [Test]
        public void ToolTokensMessage_KeepsUsage()
        {
            var json = ToJson(new SessionToolTokensMessage
            {
                Type = SessionMessageType.StreamToolTokens,
                CallId = "ui_3",
                AgentName = "code_explorer",
                Tokens = 120,
                TokensPerSecond = 4.25
            });

            Assert.That((string)json["Type"], Is.EqualTo("StreamToolTokens"));
            Assert.That((string)json["CallId"], Is.EqualTo("ui_3"));
            Assert.That((string)json["AgentName"], Is.EqualTo("code_explorer"));
            Assert.That((int)json["Tokens"], Is.EqualTo(120));
            Assert.That((double)json["TokensPerSecond"], Is.EqualTo(4.25));
        }

        [Test]
        public void SnapshotMessage_KeepsChangedFilesShape()
        {
            var json = ToJson(new SessionSnapshotMessage
            {
                ChangedFiles = new List<SessionFileChange>
                {
                    new SessionFileChange { RelativePath = "A.cs", Status = "modified" }
                }
            });

            Assert.That((string)json["Type"], Is.EqualTo("SnapshotFilesChanged"));
            Assert.That((string)json["ChangedFiles"][0]["relativePath"], Is.EqualTo("A.cs"));
            Assert.That((string)json["ChangedFiles"][0]["status"], Is.EqualTo("modified"));
        }

        [Test]
        public void CompleteMessage_KeepsTokenCounts()
        {
            var json = ToJson(new SessionCompleteMessage
            {
                Type = SessionMessageType.ChatSessionComplete,
                FinishReason = "stop",
                TotalTokens = 100,
                PromptTokens = 60,
                CompletionTokens = 40,
                RequestPromptTokens = 160,
                RequestCompletionTokens = 140,
                RequestCachedTokens = 20,
                ReasoningTokens = 5,
                CachedTokens = 10,
                TokensPerSecond = 9.5,
                SummaryFollows = true
            });

            Assert.That((string)json["Type"], Is.EqualTo("ChatSessionComplete"));
            Assert.That((string)json["FinishReason"], Is.EqualTo("stop"));
            Assert.That((int?)json["TotalTokens"], Is.EqualTo(100));
            Assert.That((int?)json["RequestPromptTokens"], Is.EqualTo(160));
            Assert.That((int?)json["RequestCachedTokens"], Is.EqualTo(20));
            Assert.That((int?)json["ReasoningTokens"], Is.EqualTo(5));
            Assert.That((double)json["TokensPerSecond"], Is.EqualTo(9.5));
            Assert.That((bool)json["SummaryFollows"], Is.True);
        }

        [Test]
        public void IteratingMessage_KeepsRound()
        {
            var json = ToJson(new SessionIteratingMessage
            {
                Type = SessionMessageType.ChatSessionIterating,
                RoundNumber = 2,
                ToolCount = 3,
                IsFinalRound = false,
                EstimatedToolResultTokens = 700
            });

            Assert.That((string)json["Type"], Is.EqualTo("ChatSessionIterating"));
            Assert.That((int)json["RoundNumber"], Is.EqualTo(2));
            Assert.That((int)json["ToolCount"], Is.EqualTo(3));
            Assert.That((bool)json["IsFinalRound"], Is.False);
            Assert.That((int?)json["EstimatedToolResultTokens"], Is.EqualTo(700));
        }

        [Test]
        public void RateLimitWaitMessage_KeepsWait()
        {
            var json = ToJson(new SessionRateLimitWaitMessage
            {
                WaitId = "w1",
                Attempt = 1,
                MaxAttempts = 3,
                DelaySeconds = 2.5,
                Source = "header",
                Phase = "Begin"
            });

            Assert.That((string)json["Type"], Is.EqualTo("RateLimitWait"), "The type comes from the message itself.");
            Assert.That((string)json["WaitId"], Is.EqualTo("w1"));
            Assert.That((int)json["Attempt"], Is.EqualTo(1));
            Assert.That((int)json["MaxAttempts"], Is.EqualTo(3));
            Assert.That((double)json["DelaySeconds"], Is.EqualTo(2.5));
            Assert.That((string)json["Source"], Is.EqualTo("header"));
            Assert.That((string)json["Phase"], Is.EqualTo("Begin"));
        }

        [Test]
        public void CompactionEndMessage_KeepsContinues()
        {
            var json = ToJson(new SessionCompactionEndMessage
            {
                Type = SessionMessageType.CompactionEnd,
                Continues = true
            });

            Assert.That((string)json["Type"], Is.EqualTo("CompactionEnd"));
            Assert.That((bool)json["Continues"], Is.True);
        }

        [Test]
        public void CompactionEndMessage_KeepsSummaryStats()
        {
            var json = ToJson(new SessionCompactionEndMessage
            {
                Type = SessionMessageType.CompactionEnd,
                Continues = false,
                TotalTokens = 120,
                ReasoningTokens = 15,
                CachedTokens = 40,
                DurationMs = 1900
            });

            Assert.That((bool)json["Continues"], Is.False);
            Assert.That((int?)json["TotalTokens"], Is.EqualTo(120));
            Assert.That((int?)json["ReasoningTokens"], Is.EqualTo(15));
            Assert.That((int?)json["CachedTokens"], Is.EqualTo(40));
            Assert.That((long?)json["DurationMs"], Is.EqualTo(1900));
        }

        [Test]
        public void EveryType_MapsToWireTypeOfSameName()
        {
            Assert.Multiple(() =>
            {
                foreach (SessionMessageType type in Enum.GetValues(typeof(SessionMessageType)))
                {
                    var json = ToJson(new SessionMessage { Type = type });
                    Assert.That((string)json["Type"], Is.EqualTo(type.ToString()));
                }
            });
        }

        [Test]
        public void SessionAndWireTypes_HaveSameMembers()
        {
            Assert.That(Enum.GetNames(typeof(SessionMessageType)), Is.EquivalentTo(Enum.GetNames(typeof(WebView2MessageType))));
        }

        [Test]
        public void ChatOfAnotherSolutionMessage_KeepsTypeAndRefusal()
        {
            var json = ToJson(new SessionMessage
            {
                Type = SessionMessageType.ChatOfAnotherSolution,
                Payload = "This chat was not started in the open solution. Your prompt was not sent."
            });

            Assert.That((string)json["Type"], Is.EqualTo("ChatOfAnotherSolution"));
            Assert.That((string)json["Payload"], Is.EqualTo("This chat was not started in the open solution. Your prompt was not sent."));
        }

        [Test]
        public void UnknownType_Throws()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                WebView2SessionMessageMapper.ToWebView2(new SessionMessage { Type = (SessionMessageType)9999 }));
        }
    }
}
