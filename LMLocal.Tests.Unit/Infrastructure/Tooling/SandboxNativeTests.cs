using System;
using System.Threading;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>Tests of the native sandbox helpers that need no AppContainer.</summary>
    [TestFixture]
    public class SandboxNativeTests
    {
        [TestCase(Timeout.Infinite, 0xFFFFFFFFu)]
        [TestCase(-5, 0xFFFFFFFFu)]
        [TestCase(0, 0u)]
        [TestCase(3000, 3000u)]
        public void ToWaitMilliseconds_NegativeIsInfinite(int milliseconds, uint expected)
        {
            Assert.That(SandboxHost.ToWaitMilliseconds(milliseconds), Is.EqualTo(expected));
        }

        [TestCase(0u, 0)]
        [TestCase(1u, 3)]
        [TestCase(0x102u, 1)]
        [TestCase(0xFFFFFFFFu, 2)]
        [TestCase(0x80u, 2)]
        public void ToWaitResult_MapsTheWaitOutcome(uint waitResult, int expected)
        {
            Assert.That(SandboxHost.ToWaitResult(waitResult), Is.EqualTo((SandboxWaitResult)expected));
        }

        [Test]
        public void HResultFromWin32_CarriesTheWin32Facility()
        {
            Assert.That(SandboxHost.HResultFromWin32(2), Is.EqualTo(unchecked((int)0x80070002)));
            Assert.That(SandboxHost.HResultFromWin32(535), Is.EqualTo(unchecked((int)0x80070217)));
        }

        [Test]
        public void Start_CancelledToken_ThrowsBeforeCreatingAnything()
        {
            using (var stop = new CancellationTokenSource())
            {
                stop.Cancel();

                Assert.Throws<OperationCanceledException>(() => new SandboxHost().Start("missing.exe", null, "S-1-15-2-1", 0, stop.Token));
            }
        }
    }
}
