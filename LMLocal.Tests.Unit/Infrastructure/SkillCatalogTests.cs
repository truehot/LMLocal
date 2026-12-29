using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Skills;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>Which skill folders are scanned, which skill wins a duplicate and what is skipped.</summary>
    [TestFixture]
    public class SkillCatalogTests
    {
        /// <summary>Solution folder of the fake disk.</summary>
        private static readonly string Solution = @"C:\work\repo";

        [Test]
        public void GetSkills_Auto_MergesEveryFolder()
        {
            var files = new SkillFileSystem();
            AddSkill(files, ".lmlocal/skills/own", "own");
            AddSkill(files, ".github/skills/copilot", "copilot-skill");
            AddSkill(files, ".claude/skills/claude", "claude-skill");
            AddSkill(files, ".agents/skills/codex", "codex-skill");

            var result = CreateCatalog(files, Solution).GetSkills();

            Assert.That(result.Mode, Is.EqualTo(SkillsMode.Auto));
            Assert.That(Names(result), Is.EquivalentTo(new[] { "own", "copilot-skill", "claude-skill", "codex-skill" }));
            Assert.That(result.Skipped, Is.Empty);
        }

        [Test]
        public void GetSkills_OneMode_TakesOnlyItsFolder()
        {
            var files = new SkillFileSystem();
            AddSkill(files, ".lmlocal/skills/own", "own");
            AddSkill(files, ".claude/skills/claude", "claude-skill");

            var result = CreateCatalog(files, Solution, SkillsMode.Claude).GetSkills();

            Assert.That(Names(result), Is.EqualTo(new[] { "claude-skill" }));
        }

        [Test]
        public void GetSkills_Off_ReturnsNothing()
        {
            var files = new SkillFileSystem();
            AddSkill(files, ".lmlocal/skills/own", "own");

            var result = CreateCatalog(files, Solution, SkillsMode.Off).GetSkills();

            Assert.That(result.Mode, Is.EqualTo(SkillsMode.Off));
            Assert.That(result.Skills, Is.Empty);
        }

        [Test]
        public void GetSkills_WithoutASolution_ReturnsNothing()
        {
            var files = new SkillFileSystem();
            AddSkill(files, ".lmlocal/skills/own", "own");

            var result = CreateCatalog(files, null).GetSkills();

            Assert.That(result.Skills, Is.Empty);
        }

        [Test]
        public void GetSkills_DoesNotScanAboveTheSolutionFolder()
        {
            var files = new SkillFileSystem();
            string nestedSolution = @"C:\work\repo\src\sln";
            AddSkill(files, "../.claude/skills/above", "above");

            AddSkill(files, "src/sln/.claude/skills/inside", "inside");

            var result = CreateCatalog(files, nestedSolution).GetSkills();

            Assert.That(Names(result), Is.EqualTo(new[] { "inside" }));
        }

        [Test]
        public void GetSkills_DuplicateName_FirstFolderWins()
        {
            var files = new SkillFileSystem();
            AddSkill(files, ".lmlocal/skills/first", "same");
            AddSkill(files, ".github/skills/second", "same");

            var result = CreateCatalog(files, Solution).GetSkills();

            Assert.That(result.Skills.Count, Is.EqualTo(1));
            Assert.That(result.Skills[0].Folder, Does.EndWith(@"\.lmlocal\skills\first"));
            Assert.That(result.Skipped.Count, Is.EqualTo(1));
            Assert.That(result.Skipped[0].Reason, Does.Contain("duplicate"));
        }

        [Test]
        public void GetSkills_OverTheLimit_SkipsTheRest()
        {
            var files = new SkillFileSystem();

            for (int index = 0; index < SkillCatalog.MaxSkills + 2; index++)
                AddSkill(files, ".lmlocal/skills/skill" + index.ToString("00"), "skill" + index.ToString("00"));

            var result = CreateCatalog(files, Solution).GetSkills();

            Assert.That(result.Skills.Count, Is.EqualTo(SkillCatalog.MaxSkills));
            Assert.That(result.Skipped.Count, Is.EqualTo(2));
            Assert.That(result.Skipped[0].Reason, Does.Contain("limit"));
        }

        [Test]
        public void GetSkills_LargeFile_IsNotTruncatedAndIsMarked()
        {
            var files = new SkillFileSystem();
            string body = new string('x', SkillCatalog.LargeSkillCharacters + 100);
            AddSkill(files, ".lmlocal/skills/big", "big", body);

            var result = CreateCatalog(files, Solution).GetSkills();

            Assert.That(result.Skills[0].Body, Is.EqualTo(body));
            Assert.That(result.Skills[0].Large, Is.True);
            Assert.That(result.Skills[0].Size, Is.GreaterThan(SkillCatalog.LargeSkillCharacters));
        }

        [Test]
        public void GetSkills_LongDescription_IsCutToTheSpecificationLimit()
        {
            var files = new SkillFileSystem();
            AddSkill(files, ".lmlocal/skills/long", "long", "body", new string('d', 1500));

            var result = CreateCatalog(files, Solution).GetSkills();

            Assert.That(result.Skills[0].Description.Length, Is.EqualTo(SkillCatalog.MaxDescriptionLength));
        }

        [Test]
        public void GetSkills_BrokenYaml_IsSkippedWithTheReason()
        {
            var files = new SkillFileSystem();
            files.AddFile(Solution + @"\.lmlocal\skills\broken\SKILL.md", "---\nname: broken\ndescription: \"not closed\n---\nbody");

            var result = CreateCatalog(files, Solution).GetSkills();

            Assert.That(result.Skills, Is.Empty);
            Assert.That(result.Skipped.Count, Is.EqualTo(1));
            Assert.That(result.Skipped[0].Reason, Does.Contain("YAML error"));
        }

        [Test]
        public void GetSkills_FolderWithoutSkillFile_IsNotASkill()
        {
            var files = new SkillFileSystem();
            files.AddDirectory(Solution + @"\.lmlocal\skills\empty");

            var result = CreateCatalog(files, Solution).GetSkills();

            Assert.That(result.Skills, Is.Empty);
            Assert.That(result.Skipped, Is.Empty);
        }

        [Test]
        public void GetSkills_NameWithoutFrontmatter_FallsBackToTheFolderName()
        {
            var files = new SkillFileSystem();
            files.AddFile(Solution + @"\.lmlocal\skills\folder-name\SKILL.md", "just the body");

            var result = CreateCatalog(files, Solution).GetSkills();

            Assert.That(result.Skills[0].Name, Is.EqualTo("folder-name"));
            Assert.That(result.Skills[0].Description, Is.Null);
        }

        [Test]
        public void GetSkills_NewSkill_IsFoundAfterRefresh()
        {
            var files = new SkillFileSystem();
            AddSkill(files, ".lmlocal/skills/one", "one");
            var catalog = CreateCatalog(files, Solution);

            Assert.That(Names(catalog.GetSkills()), Is.EqualTo(new[] { "one" }));

            AddSkill(files, ".lmlocal/skills/two", "two");
            Assert.That(Names(catalog.GetSkills()), Is.EqualTo(new[] { "one" }), "the scan is cached");

            catalog.Refresh();
            Assert.That(Names(catalog.GetSkills()), Is.EquivalentTo(new[] { "one", "two" }));
        }

        private static string[] Names(SkillsInfo info)
        {
            return info.Skills.Select(skill => skill.Name).ToArray();
        }

        private static void AddSkill(SkillFileSystem files, string relativeFolder, string name, string body = "body", string description = null)
        {
            string folder = relativeFolder.StartsWith("../", StringComparison.Ordinal)
                ? Solution + @"\src\" + relativeFolder.Substring(3)
                : Solution + @"\" + relativeFolder;

            string text = "---\nname: " + name + "\n"
                + (description == null ? "description: how it is done\n" : "description: " + description + "\n")
                + "---\n" + body;

            files.AddFile(folder.Replace('/', '\\') + @"\SKILL.md", text);
        }

        private static SkillCatalog CreateCatalog(SkillFileSystem files, string solutionDirectory, string mode = SkillsMode.Auto)
        {
            var settings = new Mock<ISettingsManager>();
            settings.Setup(s => s.Current).Returns(new AppSettings { Skills = mode });

            return new SkillCatalog(() => solutionDirectory, settings.Object, files);
        }

        /// <summary>Fake disk with files and the folders that hold them.</summary>
        private sealed class SkillFileSystem : IFileSystem
        {
            private readonly Dictionary<string, string> _files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            private readonly HashSet<string> _directories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            public void AddFile(string path, string content)
            {
                _files[Normalize(path)] = content;

                string directory = System.IO.Path.GetDirectoryName(Normalize(path));
                while (!string.IsNullOrEmpty(directory))
                {
                    _directories.Add(directory);
                    directory = System.IO.Path.GetDirectoryName(directory);
                }
            }

            public void AddDirectory(string path)
            {
                _directories.Add(Normalize(path));
            }

            public bool FileExists(string path) => _files.ContainsKey(Normalize(path));

            public bool DirectoryExists(string path) => _directories.Contains(Normalize(path));

            public string[] GetDirectories(string path)
            {
                string parent = Normalize(path);

                return _directories
                    .Where(directory => string.Equals(System.IO.Path.GetDirectoryName(directory), parent, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
            }

            public string ReadAllText(string path)
            {
                string key = Normalize(path);

                if (!_files.TryGetValue(key, out string content))
                    throw new System.IO.FileNotFoundException(path);

                return content;
            }

            public Task<string> ReadAllTextAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult(ReadAllText(path));

            public void CreateDirectory(string path) => _directories.Add(Normalize(path));

            public (long Length, DateTime LastWriteTimeUtc) GetFileInfo(string path) => (ReadAllText(path).Length, DateTime.MinValue);

            public Task WriteAllBytesAsync(string path, byte[] data, CancellationToken cancellationToken = default) { AddFile(path, Encoding.UTF8.GetString(data)); return Task.CompletedTask; }

            public Task AppendAllBytesAsync(string path, byte[] data, CancellationToken cancellationToken = default) => throw new NotSupportedException();

            public void EnsureDirectoryExistsForFile(string filePath) { }

            public void ValidateFilePath(string filePath) { }

            public void Replace(string sourceFileName, string destinationFileName) => throw new NotSupportedException();

            public void Move(string sourceFileName, string destinationFileName) => throw new NotSupportedException();

            public void Delete(string path) => throw new NotSupportedException();

            public Task<bool> HasSameContentAsync(string firstPath, string secondPath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
            public Task CopyFileAsync(string sourcePath, string destPath, CancellationToken cancellationToken = default) => throw new NotSupportedException();

            public Task<string> ReadAllTextWithSharedReadAsync(string path, CancellationToken cancellationToken = default) => ReadAllTextAsync(path, cancellationToken);

            public Task<(string content, Encoding encoding, bool hasBom)> ReadAllTextWithDetectedEncodingAsync(string path, CancellationToken cancellationToken = default)
                => throw new NotSupportedException();

            public Task WriteAllBytesWithEncodingAsync(string path, string content, Encoding encoding, bool hasBom, CancellationToken cancellationToken = default) => throw new NotSupportedException();

            public Task<List<string>> ReadLinesRangeAsync(string path, int startLine, int endLine, CancellationToken cancellationToken = default) => throw new NotSupportedException();

            public Task<(List<string> Lines, int? TotalLines)> ReadLinesRangeWithTotalAsync(string path, int startLine, int endLine, CancellationToken cancellationToken = default, int countTotalUpTo = 0)
                => throw new NotSupportedException();

            public Task ReadLinesAsync(string path, Action<int, string> lineHandler, CancellationToken cancellationToken = default) => throw new NotSupportedException();

            public Task<string> ReadFirstLineAsync(string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();

            public void ReplaceOrCreate(string sourceFileName, string destinationFileName) => throw new NotSupportedException();

            public string[] GetFiles(string path, string searchPattern) => throw new NotSupportedException();

            public string GetFileExtension(string filePath) => throw new NotSupportedException();

            public Task<List<FileSystemEntry>> EnumerateDirectoryAsync(string path, HashSet<string> excludedDirectoryNames, CancellationToken cancellationToken = default)
                => throw new NotSupportedException();

            private static string Normalize(string path) => (path ?? string.Empty).Replace('/', '\\').TrimEnd('\\');
        }
    }
}
