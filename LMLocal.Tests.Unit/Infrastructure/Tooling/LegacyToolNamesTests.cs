using System.Collections.Generic;
using LMLocal.Infrastructure.Tooling;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>Renamed tools of an older user configuration keep their meaning.</summary>
    [TestFixture]
    public class LegacyToolNamesTests
    {
        [Test]
        public void Normalize_MapsTheOldOverviewName()
        {
            Assert.That(LegacyToolNames.Normalize("get_solution_overview"), Is.EqualTo("get_workspace_overview"));
            Assert.That(LegacyToolNames.Normalize("find_files"), Is.EqualTo("find_files"));
            Assert.That(LegacyToolNames.Normalize(null), Is.Null);
        }

        [Test]
        public void NormalizeList_ReplacesTheOldNameInPlace()
        {
            var names = new List<string> { "get_solution_overview", "read_file_lines" };

            LegacyToolNames.NormalizeList(names);

            Assert.That(names, Is.EqualTo(new[] { "get_workspace_overview", "read_file_lines" }));
        }

        [Test]
        public void NormalizeText_ReplacesTheOldNameInsideAPrompt()
        {
            Assert.That(
                LegacyToolNames.NormalizeText("Call get_solution_overview once."),
                Is.EqualTo("Call get_workspace_overview once."));
        }
    }
}
