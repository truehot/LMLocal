using System.Collections.Generic;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Git.Operations;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Git.Operations
{
    /// <summary>GitParams: strings, search text, flags, integers, enums and string arrays of the Git tools.</summary>
    [TestFixture]
    public class GitParamsTests
    {
        private static Dictionary<string, object> Params(params (string Key, object Value)[] pairs)
        {
            var parameters = new Dictionary<string, object>();
            foreach (var pair in pairs)
                parameters[pair.Key] = pair.Value;
            return parameters;
        }

        [Test]
        public void GetString_TrimsTextAndTreatsBlankAsAbsent()
        {
            Assert.That(GitParams.GetString(Params(("n", "  abc  ")), "n"), Is.EqualTo("abc"));
            Assert.That(GitParams.GetString(Params(("n", "   ")), "n"), Is.Null);
            Assert.That(GitParams.GetString(Params(("n", "")), "n"), Is.Null);
            Assert.That(GitParams.GetString(Params(("n", null)), "n"), Is.Null);
            Assert.That(GitParams.GetString(Params(("n", JValue.CreateNull())), "n"), Is.Null);
            Assert.That(GitParams.GetString(Params(("other", "x")), "n"), Is.Null);
            Assert.That(GitParams.GetString(null, "n"), Is.Null);
        }

        [Test]
        public void GetString_ReadsScalarsThroughTheirText()
        {
            Assert.That(GitParams.GetString(Params(("n", 5)), "n"), Is.EqualTo("5"));
            Assert.That(GitParams.GetString(Params(("n", new JValue("x"))), "n"), Is.EqualTo("x"));
        }

        [Test]
        public void GetSearchText_KeepsSignificantSpaces()
        {
            Assert.That(GitParams.GetSearchText(Params(("n", " var ")), "n", out string error), Is.EqualTo(" var "));
            Assert.That(error, Is.Null);
            Assert.That(GitParams.GetSearchText(Params(("n", " ")), "n", out error), Is.EqualTo(" "));
            Assert.That(error, Is.Null);
        }

        [Test]
        public void GetSearchText_TreatsAbsentAndEmptyAsNoFilter()
        {
            Assert.That(GitParams.GetSearchText(Params(), "n", out string error), Is.Null);
            Assert.That(error, Is.Null);
            Assert.That(GitParams.GetSearchText(Params(("n", "")), "n", out error), Is.Null);
            Assert.That(error, Is.Null);
            Assert.That(GitParams.GetSearchText(Params(("n", JValue.CreateNull())), "n", out error), Is.Null);
            Assert.That(error, Is.Null);
        }

        [Test]
        public void GetSearchText_RejectsNul()
        {
            string value = GitParams.GetSearchText(Params(("n", "a\0b")), "n", out string error);

            Assert.That(value, Is.Null);
            Assert.That(error, Is.EqualTo("Parameter 'n' must not contain a NUL character."));
        }

        [Test]
        public void GetBool_MissingValue_ReturnsDefaultWithoutError()
        {
            Assert.That(GitParams.GetBool(Params(), "n", true, out string error), Is.True);
            Assert.That(error, Is.Null);
            Assert.That(GitParams.GetBool(Params(("n", null)), "n", false, out error), Is.False);
            Assert.That(error, Is.Null);
            Assert.That(GitParams.GetBool(Params(("n", JValue.CreateNull())), "n", true, out error), Is.True);
            Assert.That(error, Is.Null);
            Assert.That(GitParams.GetBool(Params(("n", JValue.CreateUndefined())), "n", true, out error), Is.True);
            Assert.That(error, Is.Null);
        }

        [Test]
        public void GetStringArray_MissingValueAndItems_GiveEmptyWithoutError()
        {
            Assert.That(GitParams.GetStringArray(Params(("n", JValue.CreateUndefined())), "n", out string error), Is.Empty);
            Assert.That(error, Is.Null);
            Assert.That(GitParams.GetStringArray(Params(("n", new JArray(JValue.CreateUndefined(), JValue.CreateNull(), "a"))), "n", out error), Is.EqualTo(new[] { "a" }));
            Assert.That(error, Is.Null);
        }

        [TestCase("[123]", "Item 1 of 'n' must be a string.")]
        [TestCase("[\"a\", false]", "Item 2 of 'n' must be a string.")]
        [TestCase("[{\"a\":1}]", "Item 1 of 'n' must be a string.")]
        [TestCase("[[\"a.cs\"]]", "Item 1 of 'n' must be a string.")]
        public void GetStringArray_ItemNotAString_IsRejected(string json, string expected)
        {
            Assert.That(GitParams.GetStringArray(Params(("n", JArray.Parse(json))), "n", out string error), Is.Empty);
            Assert.That(error, Is.EqualTo(expected));
        }

        [Test]
        public void GetStringArray_ScalarsAsText_TakesNumbersAndFlagsButNotContainers()
        {
            Assert.That(GitParams.GetStringArray(Params(("n", JArray.Parse("[5, true, \" a \"]"))), "n", out string error, scalarsAsText: true), Is.EqualTo(new[] { "5", "True", "a" }));
            Assert.That(error, Is.Null);
            Assert.That(GitParams.GetStringArray(Params(("n", JArray.Parse("[[\"a\"]]"))), "n", out error, scalarsAsText: true), Is.Empty);
            Assert.That(error, Is.EqualTo("Item 1 of 'n' must be a string."));
            Assert.That(GitParams.GetStringArray(Params(("n", JArray.Parse("[{\"a\":1}]"))), "n", out error, scalarsAsText: true), Is.Empty);
            Assert.That(error, Is.EqualTo("Item 1 of 'n' must be a string."));
        }

        [Test]
        public void GetStringArray_ScalarJValue_IsRejected()
        {
            Assert.That(GitParams.GetStringArray(Params(("n", new JValue(false))), "n", out string error), Is.Empty);
            Assert.That(error, Is.EqualTo("Parameter 'n' must be an array of strings."));
            Assert.That(GitParams.GetStringArray(Params(("n", new JValue("a"))), "n", out error), Is.Empty);
            Assert.That(error, Is.EqualTo("Parameter 'n' must be an array of strings, not a single string."));
        }

        [Test]
        public void GetStringArray_Object_IsRejected()
        {
            Assert.That(GitParams.GetStringArray(Params(("n", JObject.Parse("{\"a\": 1}"))), "n", out string error), Is.Empty);
            Assert.That(error, Is.EqualTo("Parameter 'n' must be an array of strings."));
            Assert.That(GitParams.GetStringArray(Params(("n", new Dictionary<string, object> { ["a"] = "b" })), "n", out error), Is.Empty);
            Assert.That(error, Is.EqualTo("Parameter 'n' must be an array of strings."));
        }

        [Test]
        public void GetBool_BoolValueAndItsText_AreAccepted()
        {
            Assert.That(GitParams.GetBool(Params(("n", true)), "n", false, out string error), Is.True);
            Assert.That(error, Is.Null);
            Assert.That(GitParams.GetBool(Params(("n", false)), "n", true, out error), Is.False);
            Assert.That(error, Is.Null);
            Assert.That(GitParams.GetBool(Params(("n", new JValue(true))), "n", false, out error), Is.True);
            Assert.That(error, Is.Null);
            Assert.That(GitParams.GetBool(Params(("n", "TRUE")), "n", false, out error), Is.True);
            Assert.That(error, Is.Null);
            Assert.That(GitParams.GetBool(Params(("n", "False")), "n", true, out error), Is.False);
            Assert.That(error, Is.Null);
        }

        [TestCase(" true ")]
        [TestCase("yes")]
        [TestCase("1")]
        public void GetBool_NonStrictText_IsRejectedWithTheDefault(string text)
        {
            Assert.That(GitParams.GetBool(Params(("n", text)), "n", true, out string error), Is.True);
            Assert.That(error, Is.EqualTo("Parameter 'n' must be a boolean (true or false)."));
        }

        [Test]
        public void GetInt_MissingValue_ReturnsDefaultWithoutError()
        {
            Assert.That(GitParams.GetInt(Params(), "n", 7, 1, 10, out string error), Is.EqualTo(7));
            Assert.That(error, Is.Null);
            Assert.That(GitParams.GetInt(Params(("n", null)), "n", 7, 1, 10, out error), Is.EqualTo(7));
            Assert.That(error, Is.Null);
            Assert.That(GitParams.GetInt(Params(("n", JValue.CreateNull())), "n", 7, 1, 10, out error), Is.EqualTo(7));
            Assert.That(error, Is.Null);
        }

        [Test]
        public void GetInt_ReadsNumbersAndText()
        {
            Assert.That(GitParams.GetInt(Params(("n", 5)), "n", 7, 1, 10, out string error), Is.EqualTo(5));
            Assert.That(error, Is.Null);
            Assert.That(GitParams.GetInt(Params(("n", 5L)), "n", 7, 1, 10, out error), Is.EqualTo(5));
            Assert.That(error, Is.Null);
            Assert.That(GitParams.GetInt(Params(("n", new JValue(5))), "n", 7, 1, 10, out error), Is.EqualTo(5));
            Assert.That(error, Is.Null);
            Assert.That(GitParams.GetInt(Params(("n", " 5 ")), "n", 7, 1, 10, out error), Is.EqualTo(5));
            Assert.That(error, Is.Null);
        }

        [TestCase(0)]
        [TestCase(11)]
        public void GetInt_OutsideBounds_ReportsTheRange(int value)
        {
            Assert.That(GitParams.GetInt(Params(("n", value)), "n", 7, 1, 10, out string error), Is.EqualTo(7));
            Assert.That(error, Is.EqualTo("Parameter 'n' must be between 1 and 10."));
        }

        [TestCase("abc")]
        [TestCase("")]
        [TestCase("1.0")]
        [TestCase(true)]
        [TestCase(5.0)]
        [TestCase(5.5)]
        public void GetInt_NotAnInteger_ReportsTheType(object value)
        {
            Assert.That(GitParams.GetInt(Params(("n", value)), "n", 7, 1, 10, out string error), Is.EqualTo(7));
            Assert.That(error, Is.EqualTo("Parameter 'n' must be an integer."));
        }

        [Test]
        public void GetInt_FractionalJsonNumber_IsRejectedEvenWhenWhole()
        {
            var parameters = JObject.Parse("{\"n\": 5.0}").ToObject<Dictionary<string, object>>();

            Assert.That(GitParams.GetInt(parameters, "n", 7, 1, 10, out string error), Is.EqualTo(7));
            Assert.That(error, Is.EqualTo("Parameter 'n' must be an integer."));
            Assert.That(GitParams.GetInt(Params(("n", new JValue(5.0))), "n", 7, 1, 10, out error), Is.EqualTo(7));
            Assert.That(error, Is.EqualTo("Parameter 'n' must be an integer."));
        }

        [TestCase(2147483648L)]
        [TestCase(-2147483649L)]
        [TestCase(long.MaxValue)]
        [TestCase(long.MinValue)]
        public void GetInt_JTokenIntegerOverflow_ReturnsAnErrorWithoutThrowing(long value)
        {
            Assert.That(GitParams.GetInt(Params(("n", new JValue(value))), "n", 7, 1, int.MaxValue, out string error), Is.EqualTo(7));
            Assert.That(error, Is.EqualTo("Parameter 'n' must be an integer."));
        }

        [Test]
        public void GetInt_IntegerBeyondLong_FromJson_ReturnsAnErrorWithoutThrowing()
        {
            var parameters = JObject.Parse("{\"n\": 99999999999999999999999999}").ToObject<Dictionary<string, object>>();

            Assert.That(GitParams.GetInt(parameters, "n", 7, 1, int.MaxValue, out string error), Is.EqualTo(7));
            Assert.That(error, Is.EqualTo("Parameter 'n' must be an integer."));

            var tokenParameters = Params(("n", JObject.Parse("{\"n\": 99999999999999999999999999}")["n"]));

            Assert.That(GitParams.GetInt(tokenParameters, "n", 7, 1, int.MaxValue, out error), Is.EqualTo(7));
            Assert.That(error, Is.EqualTo("Parameter 'n' must be an integer."));
        }

        [Test]
        public void GetEnum_ReadsAnAllowedValueIgnoringCase()
        {
            string[] allowed = { "Run", "Save" };

            Assert.That(GitParams.GetEnum(Params(("n", " save ")), "n", null, allowed, out string error), Is.EqualTo("Save"));
            Assert.That(error, Is.Null);
            Assert.That(GitParams.GetEnum(Params(), "n", "Run", allowed, out error), Is.EqualTo("Run"));
            Assert.That(error, Is.Null);
        }

        [Test]
        public void GetEnum_UnknownValue_NamesTheAllowedValues()
        {
            string[] allowed = { "Run", "Save" };

            Assert.That(GitParams.GetEnum(Params(("n", "go")), "n", "Run", allowed, out string error), Is.EqualTo("Run"));
            Assert.That(error, Is.EqualTo("Parameter 'n' must be one of: Run, Save."));
        }

        [Test]
        public void GetStringArray_TrimsItemsAndSkipsBlanks()
        {
            var items = GitParams.GetStringArray(Params(("n", new object[] { " a ", "", "  ", null, "b" })), "n", out string error);

            Assert.That(error, Is.Null);
            Assert.That(items, Is.EqualTo(new[] { "a", "b" }));

            var fromJson = GitParams.GetStringArray(Params(("n", JArray.Parse("[\"a\", \" b \"]"))), "n", out error);

            Assert.That(error, Is.Null);
            Assert.That(fromJson, Is.EqualTo(new[] { "a", "b" }));
        }

        [Test]
        public void GetStringArray_MissingValue_IsEmpty()
        {
            Assert.That(GitParams.GetStringArray(Params(), "n", out string error), Is.Empty);
            Assert.That(error, Is.Null);
            Assert.That(GitParams.GetStringArray(Params(("n", JValue.CreateNull())), "n", out error), Is.Empty);
            Assert.That(error, Is.Null);
        }

        [Test]
        public void GetStringArray_SingleStringOrNonArray_IsRejected()
        {
            Assert.That(GitParams.GetStringArray(Params(("n", "a")), "n", out string error), Is.Empty);
            Assert.That(error, Is.EqualTo("Parameter 'n' must be an array of strings, not a single string."));

            Assert.That(GitParams.GetStringArray(Params(("n", new JValue("a"))), "n", out error), Is.Empty);
            Assert.That(error, Is.EqualTo("Parameter 'n' must be an array of strings, not a single string."));

            Assert.That(GitParams.GetStringArray(Params(("n", 5)), "n", out error), Is.Empty);
            Assert.That(error, Is.EqualTo("Parameter 'n' must be an array of strings."));
        }
    }
}
