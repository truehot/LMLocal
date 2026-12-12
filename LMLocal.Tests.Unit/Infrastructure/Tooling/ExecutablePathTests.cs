using System;
using System.Collections.Generic;
using System.IO;
using LMLocal.Infrastructure.Tooling;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>
    /// A machine can have several python.exe entries in PATH and the first one is not always usable, so every match is
    /// returned; the single-result lookup keeps its old behaviour.
    /// </summary>
    [TestFixture]
    public class ExecutablePathTests
    {
        private string _originalPath;
        private readonly List<string> _folders = new List<string>();

        [SetUp]
        public void SetUp()
        {
            _originalPath = Environment.GetEnvironmentVariable("PATH");
        }

        [TearDown]
        public void TearDown()
        {
            Environment.SetEnvironmentVariable("PATH", _originalPath);

            foreach (string folder in _folders)
            {
                try
                {
                    if (Directory.Exists(folder))
                        Directory.Delete(folder, true);
                }
                catch (Exception)
                {
                    // A leftover temp folder must not fail the suite.
                }
            }

            _folders.Clear();
        }

        [Test]
        public void FindAllInPath_ReturnsEveryMatchInPathOrder()
        {
            string first = CreateFolderWithFile("first", "python.exe");
            string second = CreateFolderWithFile("second", "python.exe");
            string empty = CreateFolder("empty");

            Environment.SetEnvironmentVariable("PATH", string.Join(Path.PathSeparator.ToString(), new[] { empty, first, second }));

            IReadOnlyList<string> matches = ExecutablePath.FindAllInPath("python.exe");

            Assert.That(matches, Is.EqualTo(new[] { Path.Combine(first, "python.exe"), Path.Combine(second, "python.exe") }));
        }

        [Test]
        public void FindInPath_ReturnsTheFirstMatch()
        {
            string first = CreateFolderWithFile("first", "ruff.exe");
            string second = CreateFolderWithFile("second", "ruff.exe");

            Environment.SetEnvironmentVariable("PATH", string.Join(Path.PathSeparator.ToString(), new[] { first, second }));

            Assert.That(ExecutablePath.FindInPath("ruff.exe"), Is.EqualTo(Path.Combine(first, "ruff.exe")));
        }

        [Test]
        public void FindAllInPath_SkipsRelativeAndCurrentDirectoryEntries()
        {
            string folder = CreateFolderWithFile("real", "python.exe");

            Environment.SetEnvironmentVariable(
                "PATH", string.Join(Path.PathSeparator.ToString(), new[] { ".", "relative", string.Empty, folder }));

            Assert.That(ExecutablePath.FindAllInPath("python.exe"), Is.EqualTo(new[] { Path.Combine(folder, "python.exe") }));
        }

        [Test]
        public void FindAllInPath_DuplicateEntries_AreReturnedOnce()
        {
            string folder = CreateFolderWithFile("duplicated", "python.exe");

            Environment.SetEnvironmentVariable("PATH", string.Join(Path.PathSeparator.ToString(), new[] { folder, folder }));

            Assert.That(ExecutablePath.FindAllInPath("python.exe").Count, Is.EqualTo(1));
        }

        [Test]
        public void FindAllInPath_MissingFile_IsEmpty()
        {
            string folder = CreateFolder("without-file");
            Environment.SetEnvironmentVariable("PATH", folder);

            Assert.That(ExecutablePath.FindAllInPath("python.exe"), Is.Empty);
            Assert.That(ExecutablePath.FindInPath("python.exe"), Is.Null);
        }

        private string CreateFolder(string name)
        {
            string folder = Path.Combine(Path.GetTempPath(), "lmlocal_execpath_" + Guid.NewGuid().ToString("N"), name);
            Directory.CreateDirectory(folder);
            _folders.Add(folder);
            return folder;
        }

        private string CreateFolderWithFile(string name, string fileName)
        {
            string folder = CreateFolder(name);
            File.WriteAllText(Path.Combine(folder, fileName), string.Empty);
            return folder;
        }
    }
}
