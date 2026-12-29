using System.IO;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common
{
    /// <summary>Relative project paths shown in the solution overview.</summary>
    [TestFixture]
    public class SolutionInspectorTests
    {
        [Test]
        public void GetRelativePath_FileInTheRoot_IsTheFileName()
        {
            string relative = SolutionInspector.GetRelativePath(@"C:\dev\project", @"C:\dev\project\app.vcxproj");

            Assert.That(relative, Is.EqualTo("app.vcxproj"));
        }

        [Test]
        public void GetRelativePath_FileInNestedFolder_KeepsTheFolder()
        {
            string relative = SolutionInspector.GetRelativePath(@"C:\dev\project", @"C:\dev\project\build\app.vcxproj");

            Assert.That(relative, Is.EqualTo(Path.Combine("build", "app.vcxproj")));
        }

        [Test]
        public void GetRelativePath_RootItself_IsADot()
        {
            string relative = SolutionInspector.GetRelativePath(@"C:\dev\project", @"C:\dev\project");

            Assert.That(relative, Is.EqualTo("."));
        }

        [Test]
        public void GetRelativePath_FileOnAnotherDrive_StaysAbsolute()
        {
            string relative = SolutionInspector.GetRelativePath(@"C:\dev\project", @"D:\other\app.vcxproj");

            Assert.That(relative, Is.EqualTo(@"D:\other\app.vcxproj"));
        }

        [Test]
        public void GetRelativePath_DriveRootBase_KeepsTheRestOfThePath()
        {
            string relative = SolutionInspector.GetRelativePath(@"D:\", @"D:\src\calc.cpp");

            Assert.That(relative, Is.EqualTo(Path.Combine("src", "calc.cpp")));
        }

        [Test]
        public void GetRelativePath_NeighbourFolderWithASimilarName_StaysAbsolute()
        {
            string relative = SolutionInspector.GetRelativePath(@"C:\dev\project", @"C:\dev\project2\app.vcxproj");

            Assert.That(relative, Is.EqualTo(@"C:\dev\project2\app.vcxproj"));
        }
    }
}
