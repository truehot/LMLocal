using LMLocal.Core.Common;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Core.Common
{
    /// <summary>
    /// Path policy of <see cref="SourceFileFilter"/>: whole components only, both separators, any component of the path.
    /// </summary>
    [TestFixture]
    public class SourceFileFilterTests
    {
        [TestCase(@"C:\sol\bin\x.cs", true)]
        [TestCase(@"C:\sol\bin\Debug\x.cs", true)]
        [TestCase("C:/sol/obj/x.cs", true)]
        [TestCase(@"C:/sol\.vs/x.cs", true)]
        [TestCase(@"C:\sol\BIN\x.cs", true)]
        [TestCase(@"C:\sol\Node_Modules\p\index.js", true)]
        [TestCase(@"C:\\sol\\bin\\x.cs", true)]
        [TestCase(@"C:\sol\src\binaries\x.cs", false)]
        [TestCase(@"C:\sol\src\objects.cs", false)]
        [TestCase(@"C:\sol\src\outbox.cs", false)]
        [TestCase(@"C:\sol\ipch\app-db1c2d3e.ipch", true)]
        [TestCase(@"C:\sol\CMakeFiles\app.dir\x.obj", true)]
        [TestCase(@"C:\sol\vcpkg_installed\x64-windows\include\gtest\gtest.h", true)]
        [TestCase(@"C:\sol\.cache\clangd\index", true)]
        [TestCase(@"C:\sol\src\include\app.h", false)]
        [TestCase(@"C:\sol\x64\Debug\app.exe", false)]
        [TestCase(@"C:\sol\src\x.cs", false)]
        [TestCase(@"C:\sol\src\out", true)]
        [TestCase(@"C:\sol\Bower_Components\x.js", true)]
        [TestCase(@"C:\sol\verylongfoldernamehere\x.cs", false)]
        [TestCase(@"C:\sol\bun\x.cs", false)]
        [TestCase("C:/", false)]
        [TestCase(@"\\/", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void ShouldExcludePath_MatchesWholeComponentsOnly(string path, bool expected)
        {
            Assert.That(SourceFileFilter.ShouldExcludePath(path), Is.EqualTo(expected));
        }

        [Test]
        public void ShouldExclude_AppliesThePathAndTheFilePolicy()
        {
            Assert.That(SourceFileFilter.ShouldExclude(@"C:\sol\bin\Program.cs"), Is.True);
            Assert.That(SourceFileFilter.ShouldExclude(@"C:\sol\src\logo.png"), Is.True);
            Assert.That(SourceFileFilter.ShouldExclude(@"C:\sol\src\app.min.js"), Is.True);
            Assert.That(SourceFileFilter.ShouldExclude(@"C:\sol\src\Program.cs"), Is.False);
        }

        [Test]
        public void ShouldExcludePath_WithRoot_ChecksOnlyThePartBelowTheRoot()
        {
            Assert.That(SourceFileFilter.ShouldExcludePath(@"D:\packages\App\src\Program.cs", @"D:\packages\App"), Is.False,
                "the project itself lives under an excluded name, its own files are kept");
            Assert.That(SourceFileFilter.ShouldExcludePath(@"D:\packages\App\bin\Program.cs", @"D:\packages\App"), Is.True,
                "an excluded folder inside the root is still excluded");
            Assert.That(SourceFileFilter.ShouldExcludePath(@"D:\packages\Other\Program.cs", @"D:\packages\App"), Is.True,
                "a path outside the root is checked as a whole");
            Assert.That(SourceFileFilter.ShouldExcludePath(@"D:\build\App\src\Program.cs", @"D:\build\App\"), Is.False,
                "a trailing separator of the root is ignored");
        }

        [Test]
        public void ShouldExclude_WithRoot_KeepsTheFileNameRule()
        {
            Assert.That(SourceFileFilter.ShouldExclude(@"D:\packages\App\src\Program.cs", @"D:\packages\App"), Is.False);
            Assert.That(SourceFileFilter.ShouldExclude(@"D:\packages\App\src\logo.png", @"D:\packages\App"), Is.True);
            Assert.That(SourceFileFilter.ShouldExclude(@"D:\packages\App\bin\Program.cs", @"D:\packages\App"), Is.True);
        }

        [TestCase("app.ipch", true)]
        [TestCase("app.iobj", true)]
        [TestCase("app.ipdb", true)]
        [TestCase("app.tlog", true)]
        [TestCase("app.idb", true)]
        [TestCase("app.res", true)]
        [TestCase("app.sbr", true)]
        [TestCase("app.bsc", true)]
        [TestCase("app.cpp", false)]
        [TestCase("app.h", false)]
        [TestCase("app.vcxproj", false)]
        [TestCase("app.filters", false)]
        public void IsExcludedFile_CppIntermediateFilesOnly(string fileName, bool expected)
        {
            Assert.That(SourceFileFilter.IsExcludedFile(fileName), Is.EqualTo(expected));
        }
    }
}
