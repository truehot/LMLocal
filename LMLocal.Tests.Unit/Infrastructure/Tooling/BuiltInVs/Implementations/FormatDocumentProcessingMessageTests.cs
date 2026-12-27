using LMLocal.Infrastructure.VisualStudio;
using System.Collections.Generic;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot;
using LMLocal.Tests.Unit.Internal.TestHelpers;
using Moq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>organize_usings of format_document: execution refuses null and non-booleans, the progress message keeps the default true.</summary>
    [TestFixture]
    public class FormatDocumentProcessingMessageTests
    {
        private static FormatDocument CreateTool()
        {
            return new FormatDocument(
                new Mock<IVsDependencies>().Object,
                TestWorkspaceContext.ForSolution(@"C:\sol"),
                new Mock<IPathResolver>().Object,
                new Mock<ISnapshotManager>().Object,
                new Mock<IFileSystem>().Object);
        }

        [Test]
        public async Task ExecuteAsync_OrganizeUsingsNullOrNotABoolean_IsRejected()
        {
            foreach (object value in new object[] { null, JValue.CreateNull(), "maybe", 1L })
            {
                var result = (FormatCodeResponse)await CreateTool().ExecuteAsync(new Dictionary<string, object> { ["file_path"] = "A.cs", ["organize_usings"] = value });

                Assert.That(result.Success, Is.False);
                Assert.That(result.ErrorMessage, Is.EqualTo("Parameter 'organize_usings' must be a boolean."), value?.ToString() ?? "null");
            }
        }

        [Test]
        public void OrganizeUsings_Omitted_IsShownForACSharpFile()
        {
            string message = CreateTool().GetProcessingMessage(new Dictionary<string, object> { ["file_path"] = "A.cs" });

            Assert.That(message, Is.EqualTo("Organizing usings and formatting 'A.cs'... "));
        }

        [Test]
        public void OrganizeUsings_False_IsShownWithoutOrganizing()
        {
            string message = CreateTool().GetProcessingMessage(new Dictionary<string, object> { ["file_path"] = "A.cs", ["organize_usings"] = false });

            Assert.That(message, Is.EqualTo("Formatting 'A.cs'... "));
        }

        [Test]
        public void OrganizeUsings_Unparsable_KeepsTheDefaultTrue()
        {
            string message = CreateTool().GetProcessingMessage(new Dictionary<string, object> { ["file_path"] = "A.cs", ["organize_usings"] = "maybe" });

            Assert.That(message, Is.EqualTo("Organizing usings and formatting 'A.cs'... "));
        }
    }
}
