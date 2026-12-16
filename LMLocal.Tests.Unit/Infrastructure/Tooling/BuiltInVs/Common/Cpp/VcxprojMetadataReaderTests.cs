using System;
using System.Collections.Generic;
using System.IO;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Cpp;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Cpp
{
    /// <summary>Reading <see cref="VcxprojMetadata"/> from project XML.</summary>
    [TestFixture]
    public class VcxprojMetadataReaderTests
    {
        private const string ProjectHeader =
            "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
            "<Project DefaultTargets=\"Build\" xmlns=\"http://schemas.microsoft.com/developer/msbuild/2003\">\n";

        private string _root;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "lmlocal_vcxproj_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        [TearDown]
        public void TearDown()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
            catch (Exception) { }
        }

        [Test]
        public void Read_DebugX64_ExpandsSolutionDirWithTrailingSeparator()
        {
            string project = CreateProject("MathTests.vcxproj", TwoConfigurationsProject());

            VcxprojMetadata metadata = VcxprojMetadataReader.Read(project, @"D:\src\App", "Debug", "x64");

            Assert.That(metadata.ConfigurationType, Is.EqualTo("Application"));
            Assert.That(metadata.TargetName, Is.EqualTo("MathTests"));
            Assert.That(metadata.TargetExt, Is.EqualTo(".exe"));
            Assert.That(metadata.OutDir, Is.EqualTo(@"D:\src\App\x64\Debug\"));
            Assert.That(metadata.OutputFileName, Is.EqualTo("MathTests.exe"));
            Assert.That(metadata.ProducesExecutable, Is.True);
        }

        [Test]
        public void Read_Win32_KeepsTheProjectPlatformNameInPaths()
        {
            string project = CreateProject("MathTests.vcxproj", TwoConfigurationsProject());

            VcxprojMetadata metadata = VcxprojMetadataReader.Read(project, @"D:\src\App", "Release", "Win32");
            List<string> candidates = VcxprojMetadataReader.ResolveBinaryCandidates(metadata, project, @"D:\src\App");

            Assert.That(metadata.Platform, Is.EqualTo("Win32"));
            Assert.That(metadata.OutDir, Is.EqualTo(@"D:\src\App\Win32\Release\"));
            Assert.That(candidates, Is.EqualTo(new[] { @"D:\src\App\Win32\Release\MathTests.exe" }),
                "a resolved OutDir is the only place the binary of this configuration is built to");
        }

        [Test]
        public void Read_DriveRootSolutionDirectory_KeepsASingleSeparator()
        {
            string project = CreateProject("MathTests.vcxproj", TwoConfigurationsProject());

            VcxprojMetadata metadata = VcxprojMetadataReader.Read(project, @"D:\", "Debug", "x64");

            Assert.That(metadata.OutDir, Is.EqualTo(@"D:\x64\Debug\"));
        }

        [Test]
        public void Read_RelativeOutDir_IsResolvedAgainstTheProjectDirectory()
        {
            string project = CreateProject("MathTests.vcxproj",
                ProjectHeader +
                "  <PropertyGroup>\n" +
                "    <ConfigurationType>Application</ConfigurationType>\n" +
                "    <OutDir>..\\bin\\</OutDir>\n" +
                "  </PropertyGroup>\n" +
                "</Project>");

            VcxprojMetadata metadata = VcxprojMetadataReader.Read(project, @"D:\src\App", "Debug", "x64");
            List<string> candidates = VcxprojMetadataReader.ResolveBinaryCandidates(metadata, project, @"D:\src\App");

            Assert.That(candidates[0], Is.EqualTo(Path.GetFullPath(Path.Combine(_root, @"..\bin\MathTests.exe"))),
                "a relative OutDir belongs to the project directory, not to the working directory of the process");
        }

        [Test]
        public void Read_UnknownMacroInOutDir_ReportsItAsUnresolved()
        {
            string project = CreateProject("MathTests.vcxproj",
                ProjectHeader +
                "  <PropertyGroup Condition=\"'$(Configuration)|$(Platform)'=='Debug|x64'\">\n" +
                "    <ConfigurationType>Application</ConfigurationType>\n" +
                "    <OutDir>$(CustomOutputRoot)\\bin\\</OutDir>\n" +
                "  </PropertyGroup>\n" +
                "</Project>");

            VcxprojMetadata metadata = VcxprojMetadataReader.Read(project, @"D:\src\App", "Debug", "x64");
            List<string> candidates = VcxprojMetadataReader.ResolveBinaryCandidates(metadata, project, @"D:\src\App");

            Assert.That(metadata.OutDir, Is.Null, "a partly expanded path is not used");
            Assert.That(candidates, Has.Some.EqualTo(@"D:\src\App\x64\Debug\MathTests.exe"));
            Assert.That(candidates, Has.None.EqualTo(@"D:\src\App\Debug\MathTests.exe"), "the Win32 default is not a candidate of x64");
        }

        [Test]
        public void Read_OtherConfigurationGroup_DoesNotOverrideTheRequestedOne()
        {
            string project = CreateProject("MathTests.vcxproj",
                ProjectHeader +
                "  <PropertyGroup Condition=\"'$(Configuration)|$(Platform)'=='Debug|x64'\">\n" +
                "    <ConfigurationType>DynamicLibrary</ConfigurationType>\n" +
                "  </PropertyGroup>\n" +
                "  <PropertyGroup Condition=\"'$(Configuration)|$(Platform)'=='Release|x64'\">\n" +
                "    <ConfigurationType>Application</ConfigurationType>\n" +
                "    <TargetName>ReleaseName</TargetName>\n" +
                "  </PropertyGroup>\n" +
                "</Project>");

            VcxprojMetadata debug = VcxprojMetadataReader.Read(project, @"D:\src\App", "Debug", "x64");
            VcxprojMetadata release = VcxprojMetadataReader.Read(project, @"D:\src\App", "Release", "x64");

            Assert.That(debug.ConfigurationType, Is.EqualTo("DynamicLibrary"));
            Assert.That(debug.TargetExt, Is.EqualTo(".dll"));
            Assert.That(debug.TargetName, Is.EqualTo("MathTests"));
            Assert.That(release.ConfigurationType, Is.EqualTo("Application"));
            Assert.That(release.TargetExt, Is.EqualTo(".exe"));
            Assert.That(release.TargetName, Is.EqualTo("ReleaseName"));
        }

        [Test]
        public void Read_TargetExtWithoutDot_IsNormalized()
        {
            string project = CreateProject("Native.vcxproj",
                ProjectHeader +
                "  <PropertyGroup>\n" +
                "    <ConfigurationType>DynamicLibrary</ConfigurationType>\n" +
                "    <TargetExt>dll</TargetExt>\n" +
                "  </PropertyGroup>\n" +
                "</Project>");

            VcxprojMetadata metadata = VcxprojMetadataReader.Read(project, @"D:\src\App", "Debug", "x64");

            Assert.That(metadata.TargetExt, Is.EqualTo(".dll"));
        }

        [Test]
        public void Read_NativeUnitTestProject_IsReported()
        {
            string project = CreateProject("NativeTest.vcxproj",
                ProjectHeader +
                "  <PropertyGroup>\n" +
                "    <ConfigurationType>DynamicLibrary</ConfigurationType>\n" +
                "    <UseNativeUnitTest>true</UseNativeUnitTest>\n" +
                "  </PropertyGroup>\n" +
                "</Project>");

            VcxprojMetadata metadata = VcxprojMetadataReader.Read(project, @"D:\src\App", "Debug", "x64");

            Assert.That(metadata.UsesNativeUnitTest, Is.True);
            Assert.That(metadata.TargetExt, Is.EqualTo(".dll"));
        }

        [Test]
        public void Read_NativeUnitTestProjectSubTypeOfTheTemplate_IsReported()
        {
            string project = CreateProject("UnitTest1.vcxproj",
                ProjectHeader +
                "  <PropertyGroup Label=\"Globals\">\n" +
                "    <VCProjectVersion>17.0</VCProjectVersion>\n" +
                "    <RootNamespace>UnitTest1</RootNamespace>\n" +
                "    <ProjectSubType>NativeUnitTestProject</ProjectSubType>\n" +
                "  </PropertyGroup>\n" +
                "  <PropertyGroup Condition=\"'$(Configuration)|$(Platform)'=='Debug|x64'\" Label=\"Configuration\">\n" +
                "    <ConfigurationType>DynamicLibrary</ConfigurationType>\n" +
                "    <UseDebugLibraries>true</UseDebugLibraries>\n" +
                "  </PropertyGroup>\n" +
                "  <ItemDefinitionGroup Condition=\"'$(Configuration)|$(Platform)'=='Debug|x64'\">\n" +
                "    <ClCompile>\n" +
                "      <AdditionalIncludeDirectories>$(VCInstallDir)UnitTest\\include;%(AdditionalIncludeDirectories)</AdditionalIncludeDirectories>\n" +
                "    </ClCompile>\n" +
                "    <Link>\n" +
                "      <AdditionalLibraryDirectories>$(VCInstallDir)UnitTest\\lib;%(AdditionalLibraryDirectories)</AdditionalLibraryDirectories>\n" +
                "    </Link>\n" +
                "  </ItemDefinitionGroup>\n" +
                "</Project>");

            VcxprojMetadata metadata = VcxprojMetadataReader.Read(project, @"D:\src\App", "Debug", "x64");

            Assert.That(metadata.UsesNativeUnitTest, Is.True, "the Visual Studio template marks the project only by its ProjectSubType");
            Assert.That(metadata.TargetExt, Is.EqualTo(".dll"));
        }

        [Test]
        public void Read_AdditionalDependencies_AreSplitIntoSeparateHints()
        {
            string project = CreateProject("MathTests.vcxproj",
                ProjectHeader +
                "  <ItemDefinitionGroup>\n" +
                "    <Link>\n" +
                "      <AdditionalDependencies>kernel32.lib;gtest_maind.lib;%(AdditionalDependencies)</AdditionalDependencies>\n" +
                "    </Link>\n" +
                "  </ItemDefinitionGroup>\n" +
                "</Project>");

            VcxprojMetadata metadata = VcxprojMetadataReader.Read(project, @"D:\src\App", "Debug", "x64");

            Assert.That(metadata.TestFrameworkHints, Is.EqualTo(new[] { "kernel32.lib", "gtest_maind.lib" }));
        }

        [Test]
        public void Read_CollectsPackageReferencesAndPackagesConfigIds()
        {
            string project = CreateProject("MathTests.vcxproj",
                ProjectHeader +
                "  <ItemGroup>\n" +
                "    <PackageReference Include=\"Microsoft.googletest\" Version=\"1.14.0\" />\n" +
                "  </ItemGroup>\n" +
                "</Project>");
            File.WriteAllText(Path.Combine(_root, "packages.config"),
                "<?xml version=\"1.0\" encoding=\"utf-8\"?><packages><package id=\"catch2\" version=\"3.4.0\" /></packages>");

            VcxprojMetadata metadata = VcxprojMetadataReader.Read(project, @"D:\src\App", "Debug", "x64");

            Assert.That(metadata.TestFrameworkHints, Has.Some.Contains("googletest"));
            Assert.That(metadata.TestFrameworkHints, Has.Some.Contains("catch2"));
        }

        [Test]
        public void Read_BrokenPackagesConfig_IsIgnored()
        {
            string project = CreateProject("MathTests.vcxproj",
                ProjectHeader + "  <ItemGroup><PackageReference Include=\"doctest\" /></ItemGroup>\n</Project>");
            File.WriteAllText(Path.Combine(_root, "packages.config"), "<packages><package id=\"gtest\"");

            VcxprojMetadata metadata = VcxprojMetadataReader.Read(project, @"D:\src\App", "Debug", "x64");

            Assert.That(metadata.TestFrameworkHints, Has.Some.Contains("doctest"));
        }

        [Test]
        public void Read_ReferencesInInactiveConditions_AreNotTestFrameworkHints()
        {
            string project = CreateProject("App.vcxproj",
                ProjectHeader +
                "  <ItemDefinitionGroup Condition=\"'$(Configuration)|$(Platform)'=='Release|x64'\">\n" +
                "    <Link>\n" +
                "      <AdditionalDependencies>gtest.lib;%(AdditionalDependencies)</AdditionalDependencies>\n" +
                "    </Link>\n" +
                "  </ItemDefinitionGroup>\n" +
                "  <ItemGroup Condition=\"false\">\n" +
                "    <PackageReference Include=\"Microsoft.googletest\" Version=\"1.14.0\" />\n" +
                "  </ItemGroup>\n" +
                "</Project>");

            VcxprojMetadata metadata = VcxprojMetadataReader.Read(project, @"D:\src\App", "Debug", "x64");

            Assert.That(metadata.TestFrameworkHints, Is.Empty, "a plain application must not become a test target");
        }

        [Test]
        public void Read_ReferenceInsideTheActiveConfiguration_IsATestFrameworkHint()
        {
            string project = CreateProject("MathTests.vcxproj",
                ProjectHeader +
                "  <ItemDefinitionGroup Condition=\"'$(Configuration)|$(Platform)'=='Debug|x64'\">\n" +
                "    <Link>\n" +
                "      <AdditionalDependencies>gtest.lib;%(AdditionalDependencies)</AdditionalDependencies>\n" +
                "    </Link>\n" +
                "  </ItemDefinitionGroup>\n" +
                "</Project>");

            VcxprojMetadata metadata = VcxprojMetadataReader.Read(project, @"D:\src\App", "Debug", "x64");

            Assert.That(metadata.TestFrameworkHints, Has.Some.Contains("gtest"));
        }

        [Test]
        public void Read_ReferenceUnderAnUndecidableCondition_KeepsItsHint()
        {
            string project = CreateProject("MathTests.vcxproj",
                ProjectHeader +
                "  <ItemGroup Condition=\"Exists('$(ProjectDir)test.props')\">\n" +
                "    <PackageReference Include=\"Microsoft.googletest\" Version=\"1.14.0\" />\n" +
                "  </ItemGroup>\n" +
                "</Project>");

            VcxprojMetadata metadata = VcxprojMetadataReader.Read(project, @"D:\src\App", "Debug", "x64");

            Assert.That(metadata.TestFrameworkHints, Has.Some.Contains("googletest"),
                "a condition this reader cannot decide must not hide the framework");
        }

        [Test]
        public void Read_ProjectWithDoctype_FallsBackToDefaultsInsteadOfResolvingEntities()
        {
            string project = CreateProject("Unsafe.vcxproj",
                "<?xml version=\"1.0\"?>\n" +
                "<!DOCTYPE Project [<!ENTITY xxe SYSTEM \"file:///c:/windows/win.ini\">]>\n" +
                "<Project><PropertyGroup><ConfigurationType>Application</ConfigurationType><OutDir>&xxe;</OutDir></PropertyGroup></Project>");

            VcxprojMetadata metadata = VcxprojMetadataReader.Read(project, @"D:\src\App", "Debug", "x64");

            Assert.That(metadata.ConfigurationType, Is.Null);
            Assert.That(metadata.OutDir, Is.Null);
            Assert.That(metadata.TargetName, Is.EqualTo("Unsafe"));
        }

        [Test]
        public void ResolveBinaryCandidates_WithoutOutDir_UsesTheMsBuildDefaultOfThePlatform()
        {
            string project = CreateProject("MathTests.vcxproj", ProjectHeader + "</Project>");

            VcxprojMetadata x64 = VcxprojMetadataReader.Read(project, @"D:\src\App", "Debug", "x64");
            VcxprojMetadata win32 = VcxprojMetadataReader.Read(project, @"D:\src\App", "Debug", "Win32");

            Assert.That(VcxprojMetadataReader.ResolveBinaryCandidates(x64, project, @"D:\src\App"), Is.EqualTo(new[]
            {
                @"D:\src\App\x64\Debug\MathTests.exe",
                Path.Combine(_root, "x64", "Debug", "MathTests.exe")
            }), "a Win32 build left in Debug\\ must not run as the x64 one");
            Assert.That(VcxprojMetadataReader.ResolveBinaryCandidates(win32, project, @"D:\src\App"), Is.EqualTo(new[]
            {
                @"D:\src\App\Debug\MathTests.exe",
                Path.Combine(_root, "Debug", "MathTests.exe")
            }));
        }

        [TestCase("'$(Configuration)|$(Platform)'=='Debug|x64'", "Debug", "x64", true)]
        [TestCase("'$(Configuration)|$(Platform)'=='Debug|x64'", "Release", "x64", false)]
        [TestCase("'$(Configuration)|$(Platform)'=='Debug|Win32'", "Debug", "x86", true)]
        [TestCase("'$(Configuration)|$(Platform)'=='Debug|x86'", "Debug", "Win32", true)]
        [TestCase("'$(Configuration)'=='Debug' And '$(Platform)'=='x64'", "Debug", "x64", true)]
        [TestCase("'$(Configuration)'=='Debug' AND '$(Platform)'=='x64'", "Debug", "Win32", false)]
        [TestCase("'$(Configuration)'!='Release'", "Debug", "x64", true)]
        [TestCase("'$(Configuration)'!='Debug'", "Debug", "x64", false)]
        [TestCase("'$(CustomProp)'=='1'", "Debug", "x64", false)]
        [TestCase("Exists('$(ProjectDir)x.props')", "Debug", "x64", false)]
        [TestCase("", "Debug", "x64", true)]
        public void IsConditionSatisfied_EvaluatesTheProjectConfiguration(string condition, string configuration, string platform, bool expected)
        {
            Assert.That(VcxprojMetadataReader.IsConditionSatisfied(condition, configuration, platform), Is.EqualTo(expected));
        }

        [Test]
        public void ExpandMacros_LeavesUnknownMacrosAndExpandsPlatformTarget()
        {
            string expanded = VcxprojMetadataReader.ExpandMacros(
                @"$(SolutionDir)$(PlatformTarget)\$(Configuration)\$(MSBuildProjectName).exe", @"D:\src\App", @"D:\src\App\Prj", "Debug", "Win32", "MathTests");

            Assert.That(expanded, Is.EqualTo(@"D:\src\App\x86\Debug\MathTests.exe"));
        }

        private string CreateProject(string fileName, string content)
        {
            string path = Path.Combine(_root, fileName);
            File.WriteAllText(path, content);
            return path;
        }

        private static string TwoConfigurationsProject()
        {
            return ProjectHeader +
                   "  <PropertyGroup Condition=\"'$(Configuration)|$(Platform)'=='Debug|x64'\">\n" +
                   "    <ConfigurationType>Application</ConfigurationType>\n" +
                   "    <OutDir>$(SolutionDir)$(Platform)\\$(Configuration)\\</OutDir>\n" +
                   "    <TargetName>MathTests</TargetName>\n" +
                   "  </PropertyGroup>\n" +
                   "  <PropertyGroup Condition=\"'$(Configuration)|$(Platform)'=='Release|Win32'\">\n" +
                   "    <ConfigurationType>Application</ConfigurationType>\n" +
                   "    <OutDir>$(SolutionDir)$(Platform)\\$(Configuration)\\</OutDir>\n" +
                   "    <TargetName>MathTests</TargetName>\n" +
                   "  </PropertyGroup>\n" +
                   "</Project>";
        }
    }
}
