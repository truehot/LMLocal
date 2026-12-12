using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    [TestFixture]
    public class ListDirectoryTests
    {
        private string _root;
        private string _solutionDir;
        private ListDirectory _tool;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "ListDirectoryTests", Guid.NewGuid().ToString());
            _solutionDir = Path.Combine(_root, "Solution");
            Directory.CreateDirectory(_solutionDir);

            var vsMock = new Mock<IVsDependencies>();
            vsMock.Setup(v => v.IsSolutionOpen).Returns(true);
            vsMock.Setup(v => v.GetSolutionDirectory()).Returns(_solutionDir);

            _tool = new ListDirectory(vsMock.Object, new PathResolver(), new DefaultFileSystem());
        }

        [TearDown]
        public void TearDown()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch { }
        }

        private void CreateFile(string relativePath)
        {
            string full = Path.Combine(_solutionDir, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            File.WriteAllText(full, "x");
        }

        private static Dictionary<string, object> Parameters(string directoryPath)
        {
            return new Dictionary<string, object> { ["directory_path"] = directoryPath };
        }

        [Test]
        public async Task ExecuteAsync_FolderWithoutFirstSegment_IsReplacedWithNote()
        {
            CreateFile(@"LMLocal\Infrastructure\VisualStudio\FileContextProvider.cs");

            var response = await _tool.ExecuteAsync(Parameters("Infrastructure/VisualStudio")) as ListDirectory.DirectoryContentsResponse;

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(response.DirectoryPath, Is.EqualTo(@"LMLocal\Infrastructure\VisualStudio").IgnoreCase);
            Assert.That(response.Warning, Does.Contain("the only folder whose path ends with it"));
            Assert.That(response.Entries.Count, Is.EqualTo(1));
        }

        [Test]
        public async Task ExecuteAsync_FileInsteadOfFolder_Fails()
        {
            CreateFile(@"LMLocal\a.cs");

            var response = await _tool.ExecuteAsync(Parameters(@"LMLocal\a.cs")) as ListDirectory.DirectoryContentsResponse;

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Is.EqualTo("Folder not found: 'LMLocal\\a.cs'. It is a file."));
        }

        [Test]
        public async Task ExecuteAsync_EmptyPath_ListsTheSolutionRoot()
        {
            CreateFile(@"LMLocal\a.cs");

            var response = await _tool.ExecuteAsync(Parameters("")) as ListDirectory.DirectoryContentsResponse;

            Assert.That(response.Success, Is.True, response.ErrorMessage);
            Assert.That(response.DirectoryPath, Is.EqualTo("."));
            Assert.That(response.Entries.Exists(e => e.Name == "LMLocal" && e.Type == "directory"), Is.True);
        }

        [Test]
        public async Task ExecuteAsync_FolderOutsideSolution_Fails()
        {
            Directory.CreateDirectory(Path.Combine(_root, "Outside"));

            var response = await _tool.ExecuteAsync(Parameters(Path.Combine(_root, "Outside"))) as ListDirectory.DirectoryContentsResponse;

            Assert.That(response.Success, Is.False);
            Assert.That(response.ErrorMessage, Does.Contain("outside the solution directory"));
        }
    }
}
