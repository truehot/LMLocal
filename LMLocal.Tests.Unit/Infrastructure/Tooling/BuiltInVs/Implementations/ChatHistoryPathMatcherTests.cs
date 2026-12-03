using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.ChatHistory;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    [TestFixture]
    public class ChatHistoryPathMatcherTests
    {
        [Test]
        public void SameFile_SamePathDifferentCaseAndSlashes_IsTrue()
        {
            Assert.That(ChatHistoryPathMatcher.SameFile("src\\App.cs", "SRC/app.CS"), Is.True);
        }

        [Test]
        public void SameFile_BareNameMatchesThePathTail()
        {
            Assert.That(ChatHistoryPathMatcher.SameFile("App.cs", "LMLocal/src/App.cs"), Is.True);
            Assert.That(ChatHistoryPathMatcher.SameFile("LMLocal/src/App.cs", "App.cs"), Is.True);
        }

        [Test]
        public void SameFile_FolderTailMatches()
        {
            Assert.That(ChatHistoryPathMatcher.SameFile("css/app.css", "LMLocal/Resources/css/app.css"), Is.True);
        }

        [Test]
        public void SameFile_BareNameDoesNotMatchInsideASegment()
        {
            Assert.That(ChatHistoryPathMatcher.SameFile("Foo.cs", "src/MyFoo.cs"), Is.False);
        }

        [Test]
        public void SameFile_DifferentFiles_IsFalse()
        {
            Assert.That(ChatHistoryPathMatcher.SameFile("src/App.cs", "src/App2.cs"), Is.False);
        }

        [Test]
        public void SameFile_EmptyOrNull_IsFalse()
        {
            Assert.That(ChatHistoryPathMatcher.SameFile(null, "App.cs"), Is.False);
            Assert.That(ChatHistoryPathMatcher.SameFile("App.cs", null), Is.False);
            Assert.That(ChatHistoryPathMatcher.SameFile("", "App.cs"), Is.False);
        }

        [Test]
        public void IsBareName_TrueOnlyWithoutFolders()
        {
            Assert.That(ChatHistoryPathMatcher.IsBareName("App.cs"), Is.True);
            Assert.That(ChatHistoryPathMatcher.IsBareName("src/App.cs"), Is.False);
            Assert.That(ChatHistoryPathMatcher.IsBareName("src\\App.cs"), Is.False);
            Assert.That(ChatHistoryPathMatcher.IsBareName(""), Is.False);
            Assert.That(ChatHistoryPathMatcher.IsBareName(null), Is.False);
        }

        [Test]
        public void Words_SplitCamelCaseFoldersAndExtensions()
        {
            var words = ChatHistoryPathMatcher.Words("LMLocal/Infrastructure/ChatHistoryScorer.cs");

            Assert.That(words, Is.EqualTo(new[] { "lm", "local", "infrastructure", "chat", "history", "scorer", "cs" }));
        }

        [Test]
        public void Words_SplitDotsUnderscoresAndDashes()
        {
            var words = ChatHistoryPathMatcher.Words("Docs/search-chat-history-files_map.md");

            Assert.That(words, Is.EqualTo(new[] { "docs", "search", "chat", "history", "files", "map", "md" }));
        }

        [Test]
        public void Words_EmptyPath_IsEmpty()
        {
            Assert.That(ChatHistoryPathMatcher.Words(""), Is.Empty);
            Assert.That(ChatHistoryPathMatcher.Words(null), Is.Empty);
        }
    }
}
