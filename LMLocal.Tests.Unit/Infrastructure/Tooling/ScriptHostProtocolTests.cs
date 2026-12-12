using System;
using System.Linq;
using System.Reflection;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;
using LMLocal.ScriptHost.Protocol;
using Newtonsoft.Json;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>
    /// The extension and LMLocal.ScriptHost keep their own copies of the protocol messages; these tests keep the JSON names
    /// of both copies the same.
    /// </summary>
    [TestFixture]
    public class ScriptHostProtocolTests
    {
        [TestCase(typeof(ScriptStartMessage), typeof(ScriptStartRequest))]
        [TestCase(typeof(ScriptCallMessage), typeof(BrokerCall))]
        [TestCase(typeof(ScriptReplyMessage), typeof(BrokerReply))]
        [TestCase(typeof(ScriptFileEntryMessage), typeof(BrokerFileEntry))]
        [TestCase(typeof(ScriptCompletionMessage), typeof(ScriptCompletion))]
        [TestCase(typeof(ScriptErrorMessage), typeof(ScriptError))]
        public void JsonNames_MatchTheScriptHost(Type extensionSide, Type hostSide)
        {
            Assert.That(JsonNames(extensionSide), Is.EquivalentTo(JsonNames(hostSide)));
        }

        private static string[] JsonNames(Type type)
        {
            return type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(p => p.GetCustomAttribute<JsonPropertyAttribute>()?.PropertyName)
                .Where(n => n != null)
                .ToArray();
        }
    }
}
