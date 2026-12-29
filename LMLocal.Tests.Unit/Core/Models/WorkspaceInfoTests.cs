using LMLocal.Core.Models;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Core.Models
{
    [TestFixture]
    public class WorkspaceInfoTests
    {
        [TestCase(@"D:\", @"D:\")]
        [TestCase(@"D:", @"D:\")]
        [TestCase(@"D:\Work\", @"D:\Work")]
        [TestCase(@"D:\Work", @"D:\Work")]
        [TestCase(@"\\server\share\", @"\\server\share")]
        public void RootDirectory_LosesTheTrailingSeparator_ExceptForADriveRoot(string directory, string expected)
        {
            Assert.That(WorkspaceInfo.Solution(directory, @"D:\App.sln").RootDirectory, Is.EqualTo(expected));
            Assert.That(WorkspaceInfo.Folder(directory).RootDirectory, Is.EqualTo(expected));
        }

        [Test]
        public void Folder_HasNoSolutionFile()
        {
            WorkspaceInfo folder = WorkspaceInfo.Folder(@"D:\Work");

            Assert.That(folder.IsOpen, Is.True);
            Assert.That(folder.SolutionFile, Is.Null);
        }

        [Test]
        public void SolutionDirectory_SolutionInTheRoot_IsTheRoot()
        {
            Assert.That(WorkspaceInfo.Solution(@"D:\Work", @"D:\Work\App.sln").SolutionDirectory, Is.EqualTo(@"D:\Work"));
        }

        [Test]
        public void SolutionDirectory_SolutionInANestedFolder_IsTheFolderOfTheSolutionFile()
        {
            WorkspaceInfo workspace = WorkspaceInfo.Solution(@"D:\Work", @"D:\Work\build\App.sln");

            Assert.That(workspace.RootDirectory, Is.EqualTo(@"D:\Work"));
            Assert.That(workspace.SolutionDirectory, Is.EqualTo(@"D:\Work\build"));
        }

        [Test]
        public void SolutionDirectory_SolutionInADriveRoot_IsTheDriveRoot()
        {
            Assert.That(WorkspaceInfo.Solution(@"D:\", @"D:\App.sln").SolutionDirectory, Is.EqualTo(@"D:\"));
        }

        [Test]
        public void SolutionDirectory_OpenFolder_IsTheRoot()
        {
            Assert.That(WorkspaceInfo.Folder(@"D:\Work").SolutionDirectory, Is.EqualTo(@"D:\Work"));
        }

        [Test]
        public void SolutionDirectory_NothingOpen_IsNull()
        {
            Assert.That(WorkspaceInfo.None.SolutionDirectory, Is.Null);
        }

        [Test]
        public void None_IsNotOpen()
        {
            Assert.That(WorkspaceInfo.None.IsOpen, Is.False);
            Assert.That(WorkspaceInfo.None.RootDirectory, Is.Null);
        }

        [Test]
        public void OpeningTheSameFolderAgain_GivesAnotherObject()
        {
            Assert.That(WorkspaceInfo.Folder(@"D:\Work"), Is.Not.SameAs(WorkspaceInfo.Folder(@"D:\Work")));
        }
    }
}
