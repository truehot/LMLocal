using LMLocal.Core.Common;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Core.Common
{
    [TestFixture]
    public class TestProjectDetectorTests
    {
        [Test]
        public void IsTestProject_NativeFlag_AlwaysTrue()
        {
            Assert.That(TestProjectDetector.IsTestProject("SomeApp", true), Is.True);
            Assert.That(TestProjectDetector.IsTestProject("", true), Is.True);
            Assert.That(TestProjectDetector.IsTestProject(null, true), Is.True);
        }

        [Test]
        public void IsTestProject_NameContainsTest_True()
        {
            Assert.That(TestProjectDetector.IsTestProject("MyApp.Tests", false), Is.True);
            Assert.That(TestProjectDetector.IsTestProject("TestUtils", false), Is.True);
            Assert.That(TestProjectDetector.IsTestProject("LMLocal.Tests.Unit", false), Is.True);
        }

        [Test]
        public void IsTestProject_WithoutTestInName_False()
        {
            Assert.That(TestProjectDetector.IsTestProject("MyApp.Core", false), Is.False);
            Assert.That(TestProjectDetector.IsTestProject("", false), Is.False);
            Assert.That(TestProjectDetector.IsTestProject(null, false), Is.False);
        }
    }
}
