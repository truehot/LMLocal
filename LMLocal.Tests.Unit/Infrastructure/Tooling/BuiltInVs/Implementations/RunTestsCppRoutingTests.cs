using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>Routing of a <c>.vcxproj</c> in <see cref="RunTests"/>.</summary>
    [TestFixture]
    public class RunTestsCppRoutingTests
    {
        [TestCase(@"Native\MathTests.vcxproj", true)]
        [TestCase(@"C:\src\App.VCXPROJ", true)]
        [TestCase("MathTests.vcxproj", true)]
        [TestCase(@"Native\MathTests.csproj", false)]
        [TestCase(@"Native\MathTests.vbproj", false)]
        [TestCase(@"Native\MathTests.fsproj", false)]
        [TestCase(@"Native\MathTests.vcxproj.filters", false)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void IsCppProjectFile_RecognizesOnlyVcxproj(string path, bool expected)
        {
            Assert.That(RunTests.IsCppProjectFile(path), Is.EqualTo(expected));
        }

        [Test]
        public void UnusableCppFilterMessage_SaysNothingRan()
        {
            Assert.That(CppTestArgumentsBuilder.NormalizeFilter("\"*\" | ;"), Is.Null, "a filter of separators alone would otherwise run the whole project");

            string message = RunTests.UnusableCppFilterMessage("\"*\" | ;");

            Assert.That(message, Does.Contain("no tests were run"));
            Assert.That(message, Does.Contain("\"*\" | ;"));
        }

        [TestCase(@"Native\MathTests.csproj", true)]
        [TestCase(@"Native\MathTests.vbproj", true)]
        [TestCase(@"Native\MathTests.fsproj", true)]
        [TestCase(@"Native\MathTests.vcxproj", false)]
        public void IsSupportedProjectFile_KeepsTheDotNetBranch(string path, bool expected)
        {
            Assert.That(RunTests.IsSupportedProjectFile(path), Is.EqualTo(expected));
        }
    }
}
