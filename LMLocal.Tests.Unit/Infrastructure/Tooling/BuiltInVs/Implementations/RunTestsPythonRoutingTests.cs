using System.IO;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Python;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>Verifies Python target resolution in RunTests: config handling, folder filtering, and display paths.</summary>
    [TestFixture]
    public class RunTestsPythonRoutingTests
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

        [Test]
        public void ResolvePythonTarget_DirectoryOrPyprojOrPyFile_DoesNotAutoInjectDashC()
        {
            _folder.CreateFile("pyproject.toml", "[tool.pytest.ini_options]\ntestpaths = ['tests']\n");
            _folder.CreateFile("setup.cfg", "[flake8]\nmax-line-length = 120\n");
            string pyproj = _folder.CreateFile("app.pyproj", "<Project />");
            string testFile = _folder.CreateFile(Path.Combine("tests", "test_app.py"), "def test_ok(): pass\n");

            string error;
            PythonTestTarget dirTarget = RunTests.ResolvePythonTarget("tests", _folder.Path, out error);
            PythonTestTarget pyprojTarget = RunTests.ResolvePythonTarget(pyproj, _folder.Path, out error);
            PythonTestTarget fileTarget = RunTests.ResolvePythonTarget(testFile, _folder.Path, out error);

            Assert.Multiple(() =>
            {
                Assert.That(dirTarget.ConfigurationFile, Is.Null, "pytest must pick pyproject.toml itself instead of forced -c setup.cfg");
                Assert.That(pyprojTarget.ConfigurationFile, Is.Null);
                Assert.That(fileTarget.ConfigurationFile, Is.Null);
                Assert.That(dirTarget.WorkingDirectory, Is.EqualTo(_folder.Path));
                Assert.That(dirTarget.StartDirectory, Is.EqualTo("tests"));
            });
        }

        [Test]
        public void ResolvePythonTarget_ExplicitConfigFile_PassesConfigurationFile()
        {
            string pytestIni = _folder.CreateFile("pytest.ini", "[pytest]\n");

            string error;
            PythonTestTarget target = RunTests.ResolvePythonTarget("pytest.ini", _folder.Path, out error);

            Assert.That(error, Is.Null);
            Assert.That(target, Is.Not.Null);
            Assert.That(target.ConfigurationFile, Is.EqualTo(pytestIni));
        }

        [Test]
        public void ResolvePythonTarget_BareCSharpProjectFolder_ReturnsNull()
        {
            _folder.CreateFile(Path.Combine("MyApp", "MyApp.csproj"), "<Project />");
            _folder.CreateFile(Path.Combine("MyApp", "Program.cs"), "class Program {}");

            string error;
            PythonTestTarget target = RunTests.ResolvePythonTarget("MyApp", _folder.Path, out error);

            Assert.That(error, Is.Null);
            Assert.That(target, Is.Null, "a .NET project folder without Python files must not be routed to Python");
        }

        [Test]
        public void ResolvePythonTarget_FolderWithOnlyNestedPyFiles_RoutesToPython()
        {
            _folder.CreateFile(Path.Combine("tests", "unit", "test_math.py"), "def test_add(): assert 1 + 1 == 2\n");

            string error;
            PythonTestTarget target = RunTests.ResolvePythonTarget("tests", _folder.Path, out error);

            Assert.That(error, Is.Null);
            Assert.That(target, Is.Not.Null);
            Assert.That(target.WorkingDirectory, Is.EqualTo(_folder.Path));
            Assert.That(target.StartDirectory, Is.EqualTo("tests"));
            Assert.That(target.TargetArgument, Is.EqualTo("tests"));
        }

        [Test]
        public void ResolvePythonTarget_DotDirectory_UsesDotAsDisplayPath()
        {
            _folder.CreateFile("test_root.py", "def test_ok(): pass\n");

            string error;
            PythonTestTarget target = RunTests.ResolvePythonTarget(".", _folder.Path, out error);

            Assert.That(error, Is.Null);
            Assert.That(target, Is.Not.Null);
            Assert.That(target.DisplayPath, Is.EqualTo("."));
        }

        [Test]
        public void ResolvePythonTarget_SinglePyFile_SetsDirectUnittestFileWithoutDiscoveryPattern()
        {
            string testFile = _folder.CreateFile(Path.Combine("tests", "test_app.py"), "import unittest\n");
            _folder.CreateFile(Path.Combine("tests", "sub", "test_app.py"), "import unittest\n");

            string error;
            PythonTestTarget target = RunTests.ResolvePythonTarget(testFile, _folder.Path, out error);

            string expectedRelative = Path.Combine("tests", "test_app.py");
            Assert.Multiple(() =>
            {
                Assert.That(error, Is.Null);
                Assert.That(target, Is.Not.Null);
                Assert.That(target.WorkingDirectory, Is.EqualTo(_folder.Path));
                Assert.That(target.TargetArgument, Is.EqualTo(expectedRelative));
                Assert.That(target.UnittestTargetFile, Is.EqualTo(expectedRelative));
                Assert.That(target.DiscoveryPattern, Is.Null);
            });
        }

        [Test]
        public void ResolvePythonTarget_PyprojWithUnittestSettings_ReadsRootAndPattern()
        {
            string pyproj = _folder.CreateFile(
                "app.pyproj",
                "<Project><PropertyGroup><UnitTestRootDirectory>tests</UnitTestRootDirectory><UnitTestPattern>*_test.py</UnitTestPattern></PropertyGroup></Project>");

            string error;
            PythonTestTarget target = RunTests.ResolvePythonTarget(pyproj, _folder.Path, out error);

            Assert.That(error, Is.Null);
            Assert.That(target.StartDirectory, Is.EqualTo("tests"));
            Assert.That(target.DiscoveryPattern, Is.EqualTo("*_test.py"));
        }
    }
}
