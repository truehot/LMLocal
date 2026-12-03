using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Snapshot
{
    [TestFixture]
    public class ToolRoundSnapshotsTests
    {
        private Mock<ISnapshotManager> _snapshotManager;
        private ToolRoundSnapshots _snapshots;

        [SetUp]
        public void SetUp()
        {
            _snapshotManager = new Mock<ISnapshotManager>();
            _snapshots = new ToolRoundSnapshots(_snapshotManager.Object);
        }

        [Test]
        public async Task BeginBatchAsync_DelegatesToTheSnapshotManager()
        {
            var token = new CancellationTokenSource().Token;

            await _snapshots.BeginBatchAsync(token).ConfigureAwait(false);

            _snapshotManager.Verify(m => m.BeginBatchAsync(token), Times.Once);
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
