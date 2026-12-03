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
    }
}
