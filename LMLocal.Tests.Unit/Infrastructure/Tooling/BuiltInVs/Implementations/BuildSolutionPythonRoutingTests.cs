using System.Collections.Generic;
using System.IO;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Python;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>Verifies Python vs MSBuild target routing for .sln, .slnx, Open Folder, and explicit project paths.</summary>
    [TestFixture]
    public class BuildSolutionPythonRoutingTests
    {
        private TempFolder _folder;

        [SetUp]
        public void SetUp()
        {
            _folder = new TempFolder();
        }

        [TearDown]
        public void TearDown()
        {
            _folder.Dispose();
        }

        [TestCase("App.sln", true)]
        [TestCase("App.slnx", true)]
        [TestCase("App.SLNX", true)]
        [TestCase("", false)]
        [TestCase(null, false)]
        public void IsSolutionFile_SupportsSlnAndSlnx(string path, bool expected)
        {
            Assert.That(BuildSolution.IsSolutionFile(path), Is.EqualTo(expected));
        }

        [TestCase("App.sln")]
        [TestCase("App.slnx")]
        public void ResolvePythonTargets_MixedSolutionWithPythonFilesInRoot_StaysOnMsBuild(string solutionFileName)
        {
            _folder.CreateFile("requirements.txt", "pytest\n");
            _folder.CreateFile("helper.py", "print(1)\n");
            string csproj = _folder.CreateFile(Path.Combine("App", "App.csproj"), "<Project />");
            string pyproj = _folder.CreateFile(Path.Combine("Py", "Py.pyproj"), "<Project />");

            var solutionProjects = new List<BuildSolution.SolutionProjectSnapshot>
            {
                new BuildSolution.SolutionProjectSnapshot("App", @"App\App.csproj", csproj),
                new BuildSolution.SolutionProjectSnapshot("Py", @"Py\Py.pyproj", pyproj)
            };

            BuildSolution.PythonTargetResolution result = BuildSolution.ResolvePythonTargetsFromSnapshot(
                null,
                _folder.Path,
                Path.Combine(_folder.Path, solutionFileName),
                null,
                solutionProjects);

            Assert.That(result.Error, Is.Null);
            Assert.That(result.Targets, Is.Empty, "mixed .sln/.slnx must stay on MSBuild");
        }

        [TestCase("App.sln")]
        [TestCase("App.slnx")]
        public void ResolvePythonTargets_PythonOnlySolution_RoutesAllPyprojProjects(string solutionFileName)
        {
            string pyproj = _folder.CreateFile(Path.Combine("Py", "Py.pyproj"), "<Project />");
            var solutionProjects = new List<BuildSolution.SolutionProjectSnapshot>
            {
                new BuildSolution.SolutionProjectSnapshot("Py", @"Py\Py.pyproj", pyproj)
            };

            BuildSolution.PythonTargetResolution result = BuildSolution.ResolvePythonTargetsFromSnapshot(
                null,
                _folder.Path,
                Path.Combine(_folder.Path, solutionFileName),
                null,
                solutionProjects);

            Assert.That(result.Error, Is.Null);
            Assert.That(result.Targets.Count, Is.EqualTo(1));
            Assert.That(result.Targets[0].PyProjectPath, Is.EqualTo(pyproj));
            Assert.That(result.Targets[0].ProjectLabel, Is.EqualTo("Py"));
        }

        [Test]
        public void ResolvePythonTargets_OpenFolderWithPythonMarker_RoutesFolder()
        {
            _folder.CreateFile("pyproject.toml", "[project]\nname='demo'\n");

            BuildSolution.PythonTargetResolution result = BuildSolution.ResolvePythonTargetsFromSnapshot(
                null, _folder.Path, string.Empty, null, null);

            Assert.That(result.Error, Is.Null);
            Assert.That(result.Targets.Count, Is.EqualTo(1));
            Assert.That(result.Targets[0].Directory, Is.EqualTo(_folder.Path));
        }

        [Test]
        public void ResolvePythonTargets_DriveRootIsOpen_FindsTheNestedProjectByItsPath()
        {
            _folder.CreateFile("pyproject.toml", "[project]\nname='demo'\n");
            string driveRoot = Path.GetPathRoot(_folder.Path);
            string relativePath = _folder.Path.Substring(driveRoot.Length);

            BuildSolution.PythonTargetResolution folder = BuildSolution.ResolvePythonTargetsFromSnapshot(
                relativePath, driveRoot, string.Empty, null, null);
            BuildSolution.PythonTargetResolution marker = BuildSolution.ResolvePythonTargetsFromSnapshot(
                Path.Combine(relativePath, "pyproject.toml"), driveRoot, string.Empty, null, null);

            Assert.That(folder.Targets.Count, Is.EqualTo(1), folder.Error);
            Assert.That(folder.Targets[0].Directory, Is.EqualTo(_folder.Path));
            Assert.That(marker.Targets.Count, Is.EqualTo(1), marker.Error);
            Assert.That(marker.Targets[0].Directory, Is.EqualTo(_folder.Path));
        }

        [TestCase(null, "root of the open folder")]
        [TestCase("Api", "'Api' is not a CMake or Python project")]
        public void DescribeMissingFolderTarget_SaysWhatToPassInsteadOfTheProject(string projectName, string expected)
        {
            string text = BuildSolution.DescribeMissingFolderTarget(projectName);

            Assert.That(text, Does.Contain(expected).And.Contain("'project_name'"));
            Assert.That(text, Does.Not.Contain("in the open solution"));
        }

        [Test]
        public void ResolvePythonTargets_ExplicitPyprojAndPyprojectToml_RouteToPython()
        {
            string pyproj = _folder.CreateFile(Path.Combine("Py", "Py.pyproj"), "<Project />");
            string pyproject = _folder.CreateFile(Path.Combine("Pkg", "pyproject.toml"), "[project]\n");

            BuildSolution.PythonTargetResolution pyprojResult = BuildSolution.ResolvePythonTargetsFromSnapshot(
                @"Py\Py.pyproj", _folder.Path, Path.Combine(_folder.Path, "App.sln"), null, null);
            BuildSolution.PythonTargetResolution tomlResult = BuildSolution.ResolvePythonTargetsFromSnapshot(
                @"Pkg\pyproject.toml", _folder.Path, Path.Combine(_folder.Path, "App.sln"), null, null);

            Assert.That(pyprojResult.Targets.Count, Is.EqualTo(1));
            Assert.That(pyprojResult.Targets[0].PyProjectPath, Is.EqualTo(pyproj));
            Assert.That(tomlResult.Targets.Count, Is.EqualTo(1));
            Assert.That(tomlResult.Targets[0].Directory, Is.EqualTo(Path.GetDirectoryName(pyproject)));
        }

        [Test]
        public void ResolvePythonTargets_ExplicitCSharpProjectNameWithPyFilesInFolder_StaysOnMsBuild()
        {
            string csproj = _folder.CreateFile(Path.Combine("MyApp", "MyApp.csproj"), "<Project />");
            _folder.CreateFile(Path.Combine("MyApp", "requirements.txt"), "pytest\n");
            _folder.CreateFile(Path.Combine("MyApp", "gen.py"), "print(1)\n");
            var matched = new List<BuildSolution.SolutionProjectSnapshot>
            {
                new BuildSolution.SolutionProjectSnapshot("MyApp", @"MyApp\MyApp.csproj", csproj)
            };

            BuildSolution.PythonTargetResolution result = BuildSolution.ResolvePythonTargetsFromSnapshot(
                "MyApp", _folder.Path, Path.Combine(_folder.Path, "App.sln"), matched, null);

            Assert.That(result.Error, Is.Null);
            Assert.That(result.Targets, Is.Empty, "a loaded .csproj of that name must build with MSBuild");
        }

        [Test]
        public void ResolvePythonTargets_MissingPyproj_ReturnsError()
        {
            BuildSolution.PythonTargetResolution result = BuildSolution.ResolvePythonTargetsFromSnapshot(
                @"Missing\App.pyproj", _folder.Path, Path.Combine(_folder.Path, "App.sln"), null, null);

            Assert.That(result.Targets, Is.Empty);
            Assert.That(result.Error, Does.Contain("not found"));
        }
    }
}
