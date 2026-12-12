using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using LMLocal.Infrastructure.Syntax;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Python;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Python
{
    /// <summary>Real-interpreter integration tests; skipped cleanly when Python 3.8+ is not installed on the machine.</summary>
    [TestFixture]
    public class PythonIntegrationTests
    {
        private TempFolder _folder;
        private PythonExecutable _python;

        [SetUp]
        public void SetUp()
        {
            // NUnit skips TearDown when SetUp throws, so the folder is created only after Assert.Ignore.
            string error;
            if (!PythonExecutableLocator.Shared.TryLocateGlobal(out _python, out error))
                Assert.Ignore("Python 3.8+ is not installed on this machine: " + error);

            _folder = new TempFolder();
        }

        [TearDown]
        public void TearDown()
        {
            _folder?.Dispose();
            _folder = null;
        }

        [Test]
        public void SyntaxChecker_RealPython_ValidatesCyrillicAndCatchesSyntaxError()
        {
            var checker = new PythonSyntaxChecker();

            List<SyntaxError> validErrors;
            Assert.That(checker.IsSyntaxValid("# привет мир\nprint('тест')\n", out validErrors), Is.True);
            Assert.That(validErrors, Is.Empty);

            List<SyntaxError> invalidErrors;
            Assert.That(checker.IsSyntaxValid("def broken(\n    pass\n", out invalidErrors), Is.False);
            Assert.That(invalidErrors.Count, Is.EqualTo(1));
            Assert.That(invalidErrors[0].Id, Is.EqualTo("PY-SYNTAX"));
        }

        [Test]
        public void BuildChecker_RealPython_CompilesInMemoryWithoutPycacheAndSkipsEnvVenv()
        {
            _folder.CreateFile("ok.py", "# кириллица\nx = 1 + 2\n");
            _folder.CreateFile(Path.Combine("src", "env", "cfg.py"), "VALUE = 1\n");
            _folder.CreateFile(Path.Combine("env", "pyvenv.cfg"), "home = C:\\Python313\n");
            _folder.CreateFile(Path.Combine("env", "Lib", "broken.py"), "def broken(:\n");

            var locator = new FakePythonExecutableLocator { Executable = _python };
            var checker = new PythonBuildChecker(locator, new PythonProcessRunner());
            var target = new PythonBuildTarget(_folder.Path, null, "App");

            PythonCheckResult clean = checker.CheckAsync(target, _folder.Path, TimeSpan.FromSeconds(30), CancellationToken.None).GetAwaiter().GetResult();
            Assert.That(clean.Success, Is.True, clean.ErrorMessage);
            Assert.That(Directory.Exists(Path.Combine(_folder.Path, "__pycache__")), Is.False, "compile check must not write __pycache__");

            _folder.CreateFile("bad.py", "def f(:\n");
            PythonCheckResult broken = checker.CheckAsync(target, _folder.Path, TimeSpan.FromSeconds(30), CancellationToken.None).GetAwaiter().GetResult();
            Assert.That(broken.Success, Is.False);
            Assert.That(broken.Messages.Count, Is.EqualTo(1));
            Assert.That(broken.Messages[0].File, Is.EqualTo("bad.py"));
        }

        [Test]
        public void TestRunner_RealUnittest_HandlesPassingSkippedExpectedFailureAndZeroMatch()
        {
            _folder.CreateFile("test_sample.py",
                "import unittest\n" +
                "class SampleTests(unittest.TestCase):\n" +
                "    def test_pass(self):\n" +
                "        self.assertEqual(2 + 2, 4)\n" +
                "    @unittest.skip('later')\n" +
                "    def test_skip(self):\n" +
                "        pass\n" +
                "    @unittest.expectedFailure\n" +
                "    def test_xfail(self):\n" +
                "        self.fail('expected')\n");

            var locator = new FakePythonExecutableLocator { Executable = _python };
            var detector = new FakePythonTestRunnerDetector { Kind = PythonTestRunnerKind.Unittest };
            var runner = new PythonTestRunner(locator, new PythonProcessRunner(), detector);
            var target = new PythonTestTarget(_folder.Path, _folder.Path, "test_sample.py", targetArgument: "test_sample.py", unittestTargetFile: "test_sample.py");

            PythonTestRunSummary all = runner.RunAsync(target, null, false, TimeSpan.FromSeconds(30), CancellationToken.None).GetAwaiter().GetResult();
            Assert.Multiple(() =>
            {
                Assert.That(all.Success, Is.True, all.ErrorText);
                Assert.That(all.Total, Is.EqualTo(3));
                Assert.That(all.Passed, Is.EqualTo(1));
                Assert.That(all.Failed, Is.Zero);
                Assert.That(all.Skipped, Is.EqualTo(2));
            });

            PythonTestRunSummary none = runner.RunAsync(target, "NoSuchTest", false, TimeSpan.FromSeconds(30), CancellationToken.None).GetAwaiter().GetResult();
            Assert.Multiple(() =>
            {
                Assert.That(none.Success, Is.False);
                Assert.That(none.Total, Is.Zero);
                Assert.That(none.ErrorText, Is.EqualTo("0 tests matched filter 'NoSuchTest'."));
            });
        }

        [Test]
        public void TestRunner_RealUnittest_SupportsBothPlainTestFolderAndPackageTestFolder()
        {
            _folder.CreateFile(Path.Combine("mypkg", "__init__.py"), "VALUE = 42\n");
            _folder.CreateFile(Path.Combine("plain_tests", "test_plain.py"),
                "import unittest\nfrom mypkg import VALUE\nclass PlainTests(unittest.TestCase):\n    def test_v(self): self.assertEqual(VALUE, 42)\n");

            _folder.CreateFile(Path.Combine("pkg_tests", "__init__.py"), "");
            _folder.CreateFile(Path.Combine("pkg_tests", "helper.py"), "EXTRA = 7\n");
            _folder.CreateFile(Path.Combine("pkg_tests", "test_pkg.py"),
                "import unittest\nfrom mypkg import VALUE\nfrom .helper import EXTRA\nclass PkgTests(unittest.TestCase):\n    def test_rel(self): self.assertEqual(VALUE + EXTRA, 49)\n");

            var locator = new FakePythonExecutableLocator { Executable = _python };
            var detector = new FakePythonTestRunnerDetector { Kind = PythonTestRunnerKind.Unittest };
            var runner = new PythonTestRunner(locator, new PythonProcessRunner(), detector);

            PythonTestRunSummary plain = runner.RunAsync(
                new PythonTestTarget(_folder.Path, _folder.Path, "plain_tests", startDirectory: "plain_tests"),
                null, false, TimeSpan.FromSeconds(30), CancellationToken.None).GetAwaiter().GetResult();

            PythonTestRunSummary pkg = runner.RunAsync(
                new PythonTestTarget(_folder.Path, _folder.Path, "pkg_tests", startDirectory: "pkg_tests"),
                null, false, TimeSpan.FromSeconds(30), CancellationToken.None).GetAwaiter().GetResult();

            Assert.Multiple(() =>
            {
                Assert.That(plain.Success, Is.True, plain.ErrorText);
                Assert.That(plain.Passed, Is.EqualTo(1));
                Assert.That(pkg.Success, Is.True, pkg.ErrorText);
                Assert.That(pkg.Passed, Is.EqualTo(1));
            });
        }

        [Test]
        public void TestRunner_RealUnittest_SingleFileDoesNotRunSameNamedFilesInSubfolders()
        {
            string topFile = _folder.CreateFile(
                Path.Combine("tests", "test_same.py"),
                "import unittest\nclass TopTests(unittest.TestCase):\n    def test_top(self): self.assertEqual(1, 1)\n");
            _folder.CreateFile(
                Path.Combine("tests", "sub", "test_same.py"),
                "import unittest\nclass SubTests(unittest.TestCase):\n    def test_sub_should_not_run(self): self.fail('subfolder file ran')\n");

            string error;
            PythonTestTarget target = LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations.RunTests.ResolvePythonTarget(topFile, _folder.Path, out error);
            Assert.That(error, Is.Null);
            Assert.That(target, Is.Not.Null);

            var locator = new FakePythonExecutableLocator { Executable = _python };
            var detector = new FakePythonTestRunnerDetector { Kind = PythonTestRunnerKind.Unittest };
            var runner = new PythonTestRunner(locator, new PythonProcessRunner(), detector);

            PythonTestRunSummary summary = runner.RunAsync(target, null, false, TimeSpan.FromSeconds(30), CancellationToken.None).GetAwaiter().GetResult();

            Assert.Multiple(() =>
            {
                Assert.That(summary.Success, Is.True, summary.ErrorText);
                Assert.That(summary.Total, Is.EqualTo(1));
                Assert.That(summary.Passed, Is.EqualTo(1));
                Assert.That(summary.Failed, Is.Zero);
            });
        }

        [Test]
        public void TestRunner_RealUnittest_MultipleSubtestFailuresReportAccurateTestCounts()
        {
            string file = _folder.CreateFile(
                "test_subtests.py",
                "import unittest\n" +
                "class SubTests(unittest.TestCase):\n" +
                "    def test_ok(self):\n" +
                "        self.assertEqual(1, 1)\n" +
                "    def test_three_sub_failures(self):\n" +
                "        for i in range(3):\n" +
                "            with self.subTest(i=i):\n" +
                "                self.assertEqual(i, 99)\n" +
                "    def test_two_sub_skips(self):\n" +
                "        for i in range(2):\n" +
                "            with self.subTest(i=i):\n" +
                "                self.skipTest('skip')\n");

            string error;
            PythonTestTarget target = LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations.RunTests.ResolvePythonTarget(file, _folder.Path, out error);
            Assert.That(error, Is.Null);

            var locator = new FakePythonExecutableLocator { Executable = _python };
            var detector = new FakePythonTestRunnerDetector { Kind = PythonTestRunnerKind.Unittest };
            var runner = new PythonTestRunner(locator, new PythonProcessRunner(), detector);

            PythonTestRunSummary summary = runner.RunAsync(target, null, false, TimeSpan.FromSeconds(30), CancellationToken.None).GetAwaiter().GetResult();

            Assert.Multiple(() =>
            {
                Assert.That(summary.Success, Is.False);
                Assert.That(summary.Total, Is.EqualTo(3));
                Assert.That(summary.Passed, Is.EqualTo(1));
                Assert.That(summary.Failed, Is.EqualTo(1));
                Assert.That(summary.Skipped, Is.EqualTo(1));
                Assert.That(summary.Output, Does.Contain("(i=0)"));
                Assert.That(summary.Output, Does.Contain("(i=2)"));
            });
        }
    }
}
