using System;
using System.IO;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.NodeJs;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.NodeJs
{
    /// <summary>Search and session cache of <see cref="TypeScriptToolLocator"/>.</summary>
    [TestFixture]
    public class TypeScriptToolLocatorTests
    {
        private string _root;
        private string _ideDirectory;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "lmlocal_ts_locator_" + Guid.NewGuid().ToString("N"));
            _ideDirectory = Path.Combine(_root, "Common7", "IDE");
            Directory.CreateDirectory(_ideDirectory);
        }

        [TearDown]
        public void TearDown()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
            catch (Exception) { }
        }

        [Test]
        public void TryLocate_BothFiles_AreFoundNextToTheIde()
        {
            string tsServer = CreateFile(Path.Combine(_ideDirectory, @"CommonExtensions\Microsoft\TSServer\tsserver.js"));
            string node = CreateFile(Path.Combine(_root, @"MSBuild\Microsoft\VisualStudio\NodeJs\node.exe"));

            var locator = new TypeScriptToolLocator(() => new[] { _ideDirectory });

            Assert.That(locator.TryLocate(out string nodePath, out string tsServerPath), Is.True);
            Assert.That(nodePath, Is.EqualTo(node));
            Assert.That(tsServerPath, Is.EqualTo(tsServer));
        }

        [Test]
        public void TryLocate_MissingNode_ReturnsFalse()
        {
            CreateFile(Path.Combine(_ideDirectory, @"CommonExtensions\Microsoft\TSServer\tsserver.js"));

            var locator = new TypeScriptToolLocator(() => new[] { _ideDirectory });

            Assert.That(locator.TryLocate(out string nodePath, out string tsServerPath), Is.False);
            Assert.That(nodePath, Is.Null);
            Assert.That(tsServerPath, Is.Null);
        }

        [Test]
        public void TryLocate_MissingTsServer_ReturnsFalse()
        {
            CreateFile(Path.Combine(_root, @"MSBuild\Microsoft\VisualStudio\NodeJs\node.exe"));

            var locator = new TypeScriptToolLocator(() => new[] { _ideDirectory });

            Assert.That(locator.TryLocate(out _, out _), Is.False);
        }

        [Test]
        public void TryLocate_SecondCall_DoesNotSearchAgain()
        {
            int searches = 0;
            var locator = new TypeScriptToolLocator(() =>
            {
                searches++;
                return new[] { _ideDirectory };
            });

            Assert.That(locator.TryLocate(out _, out _), Is.False);

            CreateFile(Path.Combine(_ideDirectory, @"CommonExtensions\Microsoft\TSServer\tsserver.js"));
            CreateFile(Path.Combine(_root, @"MSBuild\Microsoft\VisualStudio\NodeJs\node.exe"));

            Assert.That(locator.TryLocate(out _, out _), Is.False, "the negative answer is kept until Visual Studio restarts");
            Assert.That(searches, Is.EqualTo(1));
        }

        private string CreateFile(string path)
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            File.WriteAllText(path, string.Empty);
            return path;
        }
    }
}
