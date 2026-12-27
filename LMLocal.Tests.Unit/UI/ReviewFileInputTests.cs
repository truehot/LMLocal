using LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.UI
{
    /// <summary>What a rebuild of the review window may keep, also after switching between two copies of one repository.</summary>
    [TestFixture]
    public class ReviewFileInputTests
    {
        private const string Signature = "10:1|12:2";

        [Test]
        public void SameFile_IsUpToDateAndSharesItsCard()
        {
            ReviewFileInput known = Input(@"C:\A\src\a.cs", @"C:\snapshots\A\1.bak");

            Assert.That(known.IsUpToDate(known.Change, @"C:\snapshots\a\1.bak", @"c:\A\src\a.cs", Signature), Is.True, "paths are compared without case");
            Assert.That(ReviewFileInput.CanShareCard(known, Input(@"C:\A\src\a.cs", @"C:\snapshots\A\1.bak")), Is.True);
        }

        [Test]
        public void SameFileOfAnotherCopyOfTheRepository_IsReadAgainAndGetsItsOwnCard()
        {
            ReviewFileInput known = Input(@"C:\A\src\a.cs", @"C:\snapshots\A\1.bak");
            ReviewFileInput other = Input(@"C:\B\src\a.cs", @"C:\snapshots\B\1.bak");

            Assert.That(known.IsUpToDate(other.Change, other.LeftPath, other.FullPath, Signature), Is.False);
            Assert.That(ReviewFileInput.CanShareCard(known, other), Is.False, "the viewer and the buttons of the card belong to the file in A");
        }

        [Test]
        public void NewBackupOfTheSameFile_IsReadAgainButKeepsTheCard()
        {
            ReviewFileInput known = Input(@"C:\A\src\a.cs", @"C:\snapshots\A\1.bak");
            ReviewFileInput next = Input(@"C:\A\src\a.cs", @"C:\snapshots\A\2.bak");

            Assert.That(known.IsUpToDate(next.Change, next.LeftPath, next.FullPath, Signature), Is.False);
            Assert.That(ReviewFileInput.CanShareCard(known, next), Is.True, "both texts are the same");
        }

        [Test]
        public void ChangedSignatureStatusOrAFailedRead_IsReadAgain()
        {
            ReviewFileInput known = Input(@"C:\A\a.cs", @"C:\snapshots\1.bak");
            var deleted = new SnapshotFileChange { RelativePath = known.Change.RelativePath, Status = "deleted" };

            Assert.That(known.IsUpToDate(known.Change, known.LeftPath, known.FullPath, "10:1|13:3"), Is.False);
            Assert.That(known.IsUpToDate(deleted, known.LeftPath, known.FullPath, Signature), Is.False);

            known.ReadFailed = true;
            Assert.That(known.IsUpToDate(known.Change, known.LeftPath, known.FullPath, Signature), Is.False);
        }

        private static ReviewFileInput Input(string fullPath, string leftPath)
        {
            return new ReviewFileInput
            {
                Change = new SnapshotFileChange { RelativePath = "src/a.cs", Status = "modified" },
                Key = @"src\a.cs",
                LeftPath = leftPath,
                FullPath = fullPath,
                Signature = Signature,
                ContentHash = "same text"
            };
        }
    }
}
