using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Cpp;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing;
using LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Cpp;
using LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Python;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Testing
{
    /// <summary>Framework detection of a C++ test project.</summary>
    [TestFixture]
    public class CppTestFrameworkDetectorTests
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
        public async Task DetectAsync_NativeUnitTestLibrary_IsVsTestNativeWithoutAProcess()
        {
            var runner = new FakeCppProcessRunner();
            var target = CreateTarget(CreateMetadata("DynamicLibrary", true), "MathTests.dll");

            CppTestFrameworkDetection detection = await new CppTestFrameworkDetector(runner)
                .DetectAsync(target, TimeSpan.FromSeconds(5), CancellationToken.None);

            Assert.That(detection.Success, Is.True);
            Assert.That(detection.Kind, Is.EqualTo(CppTestFrameworkKind.VsTestNative));
            Assert.That(runner.Runs, Is.Empty);
        }

        [Test]
        public async Task DetectAsync_NativeUnitTestApplication_IsRejected()
        {
            var runner = new FakeCppProcessRunner();
            var target = CreateTarget(CreateMetadata("Application", true), "MathTests.exe");

            CppTestFrameworkDetection detection = await new CppTestFrameworkDetector(runner)
                .DetectAsync(target, TimeSpan.FromSeconds(5), CancellationToken.None);

            Assert.That(detection.Success, Is.False);
            Assert.That(detection.Error, Does.Contain(".dll"));
            Assert.That(runner.Runs, Is.Empty);
        }

        [TestCase("Microsoft.googletest", "GoogleTest")]
        [TestCase("catch2", "Catch2")]
        [TestCase("doctest", "Doctest")]
        [TestCase("boost_unit_test_framework.lib", "BoostTest")]
        public async Task DetectAsync_TestFrameworkReference_DecidesWithoutAProbe(string hint, string expected)
        {
            var runner = new FakeCppProcessRunner();
            var target = CreateTarget(CreateMetadata("Application", false, hint), "MathTests.exe");

            CppTestFrameworkDetection detection = await new CppTestFrameworkDetector(runner)
                .DetectAsync(target, TimeSpan.FromSeconds(5), CancellationToken.None);

            Assert.That(detection.Kind.ToString(), Is.EqualTo(expected));
            Assert.That(runner.Runs, Is.Empty, "the project metadata is enough, the binary is not asked");
        }

        [Test]
        public async Task DetectAsync_PlainApplicationWithTestInItsName_IsRejectedWithoutAProcess()
        {
            var runner = new FakeCppProcessRunner();
            var target = CreateTarget(CreateMetadata("Application", false), "ContestApp.exe");

            CppTestFrameworkDetection detection = await new CppTestFrameworkDetector(runner)
                .DetectAsync(target, TimeSpan.FromSeconds(5), CancellationToken.None);

            Assert.That(detection.Success, Is.False);
            Assert.That(detection.Error, Does.Contain("Test framework was not recognized"));
            Assert.That(runner.Runs, Is.Empty, "an ordinary application must not be started, not even with --help");
        }

        [Test]
        public async Task DetectAsync_UnrelatedPackage_IsRejectedWithoutAProbe()
        {
            var runner = new FakeCppProcessRunner();
            var target = CreateTarget(CreateMetadata("Application", false, "fmt"), "App.exe");

            CppTestFrameworkDetection detection = await new CppTestFrameworkDetector(runner)
                .DetectAsync(target, TimeSpan.FromSeconds(5), CancellationToken.None);

            Assert.That(detection.Success, Is.False);
            Assert.That(runner.Runs, Is.Empty, "only a test framework reference permits running the binary");
        }

        [Test]
        public async Task DetectAsync_AmbiguousReferences_ProbeTheBinaryWithinItsOwnTimeout()
        {
            var runner = new FakeCppProcessRunner
            {
                Responder = run => new CppProcessResult { ExitCode = 0, StdOut = "Options:\n  --gtest_filter=..." }
            };
            var target = CreateTarget(CreateMetadata("Application", false, "Microsoft.googletest", "catch2"), "MathTests.exe");

            CppTestFrameworkDetection detection = await new CppTestFrameworkDetector(runner)
                .DetectAsync(target, TimeSpan.FromSeconds(30), CancellationToken.None);

            Assert.That(detection.Kind, Is.EqualTo(CppTestFrameworkKind.GoogleTest));
            Assert.That(runner.Runs, Has.Count.EqualTo(1));
            Assert.That(runner.Runs[0].ExecutablePath, Is.EqualTo(target.TestBinaryPath));
            Assert.That(runner.Runs[0].Arguments, Is.EqualTo(new[] { "--help" }));
            Assert.That(runner.Runs[0].Timeout, Is.LessThanOrEqualTo(TimeSpan.FromSeconds(3)), "the probe never takes the whole run budget");
        }

        [Test]
        public async Task DetectAsync_ProbeResult_IsCachedByPathAndWriteTime()
        {
            var runner = new FakeCppProcessRunner
            {
                Responder = run => new CppProcessResult { ExitCode = 0, StdOut = "  --run_test=...  --log_format=..." }
            };
            var target = CreateTarget(CreateMetadata("Application", false, "Microsoft.googletest", "catch2"), "MathTests.exe");

            CppTestFrameworkKind first = (await new CppTestFrameworkDetector(runner)
                .DetectAsync(target, TimeSpan.FromSeconds(5), CancellationToken.None)).Kind;
            CppTestFrameworkKind second = (await new CppTestFrameworkDetector(runner)
                .DetectAsync(target, TimeSpan.FromSeconds(5), CancellationToken.None)).Kind;

            Assert.That(first, Is.EqualTo(CppTestFrameworkKind.BoostTest));
            Assert.That(second, Is.EqualTo(CppTestFrameworkKind.BoostTest));
            Assert.That(runner.Runs, Has.Count.EqualTo(1), "the same binary is asked only once");
        }

        [Test]
        public async Task DetectAsync_ProbeThatTimesOut_IsRejectedAndNotCached()
        {
            var runner = new FakeCppProcessRunner
            {
                Responder = run => new CppProcessResult { ExitCode = -1, TimedOut = true }
            };
            var target = CreateTarget(CreateMetadata("Application", false, "Microsoft.googletest", "catch2"), "MathTests.exe");

            var detector = new CppTestFrameworkDetector(runner);
            CppTestFrameworkDetection first = await detector.DetectAsync(target, TimeSpan.FromSeconds(5), CancellationToken.None);

            runner.Responder = run => new CppProcessResult { ExitCode = 0, StdOut = "  --dt-reporters=junit" };
            CppTestFrameworkDetection second = await detector.DetectAsync(target, TimeSpan.FromSeconds(5), CancellationToken.None);

            Assert.That(first.Success, Is.False);
            Assert.That(first.Error, Does.Contain("did not finish within 3 s"));
            Assert.That(first.Error, Does.Not.Contain("no executable was started"), "the probe did start the binary");
            Assert.That(second.Kind, Is.EqualTo(CppTestFrameworkKind.Doctest));
            Assert.That(runner.Runs, Has.Count.EqualTo(2), "a failed probe must not be remembered as an answer");
        }

        [Test]
        public async Task DetectAsync_UnrecognizedProbeOutput_SaysNoTestsRan()
        {
            var runner = new FakeCppProcessRunner
            {
                Responder = run => new CppProcessResult { ExitCode = 0, StdOut = "Usage: app [--verbose]" }
            };
            var target = CreateTarget(CreateMetadata("Application", false, "Microsoft.googletest", "catch2"), "MathTests.exe");

            CppTestFrameworkDetection detection = await new CppTestFrameworkDetector(runner)
                .DetectAsync(target, TimeSpan.FromSeconds(5), CancellationToken.None);

            Assert.That(detection.Success, Is.False);
            Assert.That(detection.Error, Does.Contain("no tests were run"));
            Assert.That(detection.Error, Does.Not.Contain("no executable was started"), "the probe did start the binary");
            Assert.That(runner.Runs, Has.Count.EqualTo(1));
        }

        [TestCase("Microsoft.googletest")]
        [TestCase("Microsoft.googletest", "catch2")]
        public async Task DetectAsync_LibraryWithFrameworkReferences_IsRejectedWithoutAProcess(params string[] hints)
        {
            var runner = new FakeCppProcessRunner();
            var target = CreateTarget(CreateMetadata("DynamicLibrary", false, hints), "MathTests.dll");

            CppTestFrameworkDetection detection = await new CppTestFrameworkDetector(runner)
                .DetectAsync(target, TimeSpan.FromSeconds(5), CancellationToken.None);

            Assert.That(detection.Success, Is.False);
            Assert.That(detection.Error, Does.Contain("test .exe"));
            Assert.That(runner.Runs, Is.Empty, "a .dll is neither started nor given to VSTest without the Native Unit Test framework");
        }

        [Test]
        public async Task DetectAsync_ApplicationReferencingATestUtilityProject_IsRejectedWithoutAProcess()
        {
            var runner = new FakeCppProcessRunner();
            var target = CreateTarget(CreateMetadata("Application", false, @"..\loggingtestutils\loggingtestutils.vcxproj"), "App.exe");

            CppTestFrameworkDetection detection = await new CppTestFrameworkDetector(runner)
                .DetectAsync(target, TimeSpan.FromSeconds(5), CancellationToken.None);

            Assert.That(detection.Success, Is.False);
            Assert.That(runner.Runs, Is.Empty, "'LoggingTestUtils' contains 'gtest' only by accident");
        }

        [TestCase("microsoft.googletest.v140.windesktop.msvcstl.static.rt-dyn", "GoogleTest")]
        [TestCase(@"..\packages\microsoft.googletest.v140.windesktop.msvcstl.static.rt-dyn.1.8.1.7\build\native\microsoft.googletest.v140.windesktop.msvcstl.static.rt-dyn.targets", "GoogleTest")]
        [TestCase("gtest.lib", "GoogleTest")]
        [TestCase("gtest_maind.lib", "GoogleTest")]
        [TestCase(@"..\googletest\gtest.vcxproj", "GoogleTest")]
        [TestCase("catch2", "Catch2")]
        [TestCase("catch2withmaind.lib", "Catch2")]
        [TestCase("doctest", "Doctest")]
        [TestCase("libboost_unit_test_framework-vc143-mt-gd-x64-1_83.lib", "BoostTest")]
        [TestCase("boost-test", "BoostTest")]
        [TestCase(@"$(vcinstalldir)unittest\lib\microsoft.visualstudio.testtools.cppunittestframework.lib", "VsTestNative")]
        [TestCase(@"..\loggingtestutils\loggingtestutils.vcxproj", "Unknown")]
        [TestCase("contestlib.lib", "Unknown")]
        [TestCase("boost_filesystem", "Unknown")]
        [TestCase("fmt", "Unknown")]
        public void ClassifyHint_ComparesWholeNameParts(string hint, string expected)
        {
            Assert.That(CppTestFrameworkDetector.ClassifyHint(hint).ToString(), Is.EqualTo(expected));
        }

        [Test]
        public async Task DetectAsync_StaticLibraryWithTestReference_IsRejectedWithoutAProcess()
        {
            var runner = new FakeCppProcessRunner();
            var target = CreateTarget(CreateMetadata("StaticLibrary", false, "Microsoft.googletest", "catch2"), "MathTests.lib");

            CppTestFrameworkDetection detection = await new CppTestFrameworkDetector(runner)
                .DetectAsync(target, TimeSpan.FromSeconds(5), CancellationToken.None);

            Assert.That(detection.Success, Is.False);
            Assert.That(detection.Error, Does.Contain(".lib"));
            Assert.That(runner.Runs, Is.Empty, "a static library is neither run nor probed");
        }

        [Test]
        public async Task DetectAsync_NativeUnitTestStaticLibrary_IsRejected()
        {
            var runner = new FakeCppProcessRunner();
            var target = CreateTarget(CreateMetadata("StaticLibrary", true), "MathTests.lib");

            CppTestFrameworkDetection detection = await new CppTestFrameworkDetector(runner)
                .DetectAsync(target, TimeSpan.FromSeconds(5), CancellationToken.None);

            Assert.That(detection.Success, Is.False);
            Assert.That(detection.Error, Does.Contain("must build a .dll"));
            Assert.That(runner.Runs, Is.Empty);
        }

        [Test]
        public void DetectAsync_NullTarget_Throws()
        {
            var detector = new CppTestFrameworkDetector(new FakeCppProcessRunner());

            Assert.ThrowsAsync<ArgumentNullException>(async () =>
                await detector.DetectAsync(null, TimeSpan.FromSeconds(5), CancellationToken.None));
        }

        [TestCase("--gtest_filter=* --gtest_output=xml:x", "GoogleTest")]
        [TestCase("  --dt-reporters=junit", "Doctest")]
        [TestCase("--run_test=* --log_format=JUNIT", "BoostTest")]
        [TestCase("Catch2 v3.4.0 command line: --reporter junit --list-tests", "Catch2")]
        [TestCase("Usage: app [--verbose]", "Unknown")]
        [TestCase("", "Unknown")]
        [TestCase(null, "Unknown")]
        public void ClassifyHelpOutput_RecognizesTheFrameworkOptions(string output, string expected)
        {
            Assert.That(CppTestFrameworkDetector.ClassifyHelpOutput(output).ToString(), Is.EqualTo(expected));
        }

        private CppTestTarget CreateTarget(VcxprojMetadata metadata, string binaryName)
        {
            string binary = _folder.CreateFile(binaryName, "binary");
            string project = _folder.CreateFile("MathTests.vcxproj", "<Project />");

            return new CppTestTarget(
                project,
                Path.Combine("Native", "MathTests.vcxproj"),
                _folder.Path,
                "Debug",
                "x64",
                metadata,
                binary);
        }

        private static VcxprojMetadata CreateMetadata(string configurationType, bool nativeUnitTest, params string[] hints)
        {
            string extension = VcxprojMetadataReader.DefaultExtension(configurationType);

            return new VcxprojMetadata(
                "Debug",
                "x64",
                "MathTests",
                configurationType,
                null,
                "MathTests",
                extension,
                nativeUnitTest,
                hints.ToList());
        }
    }
}
