using LMLocal.Core.Common;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Core.Common
{
    /// <summary>
    /// Folders written by Python tooling (type checkers, tox environments) are noise for the model and must be pruned.
    /// </summary>
    [TestFixture]
    public class SourceFileFilterPythonTests
    {
        [TestCase(@"src\.mypy_cache\x.py")]
        [TestCase(@"src\.ruff_cache\x.py")]
        [TestCase(@"src\.tox\py311\x.py")]
        [TestCase(@"src\.nox\py311\x.py")]
        [TestCase(@"src\__pycache__\x.py")]
        [TestCase(@"src\.venv\Lib\site-packages\x.py")]
        public void ShouldExcludePath_PythonToolFolders_AreExcluded(string path)
        {
            Assert.That(SourceFileFilter.ShouldExcludePath(path), Is.True);
        }

        [Test]
        public void ShouldExcludePath_OrdinarySourceFolder_IsKept()
        {
            Assert.That(SourceFileFilter.ShouldExcludePath(@"src\package\app.py"), Is.False);
        }

        [Test]
        public void IsExcludedFile_CompiledPythonFiles_AreExcluded()
        {
            Assert.That(SourceFileFilter.IsExcludedFile("app.pyc"), Is.True);
            Assert.That(SourceFileFilter.IsExcludedFile("app.pyo"), Is.True);
            Assert.That(SourceFileFilter.IsExcludedFile("app.py"), Is.False);
        }
    }
}
