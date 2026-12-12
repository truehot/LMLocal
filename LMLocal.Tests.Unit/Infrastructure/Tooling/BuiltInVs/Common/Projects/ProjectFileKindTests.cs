using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Projects;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Projects
{
    /// <summary>
    /// A write tool decides from the extension whether Visual Studio may hold an older copy of the file it edits.
    /// </summary>
    [TestFixture]
    public class ProjectFileKindTests
    {
        [TestCase(@"C:\solution\LMLocal.csproj")]
        [TestCase(@"C:\solution\LMLocal.vbproj")]
        [TestCase(@"C:\solution\LMLocal.fsproj")]
        [TestCase(@"C:\solution\LMLocal.vcxproj")]
        [TestCase(@"C:\solution\LMLocal.pyproj")]
        public void Resolve_ProjectFile_IsAProject(string path)
        {
            Assert.That(ProjectFileKinds.Resolve(path), Is.EqualTo(ProjectFileKind.Project));
        }

        [TestCase(@"C:\solution\LMLocal.sln")]
        public void Resolve_SolutionFile_IsASolution(string path)
        {
            Assert.That(ProjectFileKinds.Resolve(path), Is.EqualTo(ProjectFileKind.Solution));
        }

        [TestCase(@"C:\solution\LMLocal.cs")]
        [TestCase(@"C:\solution\Directory.props")]
        [TestCase(@"C:\solution\Directory.targets")]
        [TestCase(@"C:\solution\LMLocal.csproj.user")]
        [TestCase(@"C:\solution\LMLocal.csproj.filters")]
        [TestCase(@"C:\solution\noextension")]
        [TestCase(@"")]
        public void Resolve_OtherFile_IsNotAProject(string path)
        {
            Assert.That(ProjectFileKinds.Resolve(path), Is.EqualTo(ProjectFileKind.None));
        }

        [Test]
        public void Resolve_NullPath_IsNotAProject()
        {
            Assert.That(ProjectFileKinds.Resolve(null), Is.EqualTo(ProjectFileKind.None));
        }

        [TestCase(@"C:\solution\LMLocal.CSPROJ")]
        [TestCase(@"C:\solution\LMLocal.CsProj")]
        public void Resolve_ProjectExtensionInAnyCase_IsAProject(string path)
        {
            Assert.That(ProjectFileKinds.Resolve(path), Is.EqualTo(ProjectFileKind.Project));
        }

        [Test]
        public void Resolve_UppercaseSolutionExtension_IsASolution()
        {
            Assert.That(ProjectFileKinds.Resolve(@"C:\solution\LMLocal.SLN"), Is.EqualTo(ProjectFileKind.Solution));
        }
    }
}
