using System;
using System.Collections.Generic;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Parameters;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common.Parameters
{
    /// <summary>
    /// Rules of <see cref="ToolParameter"/>: scalar parsing without exceptions, the bounds strategies and how missing values are reported.
    /// </summary>
    [TestFixture]
    public class ToolParameterTests
    {
        private static Dictionary<string, object> Params(params (string Key, object Value)[] pairs)
        {
            var parameters = new Dictionary<string, object>();
            foreach (var pair in pairs)
                parameters[pair.Key] = pair.Value;
            return parameters;
        }

        private static IEnumerable<object[]> MissingDictionaries()
        {
            yield return new object[] { null };
            yield return new object[] { new Dictionary<string, object>() };
            yield return new object[] { new Dictionary<string, object> { ["other"] = 1 } };
            yield return new object[] { new Dictionary<string, object> { ["n"] = null } };
            yield return new object[] { new Dictionary<string, object> { ["n"] = JValue.CreateNull() } };
            yield return new object[] { new Dictionary<string, object> { ["n"] = JValue.CreateUndefined() } };
        }

        private static IEnumerable<object> NotIntegers()
        {
            yield return 1.0d;
            yield return 1.5d;
            yield return 1.0f;
            yield return 1.5m;
            yield return float.NaN;
            yield return double.NaN;
            yield return double.PositiveInfinity;
            yield return true;
            yield return false;
            yield return new[] { 1 };
            yield return new List<int> { 1 };
            yield return new JObject();
            yield return new JArray(1);
            yield return new JObject { ["a"] = 1 };
            yield return new JValue(1.0);
            yield return new JValue(1.5f);
            yield return new JValue(true);
            yield return new JValue("abc");
        }

        private static IEnumerable<object> NotBooleans()
        {
            yield return 0;
            yield return 1;
            yield return "1";
            yield return "0";
            yield return "yes";
            yield return "";
            yield return " ";
            yield return new JValue(1);
            yield return new JValue("1");
            yield return new[] { true };
            yield return new JObject();
            yield return 1.0d;
        }

        private static IEnumerable<object> NotStrings()
        {
            yield return 1;
            yield return 1L;
            yield return 1.0d;
            yield return true;
            yield return new[] { "a" };
            yield return new JValue(1);
            yield return new JValue(true);
            yield return new JObject();
            yield return new JArray("a");
        }

        [Test]
        public void Unwrap_JValue_GivesTheInnerValue()
        {
            Assert.That(ToolParameter.Unwrap(new JValue(42L)), Is.EqualTo(42L));
            Assert.That(ToolParameter.Unwrap(new JValue("text")), Is.EqualTo("text"));
            Assert.That(ToolParameter.Unwrap("text"), Is.EqualTo("text"));
            Assert.That(ToolParameter.Unwrap(null), Is.Null);
        }

        [Test]
        public void IsMissing_NullAndNullScalars_AreMissing()
        {
            Assert.That(ToolParameter.IsMissing(null), Is.True);
            Assert.That(ToolParameter.IsMissing(JValue.CreateNull()), Is.True);
            Assert.That(ToolParameter.IsMissing(JValue.CreateUndefined()), Is.True);
        }

        [Test]
        public void IsMissing_PresentValues_AreNotMissing()
        {
            Assert.That(ToolParameter.IsMissing(string.Empty), Is.False);
            Assert.That(ToolParameter.IsMissing(new JValue(string.Empty)), Is.False);
            Assert.That(ToolParameter.IsMissing(new JValue(0)), Is.False);
            Assert.That(ToolParameter.IsMissing(new JValue(false)), Is.False);
        }

        [TestCaseSource(nameof(MissingDictionaries))]
        public void ReadInt_Missing_ReturnsMissingAndZero(IDictionary<string, object> parameters)
        {
            Assert.That(ToolParameter.ReadInt(parameters, "n", out int result), Is.EqualTo(ParameterStatus.Missing));
            Assert.That(result, Is.EqualTo(0));
        }

        [TestCaseSource(nameof(MissingDictionaries))]
        public void ReadBool_Missing_ReturnsMissingAndFalse(IDictionary<string, object> parameters)
        {
            Assert.That(ToolParameter.ReadBool(parameters, "n", out bool result), Is.EqualTo(ParameterStatus.Missing));
            Assert.That(result, Is.False);
        }

        [TestCaseSource(nameof(MissingDictionaries))]
        public void ReadString_Missing_ReturnsMissingAndNull(IDictionary<string, object> parameters)
        {
            Assert.That(ToolParameter.ReadString(parameters, "n", out string result), Is.EqualTo(ParameterStatus.Missing));
            Assert.That(result, Is.Null);
        }
        [TestCaseSource(nameof(MissingDictionaries))]
        public void GetClampedInt_Missing_KeepsDefaultValue(IDictionary<string, object> parameters)
        {
            Assert.That(ToolParameter.GetClampedInt(parameters, "n", 20, 1, 100), Is.EqualTo(20));
        }

        [TestCase(null)]
        [TestCase("")]
        public void ReadMethods_NullOrEmptyName_ReturnMissing(string name)
        {
            var parameters = Params(("n", 5));

            Assert.That(ToolParameter.ReadInt(parameters, name, out int intValue), Is.EqualTo(ParameterStatus.Missing));
            Assert.That(intValue, Is.EqualTo(0));
            Assert.That(ToolParameter.ReadBool(parameters, name, out bool boolValue), Is.EqualTo(ParameterStatus.Missing));
            Assert.That(boolValue, Is.False);
            Assert.That(ToolParameter.ReadString(parameters, name, out string stringValue), Is.EqualTo(ParameterStatus.Missing));
            Assert.That(stringValue, Is.Null);
            Assert.That(ToolParameter.GetClampedInt(parameters, name, 7, 1, 100), Is.EqualTo(7));
        }

        [Test]
        public void EmptyString_IsValidForReadString_AndInvalidTypeForReadBoolAndReadInt()
        {
            var parameters = Params(("n", string.Empty));

            Assert.That(ToolParameter.ReadString(parameters, "n", out string text), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(text, Is.EqualTo(string.Empty));
            Assert.That(ToolParameter.ReadBool(parameters, "n", out _), Is.EqualTo(ParameterStatus.InvalidType));
            Assert.That(ToolParameter.ReadInt(parameters, "n", out _), Is.EqualTo(ParameterStatus.InvalidType));
        }

        [Test]
        public void TryParseInt_IntLongAndJValue_ReadTheNumber()
        {
            Assert.That(ToolParameter.TryParseInt(42, out int fromInt), Is.True);
            Assert.That(fromInt, Is.EqualTo(42));

            Assert.That(ToolParameter.TryParseInt(42L, out int fromLong), Is.True);
            Assert.That(fromLong, Is.EqualTo(42));

            Assert.That(ToolParameter.TryParseInt(new JValue(42), out int fromJValueInt), Is.True);
            Assert.That(fromJValueInt, Is.EqualTo(42));

            Assert.That(ToolParameter.TryParseInt(new JValue(42L), out int fromJValueLong), Is.True);
            Assert.That(fromJValueLong, Is.EqualTo(42));

            Assert.That(ToolParameter.TryParseInt(new JValue("42"), out int fromJValueString), Is.True);
            Assert.That(fromJValueString, Is.EqualTo(42));
        }

        [Test]
        public void TryParseInt_Int32Bounds_AreAccepted()
        {
            Assert.That(ToolParameter.TryParseInt((long)int.MaxValue, out int max), Is.True);
            Assert.That(max, Is.EqualTo(int.MaxValue));

            Assert.That(ToolParameter.TryParseInt((long)int.MinValue, out int min), Is.True);
            Assert.That(min, Is.EqualTo(int.MinValue));
        }

        [TestCase("42", 42)]
        [TestCase("+42", 42)]
        [TestCase("-42", -42)]
        [TestCase(" 42 ", 42)]
        [TestCase("\t-42\r\n", -42)]
        [TestCase("2147483647", int.MaxValue)]
        [TestCase("-2147483648", int.MinValue)]
        public void TryParseInt_String_ReadsSignedAndWhitespaceForms(string text, int expected)
        {
            Assert.That(ToolParameter.TryParseInt(text, out int result), Is.True);
            Assert.That(result, Is.EqualTo(expected));
        }

        [TestCase(2147483648L)]
        [TestCase(-2147483649L)]
        [TestCase(long.MaxValue)]
        [TestCase(long.MinValue)]
        public void TryParseInt_LongOutsideInt32_ReturnsFalseAndZero(long value)
        {
            Assert.That(ToolParameter.TryParseInt(value, out int result), Is.False);
            Assert.That(result, Is.EqualTo(0));
            Assert.That(ToolParameter.ReadInt(Params(("n", value)), "n", out int read), Is.EqualTo(ParameterStatus.InvalidType));
            Assert.That(read, Is.EqualTo(0));
        }

        [TestCase("2147483648")]
        [TestCase("-2147483649")]
        [TestCase("abc")]
        [TestCase("1.0")]
        [TestCase("1,0")]
        [TestCase("")]
        [TestCase(" ")]
        public void TryParseInt_InvalidString_ReturnsFalseAndZero(string text)
        {
            Assert.That(ToolParameter.TryParseInt(text, out int result), Is.False);
            Assert.That(result, Is.EqualTo(0));
            Assert.That(ToolParameter.ReadInt(Params(("n", text)), "n", out int read), Is.EqualTo(ParameterStatus.InvalidType));
            Assert.That(read, Is.EqualTo(0));
        }

        [TestCaseSource(nameof(NotIntegers))]
        public void TryParseInt_NotAnInteger_ReturnsFalseAndZero(object value)
        {
            Assert.That(ToolParameter.TryParseInt(value, out int result), Is.False);
            Assert.That(result, Is.EqualTo(0));
        }

        [TestCaseSource(nameof(NotIntegers))]
        public void ReadInt_NotAnInteger_ReturnsInvalidTypeAndZero(object value)
        {
            Assert.That(ToolParameter.ReadInt(Params(("n", value)), "n", out int result), Is.EqualTo(ParameterStatus.InvalidType));
            Assert.That(result, Is.EqualTo(0));
            Assert.That(ToolParameter.GetClampedInt(Params(("n", value)), "n", 20, 1, 100), Is.EqualTo(20));
        }

        [Test]
        public void ReadInt_NoBounds_AcceptsTheWholeInt32Range()
        {
            Assert.That(ToolParameter.ReadInt(Params(("n", int.MinValue)), "n", out int min), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(min, Is.EqualTo(int.MinValue));
            Assert.That(ToolParameter.ReadInt(Params(("n", int.MaxValue)), "n", out int max), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(max, Is.EqualTo(int.MaxValue));
        }

        [Test]
        public void ReadInt_OnlyMin_ChecksTheLowerBound()
        {
            Assert.That(ToolParameter.ReadInt(Params(("n", 0)), "n", out int below, 1), Is.EqualTo(ParameterStatus.OutOfRange));
            Assert.That(below, Is.EqualTo(0));
            Assert.That(ToolParameter.ReadInt(Params(("n", 1)), "n", out int atMin, 1), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(atMin, Is.EqualTo(1));
            Assert.That(ToolParameter.ReadInt(Params(("n", int.MaxValue)), "n", out int max, 1), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(max, Is.EqualTo(int.MaxValue));
        }

        [Test]
        public void ReadInt_OnlyMax_ChecksTheUpperBound()
        {
            Assert.That(ToolParameter.ReadInt(Params(("n", 101)), "n", out int above, max: 100), Is.EqualTo(ParameterStatus.OutOfRange));
            Assert.That(above, Is.EqualTo(101));
            Assert.That(ToolParameter.ReadInt(Params(("n", 100)), "n", out int atMax, max: 100), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(atMax, Is.EqualTo(100));
            Assert.That(ToolParameter.ReadInt(Params(("n", int.MinValue)), "n", out int min, max: 100), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(min, Is.EqualTo(int.MinValue));
        }

        [TestCase(0, (int)ParameterStatus.OutOfRange, 0)]
        [TestCase(101, (int)ParameterStatus.OutOfRange, 101)]
        [TestCase(-5, (int)ParameterStatus.OutOfRange, -5)]
        [TestCase(1, (int)ParameterStatus.Valid, 1)]
        [TestCase(100, (int)ParameterStatus.Valid, 100)]
        [TestCase(50, (int)ParameterStatus.Valid, 50)]
        public void ReadInt_BothBounds_ReportsStatusAndKeepsTheParsedValue(int value, int expectedStatus, int expectedOut)
        {
            Assert.That(ToolParameter.ReadInt(Params(("n", value)), "n", out int result, 1, 100), Is.EqualTo((ParameterStatus)expectedStatus));
            Assert.That(result, Is.EqualTo(expectedOut));
        }
        [Test]
        public void ReadInt_MinEqualsMax_AcceptsOnlyThatValue()
        {
            Assert.That(ToolParameter.ReadInt(Params(("n", 5)), "n", out int exact, 5, 5), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(exact, Is.EqualTo(5));
            Assert.That(ToolParameter.ReadInt(Params(("n", 4)), "n", out int below, 5, 5), Is.EqualTo(ParameterStatus.OutOfRange));
            Assert.That(below, Is.EqualTo(4));
            Assert.That(ToolParameter.ReadInt(Params(("n", 6)), "n", out int above, 5, 5), Is.EqualTo(ParameterStatus.OutOfRange));
            Assert.That(above, Is.EqualTo(6));
        }

        [TestCase(150, 100)]
        [TestCase(101, 100)]
        [TestCase(100, 100)]
        [TestCase(1, 1)]
        [TestCase(0, 1)]
        [TestCase(-7, 1)]
        public void GetClampedInt_ValidNumber_IsClampedToTheBounds(int value, int expected)
        {
            Assert.That(ToolParameter.GetClampedInt(Params(("n", value)), "n", 20, 1, 100), Is.EqualTo(expected));
        }

        [Test]
        public void GetClampedInt_UnparsableOrBoundedNumber_KeepsOrClampsAsSpecified()
        {
            Assert.That(ToolParameter.GetClampedInt(Params(("n", "abc")), "n", 20, 1, 100), Is.EqualTo(20));
            Assert.That(ToolParameter.GetClampedInt(Params(("n", "150")), "n", 20, 1, 100), Is.EqualTo(100));
            Assert.That(ToolParameter.GetClampedInt(Params(("n", 1.0)), "n", 20, 1, 100), Is.EqualTo(20));
            Assert.That(ToolParameter.GetClampedInt(Params(("n", 2147483648L)), "n", 20, 1, 100), Is.EqualTo(20));
        }

        [Test]
        public void GetClampedInt_DefaultValueOutsideBounds_IsKeptUnchanged()
        {
            Assert.That(ToolParameter.GetClampedInt(null, "n", 500, 1, 100), Is.EqualTo(500));
            Assert.That(ToolParameter.GetClampedInt(Params(("n", "abc")), "n", -3, 1, 100), Is.EqualTo(-3));
        }

        [TestCaseSource(nameof(MissingDictionaries))]
        public void InvertedBounds_ThrowInBothMethods_EvenWhenKeyIsMissing(IDictionary<string, object> parameters)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => { ToolParameter.ReadInt(parameters, "n", out _, 10, 5); });
            Assert.Throws<ArgumentOutOfRangeException>(() => { ToolParameter.GetClampedInt(parameters, "n", 7, 10, 5); });
        }

        [Test]
        public void InvertedBounds_ThrowBeforeTheValueIsRead()
        {
            var parameters = Params(("n", 7));

            Assert.Throws<ArgumentOutOfRangeException>(() => { ToolParameter.ReadInt(parameters, "n", out _, 10, 5); });
            Assert.Throws<ArgumentOutOfRangeException>(() => { ToolParameter.GetClampedInt(parameters, "n", 7, 10, 5); });
        }

        [Test]
        public void ReadBool_BooleanValue_IsValidAndKeepsFalse()
        {
            Assert.That(ToolParameter.ReadBool(Params(("n", true)), "n", out bool yes), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(yes, Is.True);
            Assert.That(ToolParameter.ReadBool(Params(("n", false)), "n", out bool no), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(no, Is.False);

            Assert.That(ToolParameter.ReadBool(Params(("n", new JValue(true))), "n", out bool jValue), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(jValue, Is.True);
        }

        [TestCase("TRUE", true)]
        [TestCase("false", false)]
        [TestCase(" true ", true)]
        [TestCase("True", true)]
        [TestCase("False", false)]
        public void ReadBool_String_IsParsedByBoolTryParse(string text, bool expected)
        {
            Assert.That(ToolParameter.ReadBool(Params(("n", text)), "n", out bool result), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(result, Is.EqualTo(expected));
        }

        [TestCaseSource(nameof(NotBooleans))]
        public void ReadBool_NotABoolean_ReturnsInvalidTypeAndFalse(object value)
        {
            Assert.That(ToolParameter.ReadBool(Params(("n", value)), "n", out bool result), Is.EqualTo(ParameterStatus.InvalidType));
            Assert.That(result, Is.False);
        }

        [Test]
        public void ReadString_KeepsTheTextExactly()
        {
            const string text = "  line one\r\n\tline two  ";

            Assert.That(ToolParameter.ReadString(Params(("n", text)), "n", out string result), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(result, Is.EqualTo(text));
            Assert.That(string.Equals(result, text, StringComparison.Ordinal), Is.True);
        }

        [Test]
        public void ReadString_EmptyValue_IsValidForDeletion()
        {
            var parameters = Params(("new_lines", string.Empty));

            Assert.That(ToolParameter.ReadString(parameters, "new_lines", out string value), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(value, Is.EqualTo(string.Empty));
        }

        [Test]
        public void ReadString_JValueString_IsValid()
        {
            Assert.That(ToolParameter.ReadString(Params(("n", new JValue(" a\nb "))), "n", out string result), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(result, Is.EqualTo(" a\nb "));
        }

        [TestCaseSource(nameof(NotStrings))]
        public void ReadString_NotAString_ReturnsInvalidTypeAndNull(object value)
        {
            Assert.That(ToolParameter.ReadString(Params(("n", value)), "n", out string result), Is.EqualTo(ParameterStatus.InvalidType));
            Assert.That(result, Is.Null);
        }

        [Test]
        public void TryParseMethods_OnFailure_WriteDefaults()
        {
            Assert.That(ToolParameter.TryParseInt("abc", out int intValue), Is.False);
            Assert.That(intValue, Is.EqualTo(0));
            Assert.That(ToolParameter.TryParseBool("yes", out bool boolValue), Is.False);
            Assert.That(boolValue, Is.False);
            Assert.That(ToolParameter.TryParseString(42, out string stringValue), Is.False);
            Assert.That(stringValue, Is.Null);
        }

        [Test]
        public void JsonPath_ToDictionary_ReadsLikeTheTools()
        {
            var parameters = JObject.Parse("{\"max_results\": 25, \"include_full_output\": true, \"filter\": \"name\", \"files\": null}")
                .ToObject<Dictionary<string, object>>();

            Assert.That(ToolParameter.ReadInt(parameters, "max_results", out int maxResults), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(maxResults, Is.EqualTo(25));
            Assert.That(ToolParameter.ReadBool(parameters, "include_full_output", out bool fullOutput), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(fullOutput, Is.True);
            Assert.That(ToolParameter.ReadString(parameters, "filter", out string filter), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(filter, Is.EqualTo("name"));
            Assert.That(ToolParameter.ReadString(parameters, "files", out _), Is.EqualTo(ParameterStatus.Missing));
        }

        [Test]
        public void JsonPath_FloatAndOverflow_AreInvalidTypesWithoutRounding()
        {
            var parameters = JObject.Parse("{\"whole\": 1.0, \"overflow\": 2147483648, \"bad\": \"abc\"}")
                .ToObject<Dictionary<string, object>>();

            Assert.That(ToolParameter.ReadInt(parameters, "whole", out int whole), Is.EqualTo(ParameterStatus.InvalidType));
            Assert.That(whole, Is.EqualTo(0));
            Assert.That(ToolParameter.ReadInt(parameters, "overflow", out int overflow), Is.EqualTo(ParameterStatus.InvalidType));
            Assert.That(overflow, Is.EqualTo(0));
            Assert.That(ToolParameter.ReadInt(parameters, "bad", out int bad), Is.EqualTo(ParameterStatus.InvalidType));
            Assert.That(bad, Is.EqualTo(0));
            Assert.That(ToolParameter.GetClampedInt(parameters, "overflow", 20, 1, 100), Is.EqualTo(20));
        }

        [Test]
        public void JsonPath_IntegerBeyondLong_IsNotAnIntAndDoesNotThrow()
        {
            var parameters = JObject.Parse("{\"n\": 99999999999999999999999999}").ToObject<Dictionary<string, object>>();

            Assert.That(ToolParameter.TryParseInt(parameters["n"], out int parsed), Is.False);
            Assert.That(parsed, Is.EqualTo(0));
            Assert.That(ToolParameter.ReadInt(parameters, "n", out int read), Is.EqualTo(ParameterStatus.InvalidType));
            Assert.That(read, Is.EqualTo(0));
            Assert.That(ToolParameter.GetClampedInt(parameters, "n", 20, 1, 100), Is.EqualTo(20));

            var token = JObject.Parse("{\"n\": 99999999999999999999999999}")["n"];
            Assert.That(ToolParameter.TryParseInt(token, out _), Is.False);
            Assert.That(ToolParameter.TryParseInt(((JValue)token).Value, out _), Is.False);
            Assert.That(ToolParameter.IsMissing(token), Is.False);
        }

        [Test]
        public void JsonPath_EditsItem_StartLineArrivesAsLongAndReadsAsInt()
        {
            var document = JObject.Parse("{\"edits\": [{\"start_line\": 3, \"old_lines\": \"a\", \"new_lines\": \"b\"}]}");
            var entry = ((JObject)document["edits"][0]).ToObject<Dictionary<string, object>>();

            Assert.That(ToolParameter.ReadInt(entry, "start_line", out int startLine, 1, int.MaxValue), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(startLine, Is.EqualTo(3));
            Assert.That(ToolParameter.ReadString(entry, "old_lines", out string oldLines), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(oldLines, Is.EqualTo("a"));
            Assert.That(ToolParameter.ReadString(entry, "new_lines", out string newLines), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(newLines, Is.EqualTo("b"));
        }

        [Test]
        public void JsonPath_EditsItemAsReadyDictionary_ReadsAsInt()
        {
            var entry = new Dictionary<string, object> { ["start_line"] = 7, ["old_lines"] = "a" };

            Assert.That(ToolParameter.ReadInt(entry, "start_line", out int startLine, 1, int.MaxValue), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(startLine, Is.EqualTo(7));
        }

        [Test]
        public void IpcStringDictionary_ReadsAndRefusesLikeTheTools()
        {
            var parameters = new Dictionary<string, object>
            {
                ["start_line"] = "3",
                ["end_line"] = "",
                ["include"] = "false",
                ["file_path"] = " C:\\src\\a.cs "
            };

            Assert.That(ToolParameter.ReadInt(parameters, "start_line", out int start, 1, int.MaxValue), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(start, Is.EqualTo(3));
            Assert.That(ToolParameter.ReadInt(parameters, "end_line", out int end, 1, int.MaxValue), Is.EqualTo(ParameterStatus.InvalidType));
            Assert.That(end, Is.EqualTo(0));
            Assert.That(ToolParameter.GetClampedInt(parameters, "end_line", 200, 1, 500), Is.EqualTo(200));
            Assert.That(ToolParameter.ReadBool(parameters, "include", out bool include), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(include, Is.False);
            Assert.That(ToolParameter.ReadString(parameters, "file_path", out string path), Is.EqualTo(ParameterStatus.Valid));
            Assert.That(path, Is.EqualTo(" C:\\src\\a.cs "));
        }
    }
}
