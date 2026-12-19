using LMLocal.Infrastructure.LlmApi.Protocols;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>The source of saved provider data changes with every part of the target.</summary>
    [TestFixture]
    public class StateSourceTests
    {
        private static readonly string Original = StateSource.Build(StateSource.Responses, "https://api.openai.com", 7, "gpt-6-luna");

        [Test]
        public void Build_SameTarget_GivesTheSameSource()
        {
            Assert.That(StateSource.Build(StateSource.Responses, "https://api.openai.com", 7, "gpt-6-luna"), Is.EqualTo(Original));
        }

        [TestCase(StateSource.ChatCompletions, "https://api.openai.com", 7, "gpt-6-luna")]
        [TestCase(StateSource.Responses, "https://other.example.com", 7, "gpt-6-luna")]
        [TestCase(StateSource.Responses, "https://api.openai.com", 8, "gpt-6-luna")]
        [TestCase(StateSource.Responses, "https://api.openai.com", null, "gpt-6-luna")]
        [TestCase(StateSource.Responses, "https://api.openai.com", 7, "other-model")]
        public void Build_AnyPartDiffers_GivesAnotherSource(string protocol, string baseUrl, int? providerId, string modelId)
        {
            Assert.That(StateSource.Build(protocol, baseUrl, providerId, modelId), Is.Not.EqualTo(Original));
        }

        [Test]
        public void WithFingerprint_ChangesTheSource_AndAnEmptyFingerprintKeepsIt()
        {
            Assert.That(StateSource.WithFingerprint(Original, "abc"), Is.EqualTo(Original + "|abc"));
            Assert.That(StateSource.WithFingerprint(Original, null), Is.EqualTo(Original));
        }
    }
}
