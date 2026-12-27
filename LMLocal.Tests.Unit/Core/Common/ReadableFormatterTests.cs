using LMLocal.Core.Common;
using NUnit.Framework;

namespace LMLocal.Tests.Unit
{
    [TestFixture]
    public class ReadableFormatterTests
    {
        [TestCase(null, "0")]
        [TestCase(0, "0")]
        [TestCase(999, "999")]
        [TestCase(1000, "1k")]
        [TestCase(12500, "12.5k")]
        [TestCase(999000, "999k")]
        [TestCase(999949, "999.9k")]
        [TestCase(999950, "1.0M")]
        [TestCase(999999, "1.0M")]
        [TestCase(1000000, "1.0M")]
        [TestCase(3200000, "3.2M")]
        public void FormatTokens_MovesToTheNextUnitWhenRounded(int? tokens, string expected)
        {
            Assert.That(ReadableFormatter.FormatTokens(tokens), Is.EqualTo(expected));
        }

        [TestCase(-5L, "0.0s")]
        [TestCase(4200L, "4.2s")]
        [TestCase(59949L, "59.9s")]
        [TestCase(59950L, "1m 0s")]
        [TestCase(59999L, "1m 0s")]
        [TestCase(60000L, "1m 0s")]
        [TestCase(90000L, "1m 30s")]
        [TestCase(3599499L, "59m 59s")]
        [TestCase(3599500L, "1h 0m")]
        [TestCase(8100000L, "2h 15m")]
        public void FormatDuration_MovesToTheNextUnitWhenRounded(long ms, string expected)
        {
            Assert.That(ReadableFormatter.FormatDuration(ms), Is.EqualTo(expected));
        }
    }
}
