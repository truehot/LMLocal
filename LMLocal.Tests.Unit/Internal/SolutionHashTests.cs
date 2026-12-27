using System;
using LMLocal.Core.Common;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Internal
{
    /// <summary>
    /// Name a solution folder gets in the per-solution data folders.
    /// </summary>
    [TestFixture]
    public class SolutionHashTests
    {
        [Test]
        public void Compute_IsTheLowercaseHexSha256OfTheUtf8Path()
        {
            string expected;

            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(@"D:\Work\lmlocal"));
                expected = BitConverter.ToString(hash).Replace("-", "").ToLowerInvariant();
            }

            Assert.That(SolutionHash.Compute(@"D:\Work\lmlocal"), Is.EqualTo(expected),
                "the folders of existing snapshots and history must keep their names");
        }

        [Test]
        public void ComputeFolderName_TakesTheFirstSixteenCharacters()
        {
            string folderName = SolutionHash.ComputeFolderName(@"D:\Work\lmlocal");

            Assert.That(folderName, Has.Length.EqualTo(SolutionHash.FolderNameLength));
            Assert.That(SolutionHash.Compute(@"D:\Work\lmlocal"), Does.StartWith(folderName),
                "the snapshot folder of the same solution starts with the same characters");
        }

        [Test]
        public void Compute_SameFolder_AlwaysGivesTheSameName()
        {
            Assert.That(SolutionHash.Compute(@"D:\Work\lmlocal"), Is.EqualTo(SolutionHash.Compute(@"D:\Work\lmlocal")));
        }

        [Test]
        public void Compute_DifferentFolders_GiveDifferentNames()
        {
            Assert.That(SolutionHash.ComputeFolderName(@"D:\Work\lmlocal"),
                Is.Not.EqualTo(SolutionHash.ComputeFolderName(@"D:\Work\build")));
        }

        [Test]
        public void Compute_WithoutFolder_IsEmpty()
        {
            Assert.That(SolutionHash.Compute(null), Is.Empty);
            Assert.That(SolutionHash.ComputeFolderName("   "), Is.Empty);
        }

        [TestCase(@"D:\", "D:")]
        [TestCase(@"D:\Work\", @"D:\Work")]
        public void Compute_TrailingSeparator_DoesNotChangeTheName(string directory, string sameDirectory)
        {
            Assert.That(SolutionHash.Compute(directory), Is.EqualTo(SolutionHash.Compute(sameDirectory)));
        }
    }
}
