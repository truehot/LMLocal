using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Infrastructure.ChatSession;
using LMLocal.Infrastructure.SubAgents;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.ChatSession
{
    [TestFixture]
    public class SessionResetterTests
    {
        [Test]
        public async Task ResetForNewSessionAsync_ResetsTodoListSearchCacheAndSubAgents_InThatOrder()
        {
            var calls = new List<string>();

            var todoTool = new Mock<ITodoTool>();
            todoTool.Setup(t => t.Reset()).Callback(() => calls.Add("todo"));

            var searchCache = new Mock<ISearchResultCache>();
            searchCache.Setup(c => c.Clear()).Callback(() => calls.Add("search"));

            var subAgents = new Mock<ISubAgentsConfigManager>();
            subAgents
                .Setup(c => c.RefreshAsync(It.IsAny<CancellationToken>()))
                .Callback(() => calls.Add("subagents"))
                .Returns(Task.CompletedTask);

            await new SessionResetter(todoTool.Object, searchCache.Object, subAgents.Object)
                .ResetForNewSessionAsync(CancellationToken.None).ConfigureAwait(false);

            Assert.That(calls, Is.EqualTo(new[] { "todo", "search", "subagents" }));
        }

        [Test]
        public async Task ResetForNewSessionAsync_PassesTheSessionTokenToTheSubAgentsRefresh()
        {
            var cts = new CancellationTokenSource();
            var subAgents = new Mock<ISubAgentsConfigManager>();
            subAgents.Setup(c => c.RefreshAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

            await new SessionResetter(new Mock<ITodoTool>().Object, new Mock<ISearchResultCache>().Object, subAgents.Object)
                .ResetForNewSessionAsync(cts.Token).ConfigureAwait(false);

            subAgents.Verify(c => c.RefreshAsync(cts.Token), Times.Once);
        }

        [Test]
        public void ResetForNewSessionAsync_FailingRefresh_Propagates()
        {
            var subAgents = new Mock<ISubAgentsConfigManager>();
            subAgents
                .Setup(c => c.RefreshAsync(It.IsAny<CancellationToken>()))
                .Returns(Task.FromException(new InvalidOperationException("refresh failed")));

            var resetter = new SessionResetter(
                new Mock<ITodoTool>().Object,
                new Mock<ISearchResultCache>().Object,
                subAgents.Object);

            Assert.ThrowsAsync<InvalidOperationException>(
                async () => await resetter.ResetForNewSessionAsync(CancellationToken.None).ConfigureAwait(false));
        }
    }
}
