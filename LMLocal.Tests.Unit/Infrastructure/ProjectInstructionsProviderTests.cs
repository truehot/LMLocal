using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Instructions;
using LMLocal.Infrastructure.Persistence;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>Search, read and truncation of the project instruction file.</summary>
    [TestFixture]
    public class ProjectInstructionsProviderTests
    {
        /// <summary>Repository root of the fake disk.</summary>
        private static readonly string Repository = Path.Combine("C:", "work", "repo");

        private static readonly string SolutionFolder = Path.Combine(Repository, "src", "sln");

        [Test]
        public void Read_Auto_TakesTheLmLocalFileBeforeAgents()
        {
            var files = new InMemoryFileSystem();
            WriteFile(files, SolutionFolder, "AGENTS.md", "agents rules");
            WriteFile(files, SolutionFolder, ".lmlocal/instructions.md", "own rules");

            var result = CreateProvider(files, SolutionFolder).Read();

            Assert.That(result, Is.Not.Null);
            Assert.That(result.FileName, Is.EqualTo("instructions.md"));
            Assert.That(result.Text, Is.EqualTo("own rules"));
            Assert.That(result.HasText, Is.True);
            Assert.That(result.Truncated, Is.False);
        }

        [Test]
        public void Read_Auto_TakesAgentsWhenThereIsNoLmLocalFile()
        {
            var files = new InMemoryFileSystem();
            WriteFile(files, SolutionFolder, "AGENTS.md", "agents rules");
            WriteFile(files, SolutionFolder, "CLAUDE.md", "claude rules");

            var result = CreateProvider(files, SolutionFolder).Read();

            Assert.That(result.FileName, Is.EqualTo("AGENTS.md"));
            Assert.That(result.Text, Is.EqualTo("agents rules"));
        }

        [Test]
        public void Read_ClaudeMode_TakesTheFileInTheClaudeFolderWhenTheRootOneIsMissing()
        {
            var files = new InMemoryFileSystem();
            WriteFile(files, SolutionFolder, ".claude/CLAUDE.md", "claude rules");
            WriteFile(files, SolutionFolder, "AGENTS.md", "agents rules");

            var result = CreateProvider(files, SolutionFolder, ProjectInstructionsMode.Claude).Read();

            Assert.That(result.FileName, Is.EqualTo("CLAUDE.md"));
            Assert.That(result.Text, Is.EqualTo("claude rules"));
        }

        [Test]
        public void Read_ModeOfOneFormat_NeverTakesAnotherFile()
        {
            var files = new InMemoryFileSystem();
            WriteFile(files, SolutionFolder, "AGENTS.md", "agents rules");

            var result = CreateProvider(files, SolutionFolder, ProjectInstructionsMode.Copilot).Read();

            Assert.That(result, Is.Null);
        }

        [Test]
        public void Read_SearchesTheParentsUpToTheRepositoryRoot()
        {
            var files = new InMemoryFileSystem();
            WriteFile(files, Repository, ".git/HEAD", "ref: refs/heads/main");
            WriteFile(files, Repository, "AGENTS.md", "repository rules");

            var result = CreateProvider(files, SolutionFolder).Read();

            Assert.That(result, Is.Not.Null);
            Assert.That(result.Text, Is.EqualTo("repository rules"));
        }

        [Test]
        public void Read_Auto_PriorityBeatsNearness()
        {
            var files = new InMemoryFileSystem();
            WriteFile(files, Repository, ".git/HEAD", "ref: refs/heads/main");
            WriteFile(files, Repository, "AGENTS.md", "repository rules");
            WriteFile(files, SolutionFolder, "CLAUDE.md", "solution rules");

            var result = CreateProvider(files, SolutionFolder).Read();

            Assert.That(result.Text, Is.EqualTo("repository rules"));
        }

        [Test]
        public void Read_ModeOfOneFormat_TakesTheNearestFile()
        {
            var files = new InMemoryFileSystem();
            WriteFile(files, Repository, ".git/HEAD", "ref: refs/heads/main");
            WriteFile(files, Repository, "CLAUDE.md", "repository rules");
            WriteFile(files, SolutionFolder, ".claude/CLAUDE.md", "solution rules");

            var result = CreateProvider(files, SolutionFolder, ProjectInstructionsMode.Claude).Read();

            Assert.That(result.Text, Is.EqualTo("solution rules"));
        }

        [Test]
        public void Read_TakesARepositoryRootMarkedByAGitFile()
        {
            var files = new InMemoryFileSystem();
            WriteFile(files, Repository, ".git", "gitdir: ../.git/worktrees/repo");
            WriteFile(files, Repository, "AGENTS.md", "repository rules");

            var result = CreateProvider(files, SolutionFolder).Read();

            Assert.That(result, Is.Not.Null);
            Assert.That(result.Text, Is.EqualTo("repository rules"));
        }

        [Test]
        public void Read_DoesNotSearchAboveTheRepositoryRoot()
        {
            var files = new InMemoryFileSystem();
            WriteFile(files, Repository, ".git/HEAD", "ref: refs/heads/main");
            WriteFile(files, Path.Combine("C:", "work"), "AGENTS.md", "someone else's rules");

            var result = CreateProvider(files, SolutionFolder).Read();

            Assert.That(result, Is.Null);
        }

        [Test]
        public void Read_WithoutARepository_SearchesOnlyTheSolutionFolder()
        {
            var files = new InMemoryFileSystem();
            WriteFile(files, Path.Combine("C:", "work"), "AGENTS.md", "a parent folder's rules");

            var result = CreateProvider(files, SolutionFolder).Read();

            Assert.That(result, Is.Null);
        }

        [Test]
        public void Read_Off_ReturnsNothing()
        {
            var files = new InMemoryFileSystem();
            WriteFile(files, SolutionFolder, "AGENTS.md", "agents rules");

            var result = CreateProvider(files, SolutionFolder, ProjectInstructionsMode.Off).Read();

            Assert.That(result, Is.Null);
        }

        [Test]
        public void Read_UnknownMode_BehavesLikeAuto()
        {
            var files = new InMemoryFileSystem();
            WriteFile(files, SolutionFolder, "AGENTS.md", "agents rules");

            var result = CreateProvider(files, SolutionFolder, "something else").Read();

            Assert.That(result, Is.Not.Null);
            Assert.That(result.FileName, Is.EqualTo("AGENTS.md"));
        }

        [Test]
        public void Read_EmptyFile_IsNoFile()
        {
            var files = new InMemoryFileSystem();
            WriteFile(files, SolutionFolder, "AGENTS.md", "   \r\n\r\n  ");

            var result = CreateProvider(files, SolutionFolder).Read();

            Assert.That(result, Is.Null);
        }

        [Test]
        public void Read_FileWithBom_KeepsTheTextWithoutTheBom()
        {
            var files = new InMemoryFileSystem();
            WriteFile(files, SolutionFolder, "AGENTS.md", "\uFEFFrule one\nrule two");

            var result = CreateProvider(files, SolutionFolder).Read();

            Assert.That(result.Text, Is.EqualTo("rule one\nrule two"));
        }

        [Test]
        public void Read_LongFile_IsCutAtALineBoundary()
        {
            var files = new InMemoryFileSystem();
            string line = new string('a', 99) + "\n";
            string text = string.Concat(Repeat(line, 600));

            WriteFile(files, SolutionFolder, "AGENTS.md", text);

            var result = CreateProvider(files, SolutionFolder).Read();

            Assert.That(result.Truncated, Is.True);
            Assert.That(result.OriginalLength, Is.EqualTo(text.Trim().Length));
            Assert.That(result.Text.Length, Is.LessThanOrEqualTo(ProjectInstructionsProvider.MaxCharacters));
            Assert.That(result.Text.Length, Is.GreaterThan(ProjectInstructionsProvider.MaxCharacters - 100));

            foreach (var keptLine in result.Text.Split('\n'))
                Assert.That(keptLine.Length, Is.EqualTo(99), "no line of the file is cut in half");

            Assert.That(text, Does.StartWith(result.Text));
        }

        [Test]
        public void Read_ShortFile_IsNotTruncated()
        {
            var files = new InMemoryFileSystem();
            WriteFile(files, SolutionFolder, "AGENTS.md", "rule one\nrule two");

            var result = CreateProvider(files, SolutionFolder).Read();

            Assert.That(result.Truncated, Is.False);
            Assert.That(result.OriginalLength, Is.EqualTo(result.Text.Length));
        }

        [Test]
        public void Read_UnreadableFile_ComesBackWithTheError()
        {
            var fileSystem = new Mock<IFileSystem>();
            fileSystem.Setup(f => f.FileExists(It.Is<string>(path => path.EndsWith("AGENTS.md")))).Returns(true);
            fileSystem.Setup(f => f.DirectoryExists(It.IsAny<string>())).Returns(false);
            fileSystem.Setup(f => f.ReadAllText(It.IsAny<string>())).Throws(new IOException("the file is locked"));

            var result = CreateProvider(fileSystem.Object, SolutionFolder).Read();

            Assert.That(result, Is.Not.Null);
            Assert.That(result.FileName, Is.EqualTo("AGENTS.md"));
            Assert.That(result.Text, Is.Null);
            Assert.That(result.HasText, Is.False);
            Assert.That(result.Error, Does.Contain("locked"));
        }

        [Test]
        public void GetCurrentKey_ChangesWithTheSolutionAndWithTheMode()
        {
            var fileSystem = new InMemoryFileSystem();
            string solutionFolder = SolutionFolder;

            var provider = CreateProvider(fileSystem, () => solutionFolder);
            string autoKey = provider.GetCurrentKey();

            solutionFolder = Path.Combine(Repository, "other-sln");
            Assert.That(provider.GetCurrentKey(), Is.Not.EqualTo(autoKey));

            var offProvider = CreateProvider(fileSystem, () => solutionFolder, ProjectInstructionsMode.Off);
            Assert.That(offProvider.GetCurrentKey(), Is.Not.EqualTo(provider.GetCurrentKey()));
        }

        [Test]
        public void Read_WithoutAnOpenSolution_ReturnsNothing()
        {
            var files = new InMemoryFileSystem();
            WriteFile(files, SolutionFolder, "AGENTS.md", "agents rules");

            Assert.That(CreateProvider(files, () => null).Read(), Is.Null);
            Assert.That(CreateProvider(files, () => string.Empty).Read(), Is.Null);
        }

        private static ProjectInstructionsProvider CreateProvider(
            IFileSystem fileSystem,
            string solutionFolder,
            string mode = ProjectInstructionsMode.Auto)
        {
            return CreateProvider(fileSystem, () => solutionFolder, mode);
        }

        private static ProjectInstructionsProvider CreateProvider(
            IFileSystem fileSystem,
            Func<string> solutionFolder,
            string mode = ProjectInstructionsMode.Auto)
        {
            var settings = new Mock<ISettingsManager>();
            settings.Setup(s => s.Current).Returns(new AppSettings { ProjectInstructions = mode });

            return new ProjectInstructionsProvider(solutionFolder, settings.Object, fileSystem);
        }

        private static void WriteFile(InMemoryFileSystem files, string folder, string relativePath, string content)
        {
            string path = Path.Combine(folder, relativePath.Replace('/', Path.DirectorySeparatorChar));
            files.WriteAllBytesAsync(path, Encoding.UTF8.GetBytes(content)).GetAwaiter().GetResult();
        }

        private static IEnumerable<string> Repeat(string value, int count)
        {
            for (int index = 0; index < count; index++)
                yield return value;
        }
    }
}
