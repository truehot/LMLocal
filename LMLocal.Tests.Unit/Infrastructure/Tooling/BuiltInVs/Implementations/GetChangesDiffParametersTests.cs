using System.Collections.Generic;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Changes.Models;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using Moq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>Parameters of get_changes_diff: include_diff forms shared by execution and the progress message, and the files filter.</summary>
    [TestFixture]
    public class GetChangesDiffParametersTests
    {
        private static GetChangesDiff CreateTool(bool solutionOpen)
        {
            var vs = new Mock<IVsDependencies>();
            vs.SetupGet(d => d.IsSolutionOpen).Returns(solutionOpen);

            return new GetChangesDiff(vs.Object, new Mock<IPathResolver>().Object, new Mock<IChangesReader>().Object);
        }

        [Test]
        public async Task ExecuteAsync_IncludeDiffAsString_IsAcceptedAndReachesTheSolutionCheck()
        {
            var result = (ChangesResult)await CreateTool(solutionOpen: false)
                .ExecuteAsync(new Dictionary<string, object> { ["include_diff"] = "true" });

            Assert.That(result.Success, Is.False);
            Assert.That(result.ErrorMessage, Is.EqualTo("No solution is currently open."));
        }

        [Test]
        public async Task ExecuteAsync_IncludeDiffNotABoolean_IsRejected()
        {
            var result = (ChangesResult)await CreateTool(solutionOpen: true)
                .ExecuteAsync(new Dictionary<string, object> { ["include_diff"] = "maybe" });

            Assert.That(result.Success, Is.False);
            Assert.That(result.ErrorMessage, Is.EqualTo("Parameter 'include_diff' must be a boolean (true or false)."));
        }

        [TestCase("{}")]
        [TestCase("{\"a\":\"b.cs\"}")]
        public async Task ExecuteAsync_FilesAsObject_IsRejectedWithoutReadingChanges(string files)
        {
            var vs = new Mock<IVsDependencies>();
            vs.SetupGet(d => d.IsSolutionOpen).Returns(true);
            var reader = new Mock<IChangesReader>(MockBehavior.Strict);
            var tool = new GetChangesDiff(vs.Object, new Mock<IPathResolver>().Object, reader.Object);

            var result = (ChangesResult)await tool.ExecuteAsync(new Dictionary<string, object> { ["files"] = JToken.Parse(files) });

            Assert.That(result.Success, Is.False);
            Assert.That(result.ErrorMessage, Is.EqualTo("Parameter 'files' must be an array of strings."));
        }

        [Test]
        public async Task ExecuteAsync_MissingFiles_PassesValidation()
        {
            foreach (object value in new object[] { null, JValue.CreateNull(), JValue.CreateUndefined() })
            {
                var result = (ChangesResult)await CreateTool(solutionOpen: false)
                    .ExecuteAsync(new Dictionary<string, object> { ["files"] = value });

                Assert.That(result.ErrorMessage, Is.EqualTo("No solution is currently open."), value == null ? "null" : ((JValue)value).Type.ToString());
            }
        }

        [TestCase(true, "Collecting pending changes with diff... ")]
        [TestCase(false, "Collecting pending changes... ")]
        [TestCase("true", "Collecting pending changes with diff... ")]
        [TestCase("maybe", "Collecting pending changes... ")]
        public void GetProcessingMessage_IncludeDiff_FollowsTheSameReadingAsExecution(object value, string expected)
        {
            string message = CreateTool(solutionOpen: true).GetProcessingMessage(new Dictionary<string, object> { ["include_diff"] = value });

            Assert.That(message, Is.EqualTo(expected));
        }
    }
}
