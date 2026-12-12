using NUnit.Framework;

namespace LMLocal.Tests.Unit.UI
{
    /// <summary>Text of the review window "Send to LM Local" item: the selection, else the whole file, as a fenced block with its path.</summary>
    [TestFixture]
    public class ReviewSendTextTests
    {
        private const string FullText = "class Sample\n{\n    void M() { }\n}";
        private const string FullPath = @"C:\src\Sample\Sample.cs";
        private const string RelativePath = @"src\Sample\Sample.cs";

        [Test]
        public void Build_WithSelection_SendsTheSelectionOnly()
        {
            var text = ReviewSendText.Build("    void M() { }", FullText, FullPath, RelativePath);

            Assert.That(text, Does.Contain("    void M() { }"));
            Assert.That(text, Does.Not.Contain("class Sample"));
        }

        [Test]
        public void Build_BlankSelection_SendsTheWholeFile()
        {
            var text = ReviewSendText.Build("  \r\n\t", FullText, FullPath, RelativePath);

            Assert.That(text, Does.Contain("class Sample"));
            Assert.That(text, Does.Contain("void M() { }"));
        }

        [TestCase(null, null)]
        [TestCase("", "")]
        [TestCase("   ", "\r\n")]
        public void Build_NothingToSend_ReturnsNull(string selected, string fullText)
        {
            Assert.That(ReviewSendText.Build(selected, fullText, FullPath, RelativePath), Is.Null);
        }

        [Test]
        public void Build_FileCommentCarriesTheRelativePathAndTheLanguageComesFromTheFullPath()
        {
            var text = ReviewSendText.Build(null, FullText, FullPath, RelativePath);

            Assert.That(text, Does.StartWith("````csharp"));
            Assert.That(text, Does.Contain(@"// file: src\Sample\Sample.cs"));
            Assert.That(text, Does.EndWith("````"));
        }
    }
}
