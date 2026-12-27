using System.Linq;
using LMLocal.Infrastructure.Tooling.Mcp;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Mcp
{
    /// <summary>
    /// The name the model sees for an MCP tool: the prefix of its server, only characters the chat API accepts, and a suffix
    /// that keeps two servers or two tools with look-alike names apart.
    /// </summary>
    [TestFixture]
    public class McpToolNamesTests
    {
        private const string Allowed = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789_-";

        [Test]
        public void Build_PlainName_IsThePrefixAndBothNames()
        {
            Assert.That(McpToolNames.Build("github", "run_command"), Is.EqualTo("mcp__github__run_command"));
            Assert.That(McpToolNames.Build("docs", "search"), Is.EqualTo("mcp__docs__search"));
        }

        [TestCase("my server", "files.read")]
        [TestCase("мой сервер", "поиск")]
        [TestCase("docs.api v2", "get/page")]
        public void Build_UnusualCharacters_GivesOnlyAllowedOnesAndAHash(string server, string tool)
        {
            string name = McpToolNames.Build(server, tool);

            Assert.That(name.All(c => Allowed.IndexOf(c) >= 0), Is.True, "only the characters the chat API accepts remain");
            Assert.That(name, Does.StartWith("mcp__" + Sanitize(server) + "__" + Sanitize(tool)));
            Assert.That(name, Does.Match("_[0-9a-f]{8}$"), "a replaced character costs a hash");
        }

        [Test]
        public void Build_HashOfReplacedCharacters_MatchesTheKnownName()
        {
            Assert.That(McpToolNames.Build("my server", "files.read"), Is.EqualTo("mcp__my_server__files_read_763d8dd5"));
        }

        [Test]
        public void Build_LookAlikeSplitsOfTheServerName_GetDifferentNames()
        {
            Assert.That(McpToolNames.Build("a", "b__c"), Is.EqualTo("mcp__a__b__c"));
            Assert.That(McpToolNames.Build("a__b", "c"), Is.EqualTo("mcp__a__b__c_10f3a53f"));
            Assert.That(McpToolNames.Build("a_", "b"), Is.Not.EqualTo(McpToolNames.Build("a", "_b")));
        }

        [Test]
        public void Build_NameThatLooksHashed_GetsItsOwnHash()
        {
            string hashed = McpToolNames.Build("my server", "files.read");
            string lookAlike = McpToolNames.Build("my_server", "files_read_763d8dd5");

            Assert.That(lookAlike, Is.Not.EqualTo(hashed).IgnoreCase);
            Assert.That(lookAlike, Does.StartWith(hashed + "_"));
            Assert.That(McpToolNames.Build("my_server", "files_read_763D8DD5"), Is.Not.EqualTo(hashed).IgnoreCase);
        }

        [Test]
        public void Build_SharedName_GetsAHash()
        {
            Assert.That(McpToolNames.Build("docs", "Search", true), Is.Not.EqualTo(McpToolNames.Build("docs", "search", true)).IgnoreCase);
        }

        [Test]
        public void Build_NameOfExactlyTheLimit_StaysWithoutAHash()
        {
            string tool = new string('t', 51);

            string name = McpToolNames.Build("github", tool);

            Assert.That(name.Length, Is.EqualTo(64));
            Assert.That(name, Is.EqualTo("mcp__github__" + tool));
        }

        [Test]
        public void Build_NameOverTheLimit_IsCutToTheLimitWithAHash()
        {
            string tool = new string('t', 52);

            string name = McpToolNames.Build("github", tool);

            Assert.That(name.Length, Is.EqualTo(64));
            Assert.That(name, Does.Match("_[0-9a-f]{8}$"));
            Assert.That(name, Does.StartWith("mcp__github__" + new string('t', 42) + "_"));
        }

        [Test]
        public void Build_LongServerName_KeepsTheStartOfTheToolName()
        {
            string server = new string('s', 40);
            string tool = new string('t', 30);

            string name = McpToolNames.Build(server, tool);

            Assert.That(name.Length, Is.EqualTo(64));
            Assert.That(name, Does.StartWith("mcp__" + new string('s', 24) + "__" + new string('t', 24)), "the server gives way to the tool");
            Assert.That(name, Does.Match("_[0-9a-f]{8}$"));
        }

        [Test]
        public void Build_SameNamesAlways_GiveTheSameName()
        {
            Assert.That(McpToolNames.Build("my server", "files.read"), Is.EqualTo(McpToolNames.Build("my server", "files.read")));
            Assert.That(McpToolNames.Build("a__b", "c"), Is.EqualTo(McpToolNames.Build("a__b", "c")));
        }

        private static string Sanitize(string name)
        {
            return new string(name.Select(c => Allowed.IndexOf(c) >= 0 ? c : '_').ToArray());
        }
    }
}
