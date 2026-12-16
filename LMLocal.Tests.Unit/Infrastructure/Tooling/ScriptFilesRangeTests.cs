using System.Collections.Generic;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>The line window of get_script and read_scratch: defaults, bounds and a start_line at the end of the Int32 range.</summary>
    [TestFixture]
    public class ScriptFilesRangeTests
    {
        private static Dictionary<string, object> Params(params (string Key, object Value)[] pairs)
        {
            var parameters = new Dictionary<string, object>();
            foreach (var pair in pairs)
                parameters[pair.Key] = pair.Value;
            return parameters;
        }

        [Test]
        public void NoBounds_UsesTheDefaultWindow()
        {
            Assert.That(ScriptFiles.ReadRange(Params(), out int start, out int end), Is.Null);
            Assert.That(start, Is.EqualTo(1));
            Assert.That(end, Is.EqualTo(ScriptFiles.DefaultWindowLines));
        }

        [Test]
        public void EndOmitted_DefaultsToTheStartPlusTheWindow()
        {
            Assert.That(ScriptFiles.ReadRange(Params(("start_line", 10)), out int start, out int end), Is.Null);
            Assert.That(start, Is.EqualTo(10));
            Assert.That(end, Is.EqualTo(10 + ScriptFiles.DefaultWindowLines - 1));
        }

        [Test]
        public void EndBeyondTheMaximumWindow_IsLimitedToTheWindow()
        {
            Assert.That(ScriptFiles.ReadRange(Params(("start_line", 10), ("end_line", 1000)), out int start, out int end), Is.Null);
            Assert.That(start, Is.EqualTo(10));
            Assert.That(end, Is.EqualTo(10 + ScriptFiles.MaxWindowLines - 1));
        }

        [TestCase(int.MaxValue)]
        [TestCase(int.MaxValue - 10)]
        [TestCase(int.MaxValue - 199)]
        public void StartNearInt32Max_WithoutEnd_DoesNotOverflow(int startLine)
        {
            Assert.That(ScriptFiles.ReadRange(Params(("start_line", startLine)), out int start, out int end), Is.Null);
            Assert.That(start, Is.EqualTo(startLine));
            Assert.That(end, Is.EqualTo(int.MaxValue));
        }

        [Test]
        public void StartAtInt32Max_WithExplicitEnd_LimitsTheWindowWithoutOverflow()
        {
            Assert.That(ScriptFiles.ReadRange(Params(("start_line", int.MaxValue), ("end_line", int.MaxValue)), out int start, out int end), Is.Null);
            Assert.That(start, Is.EqualTo(int.MaxValue));
            Assert.That(end, Is.EqualTo(int.MaxValue));
        }

        [Test]
        public void ExplicitEndBeforeStart_IsRejected()
        {
            Assert.That(
                ScriptFiles.ReadRange(Params(("start_line", 100), ("end_line", 90)), out _, out _),
                Is.EqualTo("'end_line' must be at or after 'start_line'."));
        }

        [Test]
        public void StartAtInt32Max_WithSmallerEnd_IsRejected()
        {
            Assert.That(
                ScriptFiles.ReadRange(Params(("start_line", int.MaxValue), ("end_line", 5)), out _, out _),
                Is.EqualTo("'end_line' must be at or after 'start_line'."));
        }

        [Test]
        public void NonIntegerBounds_AreReportedInTheGitParamsWording()
        {
            Assert.That(
                ScriptFiles.ReadRange(Params(("start_line", "abc")), out _, out _),
                Is.EqualTo("Parameter 'start_line' must be an integer."));
            Assert.That(
                ScriptFiles.ReadRange(Params(("end_line", "1.0")), out _, out _),
                Is.EqualTo("Parameter 'end_line' must be an integer."));
        }

        [Test]
        public void OutOfRangeBounds_AreReportedInTheGitParamsWording()
        {
            Assert.That(
                ScriptFiles.ReadRange(Params(("start_line", 0)), out _, out _),
                Is.EqualTo("Parameter 'start_line' must be between 1 and 2147483647."));
            Assert.That(
                ScriptFiles.ReadRange(Params(("end_line", 0)), out _, out _),
                Is.EqualTo("Parameter 'end_line' must be between 1 and 2147483647."));
        }
    }
}
