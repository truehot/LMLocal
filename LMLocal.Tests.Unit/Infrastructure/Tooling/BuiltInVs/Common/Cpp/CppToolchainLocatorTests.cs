using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Cpp;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Cpp
{
    /// <summary>Search order and cache of <see cref="CppToolchainLocator"/>.</summary>
    [TestFixture]
    public class CppToolchainLocatorTests
    {
        private const string VsTestRelativePath = @"CommonExtensions\Microsoft\TestWindow\vstest.console.exe";

        private string _root;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "lmlocal_cpp_locator_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        [TearDown]
        public void TearDown()
        {
            try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
            catch (Exception) { }
        }

        [Test]
        public async Task TryLocateVsTestAsync_PathNextToVisualStudio_IsUsedWithoutStartingVsWhere()
        {
            string ideDirectory = Path.Combine(_root, "Common7", "IDE");
            string vsTest = CreateFile(Path.Combine(ideDirectory, VsTestRelativePath));
            var runner = new FakeCppProcessRunner();
            var locator = CreateLocator(runner, new[] { ideDirectory }, Path.Combine(_root, "vswhere.exe"));

            CppToolchainLocateResult result = await locator.TryLocateVsTestAsync(TimeSpan.FromSeconds(5), CancellationToken.None);

            Assert.That(result.Success, Is.True);
            Assert.That(result.Path, Is.EqualTo(vsTest));
            Assert.That(runner.Runs, Is.Empty, "the installer must not be started when the running IDE has the tool");
        }

        [Test]
        public async Task TryLocateVsTestAsync_UsesVsWhereWithSeparateArgumentsAndCachesThePath()
        {
            string vsTest = CreateFile(Path.Combine(_root, "VS", VsTestRelativePath));
            string vsWhere = CreateFile(Path.Combine(_root, "Installer", "vswhere.exe"));
            var runner = new FakeCppProcessRunner { Result = new CppProcessResult { ExitCode = 0, StdOut = vsTest + Environment.NewLine } };
            var locator = CreateLocator(runner, new string[0], vsWhere);

            CppToolchainLocateResult first = await locator.TryLocateVsTestAsync(TimeSpan.FromSeconds(5), CancellationToken.None);
            CppToolchainLocateResult second = await locator.TryLocateVsTestAsync(TimeSpan.FromSeconds(5), CancellationToken.None);

            Assert.That(first.Path, Is.EqualTo(vsTest));
            Assert.That(second.Path, Is.EqualTo(vsTest));
            Assert.That(runner.Runs, Has.Count.EqualTo(1), "a found path is cached for the session");
            Assert.That(runner.Runs[0].ExecutablePath, Is.EqualTo(vsWhere));
            Assert.That(runner.Runs[0].Arguments, Is.EqualTo(new[]
            {
                "-latest", "-products", "*", "-find", @"Common7\IDE\" + VsTestRelativePath
            }));
        }

        [Test]
        public async Task TryLocateVsTestAsync_VsWhereFails_FallsBackToPath()
        {
            string vsTest = CreateFile(Path.Combine(_root, "bin", "vstest.console.exe"));
            string vsWhere = CreateFile(Path.Combine(_root, "Installer", "vswhere.exe"));
            var runner = new FakeCppProcessRunner { Result = new CppProcessResult { ExitCode = 1, StdErr = "not found" } };
            var locator = CreateLocator(runner, new string[0], vsWhere, new[] { vsTest });

            CppToolchainLocateResult result = await locator.TryLocateVsTestAsync(TimeSpan.FromSeconds(5), CancellationToken.None);

            Assert.That(result.Path, Is.EqualTo(vsTest));
        }

        [Test]
        public async Task TryLocateVsTestAsync_EmptyVsWhereResult_KeepsLookingOnPath()
        {
            string vsTest = CreateFile(Path.Combine(_root, "bin", "vstest.console.exe"));
            string vsWhere = CreateFile(Path.Combine(_root, "Installer", "vswhere.exe"));
            var runner = new FakeCppProcessRunner { Result = new CppProcessResult { ExitCode = 0, StdOut = "   " } };
            var locator = CreateLocator(runner, new string[0], vsWhere, new[] { vsTest });

            CppToolchainLocateResult result = await locator.TryLocateVsTestAsync(TimeSpan.FromSeconds(5), CancellationToken.None);

            Assert.That(result.Path, Is.EqualTo(vsTest));
        }

        [Test]
        public async Task TryLocateVsTestAsync_MicrosoftStoreAliasOnPath_IsSkipped()
        {
            string storeAlias = CreateFile(Path.Combine(_root, @"Microsoft\WindowsApps\vstest.console.exe"));
            string real = CreateFile(Path.Combine(_root, "VS", VsTestRelativePath));
            string vsWhere = CreateFile(Path.Combine(_root, "Installer", "vswhere.exe"));
            var runner = new FakeCppProcessRunner { Result = new CppProcessResult { ExitCode = 0, StdOut = string.Empty } };
            var locator = CreateLocator(runner, new string[0], vsWhere, new[] { storeAlias, real });

            CppToolchainLocateResult result = await locator.TryLocateVsTestAsync(TimeSpan.FromSeconds(5), CancellationToken.None);

            Assert.That(result.Path, Is.EqualTo(real));
        }

        [Test]
        public async Task TryLocateVsTestAsync_NothingFound_ReturnsMissingToolError()
        {
            string vsWhere = CreateFile(Path.Combine(_root, "Installer", "vswhere.exe"));
            var runner = new FakeCppProcessRunner { Result = new CppProcessResult { ExitCode = 0, StdOut = string.Empty } };
            var locator = CreateLocator(runner, new string[0], vsWhere, new string[0]);

            CppToolchainLocateResult result = await locator.TryLocateVsTestAsync(TimeSpan.FromSeconds(5), CancellationToken.None);

            Assert.That(result.Success, Is.False);
            Assert.That(result.Error, Is.EqualTo(CppToolchainLocator.MissingVsTestError));
        }

        [Test]
        public async Task TryLocateVsTestAsync_VsWhereTimeout_ReportsTheBudgetAndIsNotCached()
        {
            string vsWhere = CreateFile(Path.Combine(_root, "Installer", "vswhere.exe"));
            string vsTest = CreateFile(Path.Combine(_root, "VS", VsTestRelativePath));
            var runner = new FakeCppProcessRunner
            {
                Result = new CppProcessResult { ExitCode = -1, TimedOut = true, StdOut = string.Empty }
            };
            var locator = CreateLocator(runner, new string[0], vsWhere, new string[0]);

            CppToolchainLocateResult first = await locator.TryLocateVsTestAsync(TimeSpan.FromSeconds(5), CancellationToken.None);

            runner.Result = new CppProcessResult { ExitCode = 0, StdOut = vsTest };
            CppToolchainLocateResult second = await locator.TryLocateVsTestAsync(TimeSpan.FromSeconds(5), CancellationToken.None);

            Assert.That(first.Success, Is.False);
            Assert.That(first.Error, Does.Contain("ran out of time"));
            Assert.That(second.Path, Is.EqualTo(vsTest), "a timed-out search must not be remembered as 'tool not found'");
            Assert.That(runner.Runs, Has.Count.EqualTo(2));
        }

        [Test]
        public async Task TryLocateVsTestAsync_Cancellation_ThrowsAndIsNotCached()
        {
            string vsWhere = CreateFile(Path.Combine(_root, "Installer", "vswhere.exe"));
            var runner = new FakeCppProcessRunner();
            var locator = CreateLocator(runner, new string[0], vsWhere);

            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                Assert.CatchAsync<OperationCanceledException>(async () =>
                    await locator.TryLocateVsTestAsync(TimeSpan.FromSeconds(5), cancellation.Token));
            }

            string vsTest = CreateFile(Path.Combine(_root, "VS", VsTestRelativePath));
            runner.Responder = run => new CppProcessResult { ExitCode = 0, StdOut = vsTest };

            CppToolchainLocateResult result = await locator.TryLocateVsTestAsync(TimeSpan.FromSeconds(5), CancellationToken.None);

            Assert.That(result.Path, Is.EqualTo(vsTest));
        }

        [Test]
        public async Task TryLocateVsTestAsync_PassesTheRemainingBudgetToVsWhere()
        {
            string vsWhere = CreateFile(Path.Combine(_root, "Installer", "vswhere.exe"));
            var runner = new FakeCppProcessRunner { Result = new CppProcessResult { ExitCode = 0, StdOut = string.Empty } };
            var locator = CreateLocator(runner, new string[0], vsWhere, new string[0]);

            await locator.TryLocateVsTestAsync(TimeSpan.FromSeconds(4), CancellationToken.None);

            Assert.That(runner.Runs.Single().Timeout, Is.GreaterThan(TimeSpan.Zero));
            Assert.That(runner.Runs.Single().Timeout, Is.LessThanOrEqualTo(TimeSpan.FromSeconds(4)));
        }

        [Test]
        public async Task TryLocateVsTestAsync_ZeroBudget_ReturnsErrorWithoutStartingAnyProcess()
        {
            string vsWhere = CreateFile(Path.Combine(_root, "Installer", "vswhere.exe"));
            var runner = new FakeCppProcessRunner();
            var locator = CreateLocator(runner, new string[0], vsWhere);

            CppToolchainLocateResult result = await locator.TryLocateVsTestAsync(TimeSpan.Zero, CancellationToken.None);

            Assert.That(result.Success, Is.False);
            Assert.That(runner.Runs, Is.Empty);
        }

        private CppToolchainLocator CreateLocator(
            FakeCppProcessRunner runner,
            IReadOnlyList<string> visualStudioDirectories,
            string vsWherePath,
            IReadOnlyList<string> pathCandidates = null)
        {
            return new CppToolchainLocator(
                runner,
                () => visualStudioDirectories,
                () => vsWherePath,
                () => pathCandidates ?? new string[0]);
        }

        private string CreateFile(string path)
        {
            string directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            File.WriteAllText(path, string.Empty);
            return path;
        }
    }
}
