using NUnit.Framework;

namespace LMLocal.Tests.Unit.UI
{
    /// <summary>Closing the review window: only this window's own Accept/Discard may close an empty review.</summary>
    [TestFixture]
    public class ReviewWindowCloseTests
    {
        [Test]
        public void ShouldClose_OwnAction_LastFileRemoved_Closes()
        {
            Assert.That(ReviewWindowClosePolicy.ShouldClose(ownAction: true, fileCount: 0), Is.True);
        }

        [Test]
        public void ShouldClose_OwnAction_FilesLeft_StaysOpen()
        {
            Assert.That(ReviewWindowClosePolicy.ShouldClose(ownAction: true, fileCount: 1), Is.False);
        }

        [Test]
        public void ShouldClose_ChangesMadeElsewhere_Empty_StaysOpen()
        {
            Assert.That(ReviewWindowClosePolicy.ShouldClose(ownAction: false, fileCount: 0), Is.False);
        }
    }
}
