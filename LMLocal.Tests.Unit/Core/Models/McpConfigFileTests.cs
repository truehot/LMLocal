using LMLocal.Core.Models;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Core.Models
{
    /// <summary>
    /// The approval mode belongs to the value of the MCP configuration: a dialog save or a comparison that ignored it
    /// would silently drop the choice of the user.
    /// </summary>
    [TestFixture]
    public class McpConfigFileTests
    {
        [Test]
        public void Equals_SameApprovalMode_AreEqual()
        {
            var one = new McpConfigFile { EnableMcp = true, McpServersJson = "{}", McpApprovalMode = McpApprovalModes.Ask };
            var other = new McpConfigFile { EnableMcp = true, McpServersJson = "{}", McpApprovalMode = McpApprovalModes.Ask };

            Assert.That(one, Is.EqualTo(other));
            Assert.That(one.GetHashCode(), Is.EqualTo(other.GetHashCode()));
        }

        [Test]
        public void Equals_DifferentApprovalMode_AreNotEqual()
        {
            var ask = new McpConfigFile { EnableMcp = true, McpApprovalMode = McpApprovalModes.Ask };
            var allow = new McpConfigFile { EnableMcp = true, McpApprovalMode = McpApprovalModes.Allow };

            Assert.That(ask, Is.Not.EqualTo(allow));
            Assert.That(ask.GetHashCode(), Is.Not.EqualTo(allow.GetHashCode()), "the mode takes part in the hash");
        }

        [Test]
        public void Equals_MissingAndAsk_AreNotEqual()
        {
            var missing = new McpConfigFile { EnableMcp = true };
            var ask = new McpConfigFile { EnableMcp = true, McpApprovalMode = McpApprovalModes.Ask };

            Assert.That(missing, Is.Not.EqualTo(ask), "a file written before the setting existed differs from one that asks");
        }

        [TestCase(null, McpApprovalModes.Ask)]
        [TestCase("", McpApprovalModes.Ask)]
        [TestCase("allow", McpApprovalModes.Allow)]
        [TestCase(" SESSION ", McpApprovalModes.Session)]
        [TestCase("ASK", McpApprovalModes.Ask)]
        [TestCase("sometimes", McpApprovalModes.Ask)]
        public void Normalize_UnknownOrMissingValue_FallsBackToAsk(string value, string expected)
        {
            Assert.That(McpApprovalModes.Normalize(value), Is.EqualTo(expected));
        }
    }
}
