using LMLocal.Core.Common;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Core.Common
{
    [TestFixture]
    public class DirectoryPathTests
    {
        [TestCase(@"D:\", @"D:\", Description = "a drive root has no name")]
        [TestCase(@"D:\Work", "Work")]
        [TestCase(@"D:\Work\", "Work")]
        [TestCase(@"D:\Work\lmlocal/", "lmlocal")]
        [TestCase(null, null)]
        public void GetName_ReturnsTheFolderNameOrTheDriveRoot(string path, string expected)
        {
            Assert.That(DirectoryPath.GetName(path), Is.EqualTo(expected));
        }
    }
}
