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
    }
}
