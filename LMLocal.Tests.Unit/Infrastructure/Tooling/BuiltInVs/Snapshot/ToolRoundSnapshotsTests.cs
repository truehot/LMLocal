using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Snapshot
{
    [TestFixture]
    public class ToolRoundSnapshotsTests
    {
        private Mock<ISnapshotManager> _snapshotManager;
        private Mock<ISettingsManager> _settingsManager;
        private AppSettings _settings;
        private ToolRoundSnapshots _snapshots;

        [SetUp]
        public void SetUp()
        {
            _snapshotManager = new Mock<ISnapshotManager>();
            _settings = new AppSettings();
            _settingsManager = new Mock<ISettingsManager>();
            _settingsManager.Setup(s => s.Current).Returns(() => _settings);
            _snapshots = new ToolRoundSnapshots(_snapshotManager.Object, _settingsManager.Object);
        }

        [Test]
        public async Task BeginBatchAsync_DelegatesToTheSnapshotManager()
        {
            var token = new CancellationTokenSource().Token;

            await _snapshots.BeginBatchAsync("request-1", token).ConfigureAwait(false);

            _snapshotManager.Verify(m => m.BeginBatchAsync("request-1", false, token), Times.Once);
        }

        [Test]
        public async Task BeginBatchAsync_ByDefault_KeepsEveryRequest()
        {
            Assert.That(_settings.KeepChangesMode, Is.EqualTo(KeepChangesModes.Accepted));

            await _snapshots.BeginBatchAsync("request-1", CancellationToken.None).ConfigureAwait(false);

            _snapshotManager.Verify(m => m.BeginBatchAsync("request-1", false, It.IsAny<CancellationToken>()), Times.Once,
                "changes of earlier requests stay discardable until they are accepted");
        }

        [Test]
        public async Task BeginBatchAsync_LastRequestOnly_TellsTheSnapshotManager()
        {
            _settings.KeepChangesMode = KeepChangesModes.LastRequest;

            await _snapshots.BeginBatchAsync("request-1", CancellationToken.None).ConfigureAwait(false);

            _snapshotManager.Verify(m => m.BeginBatchAsync("request-1", true, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public async Task BeginBatchAsync_ReadsTheSettingOnEveryCall()
        {
            await _snapshots.BeginBatchAsync("request-1", CancellationToken.None).ConfigureAwait(false);

            _settings.KeepChangesMode = KeepChangesModes.LastRequest;
            await _snapshots.BeginBatchAsync("request-2", CancellationToken.None).ConfigureAwait(false);

            _settings.KeepChangesMode = KeepChangesModes.Accepted;
            await _snapshots.BeginBatchAsync("request-3", CancellationToken.None).ConfigureAwait(false);

            _snapshotManager.Verify(m => m.BeginBatchAsync("request-1", false, It.IsAny<CancellationToken>()), Times.Once);
            _snapshotManager.Verify(m => m.BeginBatchAsync("request-2", true, It.IsAny<CancellationToken>()), Times.Once);
            _snapshotManager.Verify(m => m.BeginBatchAsync("request-3", false, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public async Task EndBatchAsync_DelegatesToTheSnapshotManager()
        {
            var token = new CancellationTokenSource().Token;

            await _snapshots.EndBatchAsync(token).ConfigureAwait(false);

            _snapshotManager.Verify(m => m.EndBatchAsync(token), Times.Once);
            _snapshotManager.Verify(m => m.CancelBatchAsync(It.IsAny<CancellationToken>()), Times.Never,
                "cancelling the batch would drop the event/manifest update the Changes panel relies on");
        }

        [Test]
        public async Task DiscardReplacedRequestAsync_ByDefault_NeverRollsBack()
        {
            Assert.That(_settings.ReplacedAnswerMode, Is.EqualTo(ReplacedAnswerModes.Keep));

            await _snapshots.DiscardReplacedRequestAsync("replaced-request", CancellationToken.None).ConfigureAwait(false);

            _snapshotManager.Verify(m => m.RollbackRequestAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never,
                "the files of a replaced answer stay as they are by default");
        }

        [Test]
        public async Task DiscardReplacedRequestAsync_DiscardMode_RollsBackTheReplacedRequest()
        {
            _settings.ReplacedAnswerMode = ReplacedAnswerModes.Discard;

            await _snapshots.DiscardReplacedRequestAsync("replaced-request", CancellationToken.None).ConfigureAwait(false);

            _snapshotManager.Verify(m => m.RollbackRequestAsync("replaced-request", It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public async Task DiscardReplacedRequestAsync_ReadsTheSettingOnEveryCall()
        {
            _settings.ReplacedAnswerMode = ReplacedAnswerModes.Discard;
            await _snapshots.DiscardReplacedRequestAsync("first", CancellationToken.None).ConfigureAwait(false);

            _settings.ReplacedAnswerMode = ReplacedAnswerModes.Keep;
            await _snapshots.DiscardReplacedRequestAsync("second", CancellationToken.None).ConfigureAwait(false);

            _snapshotManager.Verify(m => m.RollbackRequestAsync("first", It.IsAny<CancellationToken>()), Times.Once);
            _snapshotManager.Verify(m => m.RollbackRequestAsync("second", It.IsAny<CancellationToken>()), Times.Never);
        }

        [TestCase(null)]
        [TestCase("")]
        public async Task DiscardReplacedRequestAsync_WithoutARequestId_RollsBackNothing(string requestId)
        {
            _settings.ReplacedAnswerMode = ReplacedAnswerModes.Discard;

            await _snapshots.DiscardReplacedRequestAsync(requestId, CancellationToken.None).ConfigureAwait(false);

            _snapshotManager.Verify(m => m.RollbackRequestAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never,
                "a chat of an earlier version does not say which request changed the files");
        }

        [Test]
        public async Task GetChangedFilesAsync_MapsPathAndStatus_AndKeepsTheSnapshotOrder()
        {
            _snapshotManager
                .Setup(m => m.GetChangedFilesWithStatusAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new List<SnapshotFileChange>
                {
                    new SnapshotFileChange { RelativePath = "b.cs", Status = "modified" },
                    new SnapshotFileChange { RelativePath = "a.cs", Status = "created" }
                });

            var changed = await _snapshots.GetChangedFilesAsync().ConfigureAwait(false);

            Assert.That(changed.Count, Is.EqualTo(2));
            Assert.That(changed[0].RelativePath, Is.EqualTo("b.cs"));
            Assert.That(changed[0].Status, Is.EqualTo("modified"));
            Assert.That(changed[1].RelativePath, Is.EqualTo("a.cs"));
            Assert.That(changed[1].Status, Is.EqualTo("created"));
        }

        [Test]
        public async Task GetChangedFilesAsync_DropsNullEntries()
        {
            _snapshotManager
                .Setup(m => m.GetChangedFilesWithStatusAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new List<SnapshotFileChange>
                {
                    new SnapshotFileChange { RelativePath = "a.cs", Status = "modified" },
                    null
                });

            var changed = await _snapshots.GetChangedFilesAsync().ConfigureAwait(false);

            Assert.That(changed.Count, Is.EqualTo(1));
            Assert.That(changed[0].RelativePath, Is.EqualTo("a.cs"));
        }

        [Test]
        public async Task GetChangedFilesAsync_NoSnapshot_ReturnsEmptyList()
        {
            _snapshotManager
                .Setup(m => m.GetChangedFilesWithStatusAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync((IReadOnlyList<SnapshotFileChange>)null);

            var changed = await _snapshots.GetChangedFilesAsync().ConfigureAwait(false);

            Assert.That(changed, Is.Not.Null);
            Assert.That(changed.Count, Is.EqualTo(0));
        }
    }
}
