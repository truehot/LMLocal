using LMLocal.Application.ChatSession.Messages;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Chat;
using LMLocal.Application.ChatSession;
using LMLocal.Application.Skills;
using LMLocal.Application.Tool;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling;
using LMLocal.Infrastructure.Tooling.BuiltInVs;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot;
using LMLocal.Infrastructure.WebView;
using LMLocal.Infrastructure.WebView.Messaging;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit
{
    [TestFixture]
    public class WebViewBridgeTests
    {
        [Test]
        public async Task ExecutePromptAsync_InvalidOrEmptyRequest_DoesNotStartSession()
        {
            var mockScript = new Mock<IWebViewScriptExecutor>();
            var mockActiveDoc = new Mock<IGetActiveDocument>();
            var mockSession = new Mock<ISessionManager>();
            var mockHistoryService = new Mock<IChatHistoryService>();
            var mockSnapshotManager = new Mock<ISnapshotManager>();


            var bridge = new WebViewBridge(mockScript.Object, mockActiveDoc.Object, mockSession.Object, mockHistoryService.Object, mockSnapshotManager.Object, new Mock<IWorkspaceContext>().Object, new Mock<ISettingsManager>().Object, () => new Mock<IReviewWindowService>().Object, new Mock<IToolApprovalService>().Object, new Mock<ISkillPromptExpander>().Object);

            await bridge.ExecutePromptAsync(null).ConfigureAwait(false);
            await bridge.ExecutePromptAsync("").ConfigureAwait(false);

            await bridge.ExecutePromptAsync("null").ConfigureAwait(false);

            mockSession.Verify(s => s.TryStartSessionAsync(It.IsAny<GenerateStreamContext>(), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Test]
        public async Task ExecutePromptAsync_WithImages_PassesImagesToContext()
        {
            var mockScript = new Mock<IWebViewScriptExecutor>();
            var mockActiveDoc = new Mock<IGetActiveDocument>();
            var mockSession = new Mock<ISessionManager>();
            var mockHistoryService = new Mock<IChatHistoryService>();
            var mockSnapshotManager = new Mock<ISnapshotManager>();


            mockSession.Setup(s => s.TryStartSessionAsync(It.IsAny<GenerateStreamContext>(), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true);

            var bridge = new WebViewBridge(mockScript.Object, mockActiveDoc.Object, mockSession.Object, mockHistoryService.Object, mockSnapshotManager.Object, new Mock<IWorkspaceContext>().Object, new Mock<ISettingsManager>().Object, () => new Mock<IReviewWindowService>().Object, new Mock<IToolApprovalService>().Object, new Mock<ISkillPromptExpander>().Object);

            await bridge.ExecutePromptAsync("{\"prompt\":\"describe\",\"images\":[\"data:image/png;base64,AAAA\"]}").ConfigureAwait(false);

            mockSession.Verify(s => s.TryStartSessionAsync(
                It.Is<GenerateStreamContext>(c => c.Images != null && c.Images.Count == 1 && c.Images[0] == "data:image/png;base64,AAAA"),
                It.IsAny<Func<SessionMessage, Task>>(),
                It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public async Task ExecutePromptAsync_WithTooManyImages_RejectsRequest()
        {
            var mockScript = new Mock<IWebViewScriptExecutor>();
            var mockActiveDoc = new Mock<IGetActiveDocument>();
            var mockSession = new Mock<ISessionManager>();
            var mockHistoryService = new Mock<IChatHistoryService>();
            var mockSnapshotManager = new Mock<ISnapshotManager>();


            var bridge = new WebViewBridge(mockScript.Object, mockActiveDoc.Object, mockSession.Object, mockHistoryService.Object, mockSnapshotManager.Object, new Mock<IWorkspaceContext>().Object, new Mock<ISettingsManager>().Object, () => new Mock<IReviewWindowService>().Object, new Mock<IToolApprovalService>().Object, new Mock<ISkillPromptExpander>().Object);

            var requestJson = "{\"prompt\":\"describe\",\"images\":[\"data:image/png;base64,AAAA\",\"data:image/png;base64,BBBB\"," +
                "\"data:image/png;base64,CCCC\",\"data:image/png;base64,DDDD\"]}";
            await bridge.ExecutePromptAsync(requestJson).ConfigureAwait(false);

            mockSession.Verify(s => s.TryStartSessionAsync(It.IsAny<GenerateStreamContext>(), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Test]
        public async Task ExecutePromptAsync_WithNonImageScheme_RejectsRequest()
        {
            var mockScript = new Mock<IWebViewScriptExecutor>();
            var mockActiveDoc = new Mock<IGetActiveDocument>();
            var mockSession = new Mock<ISessionManager>();
            var mockHistoryService = new Mock<IChatHistoryService>();
            var mockSnapshotManager = new Mock<ISnapshotManager>();


            var bridge = new WebViewBridge(mockScript.Object, mockActiveDoc.Object, mockSession.Object, mockHistoryService.Object, mockSnapshotManager.Object, new Mock<IWorkspaceContext>().Object, new Mock<ISettingsManager>().Object, () => new Mock<IReviewWindowService>().Object, new Mock<IToolApprovalService>().Object, new Mock<ISkillPromptExpander>().Object);

            await bridge.ExecutePromptAsync("{\"prompt\":\"describe\",\"images\":[\"data:text/plain;base64,AAAA\"]}").ConfigureAwait(false);

            mockSession.Verify(s => s.TryStartSessionAsync(It.IsAny<GenerateStreamContext>(), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Test]
        public async Task ExecutePromptAsync_ValidRequest_IncludesContentAndStartsSession()
        {
            var mockScript = new Mock<IWebViewScriptExecutor>();
            var mockActiveDoc = new Mock<IGetActiveDocument>();
            var mockSession = new Mock<ISessionManager>();
            var mockHistoryService = new Mock<IChatHistoryService>();
            var mockSnapshotManager = new Mock<ISnapshotManager>();


            mockActiveDoc.Setup(a => a.GetActiveDocumentInfoAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new GetActiveDocument.ActiveDocumentResponse
                {
                    FilePath = "src/Foo.cs",
                    Content = "file content",
                    Success = true
                });

            GenerateStreamContext capturedContext = null;
            mockSession.Setup(s => s.TryStartSessionAsync(It.IsAny<GenerateStreamContext>(), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(true)
                .Callback<GenerateStreamContext, Func<SessionMessage, Task>, CancellationToken>((ctx, onMsg, ct) => capturedContext = ctx);

            var bridge = new WebViewBridge(mockScript.Object, mockActiveDoc.Object, mockSession.Object, mockHistoryService.Object, mockSnapshotManager.Object, new Mock<IWorkspaceContext>().Object, new Mock<ISettingsManager>().Object, () => new Mock<IReviewWindowService>().Object, new Mock<IToolApprovalService>().Object, new Mock<ISkillPromptExpander>().Object);

            var req = new LMLocal.Models.ExecutePromptRequest { Prompt = "hello", IncludeContent = true, AdditionalPrompt = "add", ModelId = "m1" };
            var json = req.ToJson();


            await bridge.ExecutePromptAsync(json).ConfigureAwait(false);


            mockActiveDoc.Verify(a => a.GetActiveDocumentInfoAsync(It.IsAny<CancellationToken>()), Times.Once);
            mockSession.Verify(s => s.TryStartSessionAsync(It.IsAny<GenerateStreamContext>(), It.IsAny<Func<SessionMessage, Task>>(), It.IsAny<CancellationToken>()), Times.Once);

            Assert.That(capturedContext, Is.Not.Null);
            Assert.That(capturedContext.Prompt, Is.EqualTo("hello"));
            Assert.That(capturedContext.ActiveDocumentContent, Is.EqualTo("````csharp\n// file: src/Foo.cs\nfile content\n````"));
            Assert.That(capturedContext.AdditionalPrompt, Is.EqualTo("add"));
            Assert.That(capturedContext.ModelId, Is.EqualTo("m1"));
        }


        [Test]
        public async Task ResetAndStop_InvokeSessionManager()
        {
            var mockScript = new Mock<IWebViewScriptExecutor>();
            var mockActiveDoc = new Mock<IGetActiveDocument>();
            var mockSession = new Mock<ISessionManager>();
            var mockHistoryService = new Mock<IChatHistoryService>();
            var mockSnapshotManager = new Mock<ISnapshotManager>();


            mockSession.SetupGet(s => s.IsSessionRunning).Returns(false);
            mockHistoryService.Setup(h => h.ResetHistoryAsync("none")).ReturnsAsync(true);

            var bridge = new WebViewBridge(mockScript.Object, mockActiveDoc.Object, mockSession.Object, mockHistoryService.Object, mockSnapshotManager.Object, new Mock<IWorkspaceContext>().Object, new Mock<ISettingsManager>().Object, () => new Mock<IReviewWindowService>().Object, new Mock<IToolApprovalService>().Object, new Mock<ISkillPromptExpander>().Object);

            var reset = await bridge.ResetHistoryWithActionAsync("none").ConfigureAwait(false);
            Assert.That(reset, Is.True);
            mockHistoryService.Verify(h => h.ResetHistoryAsync("none"), Times.Once);

            await bridge.StopExecutionAsync().ConfigureAwait(false);
            mockSession.Verify(s => s.TryStopSession(), Times.Once);
        }

        [Test]
        public async Task StopExecutionAsync_StopsTheSessionAndCancelsTheSummarize()
        {
            var mockSession = new Mock<ISessionManager>();
            var mockHistoryService = new Mock<IChatHistoryService>();

            var bridge = new WebViewBridge(new Mock<IWebViewScriptExecutor>().Object, new Mock<IGetActiveDocument>().Object, mockSession.Object,
                mockHistoryService.Object, new Mock<ISnapshotManager>().Object, new Mock<IWorkspaceContext>().Object, new Mock<ISettingsManager>().Object,
                () => new Mock<IReviewWindowService>().Object, new Mock<IToolApprovalService>().Object, new Mock<ISkillPromptExpander>().Object);

            await bridge.StopExecutionAsync().ConfigureAwait(false);

            mockSession.Verify(s => s.TryStopSession(), Times.Once);
            mockHistoryService.Verify(h => h.CancelSummarize(), Times.Once, "Stop during the manual summarize has no session to stop");
        }


        [Test]
        public async Task ResetHistoryWithAction_DelegatesToHistoryService()
        {
            var mockScript = new Mock<IWebViewScriptExecutor>();
            var mockActiveDoc = new Mock<IGetActiveDocument>();
            var mockSession = new Mock<ISessionManager>();
            var mockHistoryService = new Mock<IChatHistoryService>();
            var mockSnapshotManager = new Mock<ISnapshotManager>();


            mockSession.SetupGet(s => s.IsSessionRunning).Returns(false);
            mockHistoryService.Setup(h => h.ResetHistoryAsync("last-prompt")).ReturnsAsync(true);

            var bridge = new WebViewBridge(mockScript.Object, mockActiveDoc.Object, mockSession.Object, mockHistoryService.Object, mockSnapshotManager.Object, new Mock<IWorkspaceContext>().Object, new Mock<ISettingsManager>().Object, () => new Mock<IReviewWindowService>().Object, new Mock<IToolApprovalService>().Object, new Mock<ISkillPromptExpander>().Object);

            var reset = await bridge.ResetHistoryWithActionAsync("last-prompt").ConfigureAwait(false);

            Assert.That(reset, Is.True);
            mockHistoryService.Verify(h => h.ResetHistoryAsync("last-prompt"), Times.Once);
        }


        [Test]
        public async Task SummarizeAndCompact_DelegatesToHistoryService_AndReturnsJson()
        {
            var mockScript = new Mock<IWebViewScriptExecutor>();
            var mockActiveDoc = new Mock<IGetActiveDocument>();
            var mockSession = new Mock<ISessionManager>();
            var mockHistoryService = new Mock<IChatHistoryService>();
            var mockSnapshotManager = new Mock<ISnapshotManager>();


            mockHistoryService.Setup(h => h.SummarizeAndCompactAsync("model1")).ReturnsAsync(new SummarizeOutcome(
                true,
                new TokenUsageMetadata { PromptTokens = 1781, CompletionTokens = 2330, TotalTokens = 4111, ReasoningTokens = 1110, CachedTokens = 1536 },
                20000));

            var bridge = new WebViewBridge(mockScript.Object, mockActiveDoc.Object, mockSession.Object, mockHistoryService.Object, mockSnapshotManager.Object, new Mock<IWorkspaceContext>().Object, new Mock<ISettingsManager>().Object, () => new Mock<IReviewWindowService>().Object, new Mock<IToolApprovalService>().Object, new Mock<ISkillPromptExpander>().Object);

            var result = await bridge.SummarizeAndCompactAsync("model1").ConfigureAwait(false);

            var json = Newtonsoft.Json.Linq.JObject.Parse(result);
            Assert.That((bool)json["success"], Is.True);
            Assert.That((int?)json["totalTokens"], Is.EqualTo(4111));
            Assert.That((int?)json["reasoningTokens"], Is.EqualTo(1110));
            Assert.That((int?)json["cachedTokens"], Is.EqualTo(1536));
            Assert.That((long?)json["durationMs"], Is.EqualTo(20000));
            mockHistoryService.Verify(h => h.SummarizeAndCompactAsync("model1"), Times.Once);
        }

        [Test]
        public async Task SummarizeAndCompact_FailedOutcome_ReportsNoTokens()
        {
            var mockHistoryService = new Mock<IChatHistoryService>();
            mockHistoryService.Setup(h => h.SummarizeAndCompactAsync("model1")).ReturnsAsync(SummarizeOutcome.Failed);

            var bridge = new WebViewBridge(new Mock<IWebViewScriptExecutor>().Object, new Mock<IGetActiveDocument>().Object, new Mock<ISessionManager>().Object,
                mockHistoryService.Object, new Mock<ISnapshotManager>().Object, new Mock<IWorkspaceContext>().Object, new Mock<ISettingsManager>().Object,
                () => new Mock<IReviewWindowService>().Object, new Mock<IToolApprovalService>().Object, new Mock<ISkillPromptExpander>().Object);

            var result = await bridge.SummarizeAndCompactAsync("model1").ConfigureAwait(false);

            var json = Newtonsoft.Json.Linq.JObject.Parse(result);
            Assert.That((bool)json["success"], Is.False);
            Assert.That(json["totalTokens"], Is.Null, "a failed summary has no statistics line");
            Assert.That((long?)json["durationMs"], Is.EqualTo(0));
        }

        [TestCase(ReviewModes.Combined, false)]
        [TestCase(ReviewModes.CombinedChanges, true)]
        public async Task ReviewAllFiles_CombinedMode_OpensTheReviewWindow(string mode, bool changesOnly)
        {
            var settings = new Mock<ISettingsManager>();
            settings.Setup(s => s.Current).Returns(new AppSettings { ReviewMode = mode });
            var reviewWindow = new Mock<IReviewWindowService>();
            var snapshotManager = new Mock<ISnapshotManager>();

            var bridge = new WebViewBridge(new Mock<IWebViewScriptExecutor>().Object, new Mock<IGetActiveDocument>().Object, new Mock<ISessionManager>().Object,
                new Mock<IChatHistoryService>().Object, snapshotManager.Object, new Mock<IWorkspaceContext>().Object, settings.Object, () => reviewWindow.Object, new Mock<IToolApprovalService>().Object, new Mock<ISkillPromptExpander>().Object);

            var result = await bridge.ReviewAllFilesAsync("[\"a.cs\",\"b.cs\"]").ConfigureAwait(false);

            Assert.That(result, Is.True);
            reviewWindow.Verify(w => w.ShowAsync(changesOnly, null), Times.Once);
            snapshotManager.Verify(s => s.GetFilePathsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never, "the combined window replaces the per-file compare tabs");
        }

        [TestCase(ReviewModes.Combined, false)]
        [TestCase(ReviewModes.CombinedChanges, true)]
        public async Task ReviewFile_CombinedMode_OpensTheReviewWindowForThatFile(string mode, bool changesOnly)
        {
            var settings = new Mock<ISettingsManager>();
            settings.Setup(s => s.Current).Returns(new AppSettings { ReviewMode = mode });
            var reviewWindow = new Mock<IReviewWindowService>();
            var snapshotManager = new Mock<ISnapshotManager>();

            var bridge = new WebViewBridge(new Mock<IWebViewScriptExecutor>().Object, new Mock<IGetActiveDocument>().Object, new Mock<ISessionManager>().Object,
                new Mock<IChatHistoryService>().Object, snapshotManager.Object, new Mock<IWorkspaceContext>().Object, settings.Object, () => reviewWindow.Object, new Mock<IToolApprovalService>().Object, new Mock<ISkillPromptExpander>().Object);

            var result = await bridge.ReviewFileAsync("src\\a.cs").ConfigureAwait(false);

            Assert.That(result, Is.True);
            reviewWindow.Verify(w => w.ShowAsync(changesOnly, "src\\a.cs"), Times.Once);
            snapshotManager.Verify(s => s.GetFilePathsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never, "the combined window replaces the compare tab");
        }

        [Test]
        public async Task ReviewAllFiles_EmptyList_DoesNotOpenTheReviewWindow()
        {
            var settings = new Mock<ISettingsManager>();
            settings.Setup(s => s.Current).Returns(new AppSettings { ReviewMode = ReviewModes.Combined });
            var reviewWindow = new Mock<IReviewWindowService>();

            var bridge = new WebViewBridge(new Mock<IWebViewScriptExecutor>().Object, new Mock<IGetActiveDocument>().Object, new Mock<ISessionManager>().Object,
                new Mock<IChatHistoryService>().Object, new Mock<ISnapshotManager>().Object, new Mock<IWorkspaceContext>().Object, settings.Object, () => reviewWindow.Object, new Mock<IToolApprovalService>().Object, new Mock<ISkillPromptExpander>().Object);

            var result = await bridge.ReviewAllFilesAsync("[]").ConfigureAwait(false);

            Assert.That(result, Is.False);
            reviewWindow.Verify(w => w.ShowAsync(It.IsAny<bool>(), It.IsAny<string>()), Times.Never);
        }

        [TestCase("once", "Once")]
        [TestCase("session", "Session")]
        [TestCase("always", "Always")]
        [TestCase("deny", "Deny")]
        [TestCase(" ALWAYS ", "Always")]
        public async Task ResolveToolApproval_KnownDecision_ReachesTheService(string decision, string expectedDecision)
        {
            var expected = (ToolApprovalDecision)Enum.Parse(typeof(ToolApprovalDecision), expectedDecision);
            var approval = new Mock<IToolApprovalService>();
            approval.Setup(a => a.Resolve("ui_7", expected)).Returns(true);

            var bridge = new WebViewBridge(new Mock<IWebViewScriptExecutor>().Object, new Mock<IGetActiveDocument>().Object, new Mock<ISessionManager>().Object,
                new Mock<IChatHistoryService>().Object, new Mock<ISnapshotManager>().Object, new Mock<IWorkspaceContext>().Object, new Mock<ISettingsManager>().Object, () => new Mock<IReviewWindowService>().Object,
                approval.Object, new Mock<ISkillPromptExpander>().Object);

            Assert.That(await bridge.ResolveToolApprovalAsync("ui_7", decision).ConfigureAwait(false), Is.True);
            approval.Verify(a => a.Resolve("ui_7", expected), Times.Once);
        }

        [Test]
        public async Task ResolveToolApproval_UnknownDecision_IsRefusedWithoutAskingTheService()
        {
            var approval = new Mock<IToolApprovalService>();

            var bridge = new WebViewBridge(new Mock<IWebViewScriptExecutor>().Object, new Mock<IGetActiveDocument>().Object, new Mock<ISessionManager>().Object,
                new Mock<IChatHistoryService>().Object, new Mock<ISnapshotManager>().Object, new Mock<IWorkspaceContext>().Object, new Mock<ISettingsManager>().Object, () => new Mock<IReviewWindowService>().Object,
                approval.Object, new Mock<ISkillPromptExpander>().Object);

            Assert.That(await bridge.ResolveToolApprovalAsync("ui_1", "sure").ConfigureAwait(false), Is.False);
            Assert.That(await bridge.ResolveToolApprovalAsync("ui_1", null).ConfigureAwait(false), Is.False);

            approval.Verify(a => a.Resolve(It.IsAny<string>(), It.IsAny<ToolApprovalDecision>()), Times.Never);
        }
    }
}
