using System.Collections.Generic;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Implementations
{
    /// <summary>set_file_project_status 'include': only false, or a string parsed as false, selects deletion.</summary>
    [TestFixture]
    public class SetFileProjectStatusIncludeTests
    {
        private static Dictionary<string, object> Include(object value) => new Dictionary<string, object> { ["include"] = value };

        [Test]
        public void Absent_KeepsInclude()
        {
            Assert.That(SetFileProjectStatus.ReadInclude(null), Is.True);
            Assert.That(SetFileProjectStatus.ReadInclude(new Dictionary<string, object>()), Is.True);
            Assert.That(SetFileProjectStatus.ReadInclude(Include(null)), Is.True);
            Assert.That(SetFileProjectStatus.ReadInclude(Include(JValue.CreateNull())), Is.True);
        }

        [TestCase(false)]
        [TestCase("false")]
        [TestCase("False")]
        [TestCase(" false ")]
        public void FalseValue_SelectsDeletion(object value)
        {
            Assert.That(SetFileProjectStatus.ReadInclude(Include(value)), Is.False);
        }

        [TestCase(true)]
        [TestCase("true")]
        [TestCase("TRUE")]
        public void TrueValue_KeepsInclude(object value)
        {
            Assert.That(SetFileProjectStatus.ReadInclude(Include(value)), Is.True);
        }

        [TestCase("")]
        [TestCase("no")]
        [TestCase("0")]
        [TestCase(0)]
        [TestCase(0L)]
        public void UnparsableValue_KeepsInclude(object value)
        {
            Assert.That(SetFileProjectStatus.ReadInclude(Include(value)), Is.True);
        }

        [Test]
        public void JValueFalse_IsNotUnwrapped_AndKeepsInclude()
        {
            Assert.That(SetFileProjectStatus.ReadInclude(Include(new JValue(false))), Is.True);
            Assert.That(SetFileProjectStatus.ReadInclude(Include(new JValue("false"))), Is.True);
        }

        [Test]
        public void JsonFalse_SelectsDeletion()
        {
            var parameters = JObject.Parse("{\"include\": false}").ToObject<Dictionary<string, object>>();

            Assert.That(SetFileProjectStatus.ReadInclude(parameters), Is.False);
        }
    }
}
