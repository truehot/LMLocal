using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Infrastructure.Security;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    [TestFixture]
    public class ApiKeyFileLockTests
    {
        private string _folder;

        [SetUp]
        public void SetUp()
        {
            _folder = Path.Combine(Path.GetTempPath(), "lmlocal-key-lock-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_folder);
        }

        [TearDown]
        public void TearDown()
        {
            try { Directory.Delete(_folder, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        [Test]
        public async Task AcquireAsync_ReturnsAnExclusiveHandle()
        {
            var fileLock = new ApiKeyFileLock(Path.Combine(_folder, "api-keys.lock"));

            using (var handle = await fileLock.AcquireAsync())
            {
                Assert.That(handle.CanWrite, Is.True);
            }

            Assert.That(File.Exists(Path.Combine(_folder, "api-keys.lock")), Is.True);
        }

        [Test]
        public void AcquireAsync_Throws_WhenAnotherHandleKeepsTheLock()
        {
            string path = Path.Combine(_folder, "api-keys.lock");
            var fileLock = new ApiKeyFileLock(path, TimeSpan.FromMilliseconds(300));
            var stopwatch = Stopwatch.StartNew();

            using (new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.That(async () => await fileLock.AcquireAsync(), Throws.TypeOf<IOException>());
            }

            stopwatch.Stop();
            Assert.That(stopwatch.Elapsed, Is.GreaterThanOrEqualTo(TimeSpan.FromMilliseconds(250)));
        }

        [Test]
        public async Task AcquireAsync_Succeeds_AfterTheOtherHandleIsReleased()
        {
            string path = Path.Combine(_folder, "api-keys.lock");
            var fileLock = new ApiKeyFileLock(path, TimeSpan.FromSeconds(2));

            var holder = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var release = Task.Run(async () =>
            {
                await Task.Delay(150);
                holder.Dispose();
            });

            using (var handle = await fileLock.AcquireAsync())
            {
                Assert.That(handle, Is.Not.Null);
            }

            await release;
        }

        [Test]
        public void ResolveSettingsFilePath_EndsWithTheSettingsFileName()
        {
            var settings = new Mock<ISettingsManager>();
            settings.Setup(m => m.LocalAppDataFolder).Returns("LMLocalChat");
            settings.Setup(m => m.LocalAppSettingFileName).Returns("settings.json");

            string path = ApiKeyFileLock.ResolveSettingsFilePath(settings.Object);

            Assert.That(Path.GetFileName(path), Is.EqualTo("settings.json"));
            Assert.That(Path.GetFileName(Path.GetDirectoryName(path)), Is.EqualTo("LMLocalChat"));
        }
    }
}
