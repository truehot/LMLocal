using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Vs
{
    /// <summary>
    /// file_name and project_filter matching of <see cref="VsSolutionFilesScanner"/>: name wildcards, folder patterns and segment paths.
    /// </summary>
    [TestFixture]
    public class VsSolutionFilesScannerFilterTests
    {
        [TestCase(@"C:\sol\src\SubAgentsConfig.cs", "Config", true)]
        [TestCase(@"C:\sol\src\SubAgentsConfig.cs", "config", true)]
        [TestCase(@"C:\sol\src\SubAgentsConfig.cs", "Config.cs", true)]
        [TestCase(@"C:\sol\src\SubAgentsConfig.cs", "Missing", false)]
        [TestCase(@"C:\sol\src\SubAgentsConfig.cs", "*Config.cs", true)]
        [TestCase(@"C:\sol\src\SubAgentsConfig.cs", "Sub*Config.cs", true)]
        [TestCase(@"C:\sol\src\SubAgentsConfig.cs", "Sub*", true)]
        [TestCase(@"C:\sol\src\SubAgentsConfig.cs", "*Agents*", true)]
        [TestCase(@"C:\sol\src\SubAgentsConfig.cs", "S*b*C*g.cs", true)]
        [TestCase(@"C:\sol\src\SubAgentsConfig.cs", "**", true)]
        [TestCase(@"C:\sol\src\SubAgentsConfig.cs", "*", true)]
        [TestCase(@"C:\sol\src\SubAgentsConfig.cs", "Config*Sub*", false)]
        [TestCase(@"C:\sol\src\a.cs", "a*a.cs", false)]
        [TestCase(@"C:\sol\src\SubAgentsConfig.cs", "", true)]
        public void MatchesNamePattern_AppliesWildcardsToTheName(string path, string pattern, bool expected)
        {
            Assert.That(VsSolutionFilesScanner.MatchesNamePattern(path, pattern), Is.EqualTo(expected));
        }

        [TestCase(@"C:\sol\src\Core\Config.cs", "Core/Config.cs", true)]
        [TestCase(@"C:\sol\src\Core\Models\Config.cs", "Core/Models/Config.cs", true)]
        [TestCase(@"C:\sol\src\Core\Models\Config.cs", "Core/Config.cs", false)]
        [TestCase(@"C:\sol\src\Core\Models\Config.cs", @"cORE\models\config.cs", true)]
        [TestCase(@"C:\sol\src\Core\Models\Config.cs", @"src\Models\Config.cs", false)]
        [TestCase(@"C:\sol\src\Core\Models\Config.cs", "./Config.cs", true)]
        [TestCase(@"C:\sol\Config.cs", "//Config.cs", true)]
        [TestCase(@"C:\sol\src\Core\Models\Config.cs", @"Core\\Models/Config.cs", true)]
        [TestCase(@"C:\sol\src\Core\Config.cs", "Core/*", true)]
        [TestCase(@"C:\sol\src\Core\Models\Config.cs", "Core/*", false)]
        [TestCase(@"C:\sol\src\Core\Config.cs", "*/Config.cs", false)]
        [TestCase(@"C:\sol\Config.cs", "Core/Config.cs", false)]
        public void MatchesNamePattern_MatchesFoldersRightAboveTheFile(string path, string pattern, bool expected)
        {
            Assert.That(VsSolutionFilesScanner.MatchesNamePattern(path, pattern), Is.EqualTo(expected));
        }

        [Test]
        public void TrySplitFolderPattern_SplitsFoldersAndNamePart()
        {
            Assert.That(VsSolutionFilesScanner.TrySplitFolderPattern("Core/Models/*.cs", out string[] folders, out string namePart), Is.True);
            Assert.That(folders, Is.EqualTo(new[] { "Core", "Models" }));
            Assert.That(namePart, Is.EqualTo("*.cs"));
        }

        [Test]
        public void TrySplitFolderPattern_DropsDotsAndRepeatedSeparators()
        {
            Assert.That(VsSolutionFilesScanner.TrySplitFolderPattern(@"./Core//Models/Config.cs", out string[] folders, out string namePart), Is.True);
            Assert.That(folders, Is.EqualTo(new[] { "Core", "Models" }));
            Assert.That(namePart, Is.EqualTo("Config.cs"));

            Assert.That(VsSolutionFilesScanner.TrySplitFolderPattern(@"./Config.cs", out folders, out namePart), Is.True);
            Assert.That(folders, Is.Empty);
            Assert.That(namePart, Is.EqualTo("Config.cs"));
        }

        [Test]
        public void TrySplitFolderPattern_WithoutSeparator_IsFalse()
        {
            Assert.That(VsSolutionFilesScanner.TrySplitFolderPattern("Config.cs", out string[] folders, out string namePart), Is.False);
            Assert.That(folders, Is.Empty);
            Assert.That(namePart, Is.EqualTo("Config.cs"));

            Assert.That(VsSolutionFilesScanner.TrySplitFolderPattern(null, out folders, out namePart), Is.False);
            Assert.That(namePart, Is.Null);
        }

        [TestCase(@"Core\Models\File.cs", "Core", true)]
        [TestCase(@"Core\Models\File.cs", "models", true)]
        [TestCase(@"Core\Models\File.cs", @"Core\Models", true)]
        [TestCase(@"Core\Models\File.cs", @"Models\Core", false)]
        [TestCase(@"Core\Models\File.cs", "Missing", false)]
        [TestCase(@"Core\Models\File.cs", "", true)]
        [TestCase("", "Core", false)]
        [TestCase(@"Core/Models/File.cs", "Core", true)]
        [TestCase(@"Core\\Models\\File.cs", "Core", true)]
        [TestCase(@"Core\Models\File.cs", @"\Core", true)]
        [TestCase(@"Core\Models\File.cs", "/Core/Models", true)]
        [TestCase(@"Core\Models\File.cs", @"Core\File.cs", false)]
        public void MatchesProjectFilter_MatchesSubstringOrPathSegments(string relativePath, string projectFilter, bool expected)
        {
            Assert.That(VsSolutionFilesScanner.MatchesProjectFilter(relativePath, projectFilter), Is.EqualTo(expected));
        }

        [TestCase(@"Core\Models\File.cs", @"C:\sol\Core", @"C:\sol", true)]
        [TestCase(@"Core\Models\File.cs", @"c:\SOL\Core", @"C:\sol", true)]
        [TestCase(@"Core\Models\File.cs", @"C:\sol\Core", @"C:\sol\", true)]
        [TestCase(@"Core\Models\File.cs", @"D:\other\Core", @"C:\sol", false)]
        public void MatchesProjectFilter_StripsTheSolutionDirectoryFromTheFilter(string relativePath, string projectFilter, string solutionDir, bool expected)
        {
            Assert.That(VsSolutionFilesScanner.MatchesProjectFilter(relativePath, projectFilter, solutionDir), Is.EqualTo(expected));
        }
    }
}
