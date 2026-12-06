using System.Collections.Generic;
using System.Linq;
using LMLocal.Application.Solutions;
using LMLocal.Core.Models;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Application
{
    /// <summary>
    /// Rules that merge the solution references of the logs into the solutions the two dialogs show: an entry named after
    /// its file, an older entry that knows only its folder, and the case-insensitive path that keeps two clones apart.
    /// </summary>
    [TestFixture]
    public class SolutionGroupsTests
    {
        private const string Folder = @"D:\Work\lmlocal";
        private const string File = @"D:\Work\lmlocal\LMLocal.sln";

        private static SolutionReference Reference(string directory, string file)
        {
            return new SolutionReference(directory, file);
        }

        [Test]
        public void Resolve_KnownFile_IsNamedAfterTheFileWithoutExtension()
        {
            SolutionGroups groups = SolutionGroups.Create(new[] { Reference(Folder, File) });

            SolutionIdentity solution = groups.Resolve(Folder, File);

            Assert.That(solution.Name, Is.EqualTo("LMLocal"));
            Assert.That(solution.Path, Is.EqualTo(File), "the tooltip carries the full path of the file.");
        }

        [Test]
        public void Resolve_FolderOnlyEntry_JoinsTheSingleSolutionOfThatFolder()
        {
            SolutionGroups groups = SolutionGroups.Create(new[] { Reference(Folder, File) });

            SolutionIdentity solution = groups.Resolve(Folder, null);

            Assert.That(solution.Name, Is.EqualTo("LMLocal"),
                "a record written before the file was recorded belongs to the only solution of its folder");
            Assert.That(solution.Path, Is.EqualTo(File));
        }

        [Test]
        public void Resolve_FolderOnlyEntry_WithNoSolutionInTheFolder_IsNamedAfterTheFolder()
        {
            SolutionGroups groups = SolutionGroups.Create(new[] { Reference(@"D:\Work\old", null) });

            SolutionIdentity solution = groups.Resolve(@"D:\Work\old", null);

            Assert.That(solution.Name, Is.EqualTo("old"));
            Assert.That(solution.Path, Is.EqualTo(@"D:\Work\old"));
        }

        [Test]
        public void Resolve_TwoSolutionsInOneFolder_KeepTheFolderOnlyEntryApart()
        {
            SolutionGroups groups = SolutionGroups.Create(new[]
            {
                Reference(@"D:\Work\wt", @"D:\Work\wt\A.sln"),
                Reference(@"D:\Work\wt", @"D:\Work\wt\B.sln")
            });

            SolutionIdentity solution = groups.Resolve(@"D:\Work\wt", null);

            Assert.That(solution.Name, Is.EqualTo("wt"), "the folder alone cannot tell the two solutions apart");
            Assert.That(solution.Path, Is.EqualTo(@"D:\Work\wt"));
        }

        [TestCase(null, null)]
        [TestCase("  ", "")]
        public void Resolve_NoSolution_ReturnsNull(string directory, string file)
        {
            SolutionGroups groups = SolutionGroups.Create(new[] { Reference(Folder, File) });

            Assert.That(groups.Resolve(directory, file), Is.Null);
        }

        [Test]
        public void Resolve_PathsThatDifferOnlyByCase_AreOneSolution()
        {
            SolutionGroups groups = SolutionGroups.Create(new[]
            {
                Reference(Folder, File),
                Reference(@"d:\work\LMLocal", @"d:\work\lmlocal\lmlocal.SLN")
            });

            SolutionIdentity first = groups.Resolve(Folder, File);
            SolutionIdentity second = groups.Resolve(@"D:\WORK\LMLOCAL", @"D:\WORK\LMLOCAL\LMLOCAL.SLN");

            Assert.That(second, Is.SameAs(first), "case is not a difference on a Windows path.");
        }

        [Test]
        public void Resolve_FolderOnlyEntry_MatchesTheFolderOfTheFileItself()
        {
            // The folder written with the record differs in case and carries a trailing separator: the folder of the file
            // itself still identifies the solution.
            SolutionGroups groups = SolutionGroups.Create(new[] { Reference(Folder, File) });

            SolutionIdentity solution = groups.Resolve(@"d:\work\LMLocal\", null);

            Assert.That(solution.Name, Is.EqualTo("LMLocal"));
        }

        [Test]
        public void Resolve_TwoClonesOfOneRepository_AreTwoSolutionsWithTheSameName()
        {
            SolutionGroups groups = SolutionGroups.Create(new[]
            {
                Reference(@"D:\Work\lmlocal", File),
                Reference(@"D:\Work\lmlocal-wt", @"D:\Work\lmlocal-wt\LMLocal.sln")
            });

            SolutionIdentity main = groups.Resolve(@"D:\Work\lmlocal", File);
            SolutionIdentity clone = groups.Resolve(@"D:\Work\lmlocal-wt", @"D:\Work\lmlocal-wt\LMLocal.sln");

            Assert.That(clone, Is.Not.SameAs(main), "the full path, not the name, tells the two clones apart.");
            Assert.That(clone.Name, Is.EqualTo(main.Name));
            Assert.That(clone.Folder, Is.EqualTo(@"D:\Work\lmlocal-wt"), "the rows append this folder to tell the clones apart");
        }

        [Test]
        public void Distinct_KeepsTheOrderOfFirstAppearanceAndSkipsEmptyReferences()
        {
            var references = new[]
            {
                Reference(@"D:\Work\b", @"D:\Work\b\BuildFixture.sln"),
                Reference(@"D:\Work\a", @"D:\Work\a\KnowledgeFixture.sln"),
                Reference(@"D:\Work\b", @"D:\Work\b\BuildFixture.sln"),
                Reference(null, null)
            };

            List<SolutionIdentity> solutions = SolutionGroups.Create(references).Distinct(references);

            Assert.That(solutions.Select(solution => solution.Name), Is.EqualTo(new[] { "BuildFixture", "KnowledgeFixture" }));
        }
    }
}
