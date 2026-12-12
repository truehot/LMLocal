using LMLocal.Core.Common;
using LMLocal.Core.Models;
using NUnit.Framework;

namespace LMLocal.Tests.Unit
{
    [TestFixture]
    public class DebugStopTextTests
    {
        // ────────────────────────────── IsSimpleType ──────────────────────────────

        [TestCase("int")]
        [TestCase("uint")]
        [TestCase("long")]
        [TestCase("double")]
        [TestCase("decimal")]
        [TestCase("bool")]
        [TestCase("char")]
        [TestCase("string")]
        [TestCase("int?")]
        public void IsSimpleType_IsTrueForLanguageKeywords(string type)
        {
            Assert.That(DebugStopText.IsSimpleType(type), Is.True);
        }

        [TestCase("System.Int32")]
        [TestCase("System.String")]
        [TestCase("System.Boolean")]
        [TestCase("System.Decimal")]
        [TestCase("System.Guid")]
        [TestCase("System.DateTime")]
        [TestCase("System.DateTimeOffset")]
        [TestCase("System.TimeSpan")]
        [TestCase("System.Nullable<System.Int32>")]
        public void IsSimpleType_IsTrueForFullNames(string type)
        {
            Assert.That(DebugStopText.IsSimpleType(type), Is.True);
        }

        [TestCase("  int  ")]
        public void IsSimpleType_IgnoresSurroundingWhitespace(string type)
        {
            Assert.That(DebugStopText.IsSimpleType(type), Is.True);
        }

        [TestCase("Order")]
        [TestCase("System.Collections.Generic.List<int>")]
        [TestCase("MyNamespace.Color")]
        [TestCase("byte[]")]
        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        public void IsSimpleType_IsFalseForEverythingElse(string type)
        {
            Assert.That(DebugStopText.IsSimpleType(type), Is.False,
                "an unrecognized type must not be evaluated: reading its value can run code in the debugged process");
        }

        // ────────────────────────────── Unquote ──────────────────────────────

        [Test]
        public void Unquote_StripsTheQuotes()
        {
            Assert.That(DebugStopText.Unquote("\"text\""), Is.EqualTo("text"));
        }

        [Test]
        public void Unquote_KeepsAnUnquotedValue()
        {
            Assert.That(DebugStopText.Unquote("42"), Is.EqualTo("42"));
        }

        [Test]
        public void Unquote_HandlesEmptyStringLiteral()
        {
            Assert.That(DebugStopText.Unquote("\"\""), Is.EqualTo(string.Empty));
        }

        [TestCase("\"")]
        [TestCase(null)]
        public void Unquote_ReturnsShortOrNullValuesUnchanged(string value)
        {
            Assert.That(DebugStopText.Unquote(value), Is.EqualTo(value));
        }

        // ────────────────────────────── HasValue ──────────────────────────────

        [TestCase("null")]
        [TestCase("NULL")]
        [TestCase("Nothing")]
        [TestCase("")]
        [TestCase(null)]
        public void HasValue_IsFalseForTheNothingValues(string value)
        {
            Assert.That(DebugStopText.HasValue(value), Is.False);
        }

        [TestCase("0")]
        [TestCase("\"\"")]
        [TestCase("false")]
        [TestCase("{}")]
        public void HasValue_IsTrueForRealValues(string value)
        {
            Assert.That(DebugStopText.HasValue(value), Is.True);
        }

        // ────────────────────────────── Flatten ──────────────────────────────

        [Test]
        public void Flatten_ReplacesRealLineBreaksWithSpaces()
        {
            Assert.That(DebugStopText.Flatten("first\r\nsecond"), Is.EqualTo("first second"));
            Assert.That(DebugStopText.Flatten("first\nsecond"), Is.EqualTo("first second"));
        }

        [Test]
        public void Flatten_ReplacesEscapedLineBreaksWithSpaces()
        {
            Assert.That(DebugStopText.Flatten(@"first\r\nsecond"), Is.EqualTo("first second"));
        }

        [Test]
        public void Flatten_CollapsesRunsOfWhitespace()
        {
            Assert.That(DebugStopText.Flatten("  first \t  second  "), Is.EqualTo("first second"));
        }

        [Test]
        public void Flatten_KeepsABackslashThatIsNotAnEscape()
        {
            Assert.That(DebugStopText.Flatten(@"C:\temp\file.cs"), Is.EqualTo(@"C:\temp\file.cs"));
        }

        [Test]
        public void Flatten_KeepsABareEscapedLetterInsideAPath()
        {
            // "C:\new\table" contains \n and \t, which are not line breaks here.
            Assert.That(DebugStopText.Flatten(@"C:\new\table"), Is.EqualTo(@"C:\new\table"));
        }

        [Test]
        public void Flatten_ReplacesSeveralEscapedLineBreaks()
        {
            Assert.That(DebugStopText.Flatten(@"a\r\nb\r\nc"), Is.EqualTo("a b c"));
        }

        [TestCase("")]
        [TestCase(null)]
        public void Flatten_ReturnsEmptyValuesUnchanged(string value)
        {
            Assert.That(DebugStopText.Flatten(value), Is.EqualTo(value));
        }

        // ──────── language-specific types ────────

        [TestCase("str")]
        [TestCase("int")]
        [TestCase("bool")]
        [TestCase("float")]
        [TestCase("NoneType")]
        public void IsSimpleType_Python_AcceptsOnlyScalars(string type)
        {
            Assert.That(DebugStopText.IsSimpleType(type, DebugRuntimeFamily.Python), Is.True);
        }

        [TestCase("dict")]
        [TestCase("list")]
        [TestCase("MyClass")]
        [TestCase("SyntaxError")]
        [TestCase("bytes")]
        public void IsSimpleType_Python_RejectsEverythingElse(string type)
        {
            Assert.That(DebugStopText.IsSimpleType(type, DebugRuntimeFamily.Python), Is.False,
                "printing a container or an object would run repr inside the debugged process");
        }

        [TestCase("int")]
        [TestCase("unsigned __int64")]
        [TestCase("unsigned long long")]
        [TestCase("const double")]
        [TestCase("  const   unsigned   int  ")]
        [TestCase("size_t")]
        [TestCase("__int64")]
        public void IsSimpleType_Native_AcceptsBuiltInNumbers(string type)
        {
            Assert.That(DebugStopText.IsSimpleType(type, DebugRuntimeFamily.Native), Is.True);
        }

        [TestCase("Matrix *")]
        [TestCase("const Matrix &")]
        [TestCase("std::string")]
        [TestCase("unsigned __int64 *")]
        [TestCase("MyClass")]
        [TestCase("int []")]
        public void IsSimpleType_Native_RejectsPointersReferencesAndClasses(string type)
        {
            Assert.That(DebugStopText.IsSimpleType(type, DebugRuntimeFamily.Native), Is.False);
        }

        [TestCase("int")]
        [TestCase("str")]
        [TestCase("unsigned __int64")]
        public void IsSimpleType_UnknownLanguage_RejectsEverything(string type)
        {
            Assert.That(DebugStopText.IsSimpleType(type, DebugRuntimeFamily.Unknown), Is.False,
                "an unknown runtime must not be evaluated at all");
        }

        [Test]
        public void IsSimpleType_WithoutLanguage_KeepsTheManagedRules()
        {
            Assert.Multiple(() =>
            {
                Assert.That(DebugStopText.IsSimpleType("System.Int32"), Is.True);
                Assert.That(DebugStopText.IsSimpleType("str"), Is.False);
                Assert.That(DebugStopText.IsSimpleType("unsigned __int64"), Is.False);
            });
        }
    }
}
