using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Syntax;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Syntax
{
    /// <summary>
    /// The C/C++ checker reports only structural errors and never blames a valid construct of any C or C++ standard.
    /// </summary>
    [TestFixture]
    public class CppSyntaxCheckerTests
    {
        private const string SyntaxId = "CPP-SYNTAX";
        private const string StringId = "CPP-STRING";
        private const string CharId = "CPP-CHAR";
        private const string CommentId = "CPP-COMMENT";
        private const string PreprocessorId = "CPP-PREPROC";

        private readonly CppSyntaxChecker _checker = new CppSyntaxChecker();

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   \t\r\n  ")]
        [TestCase("// only a comment")]
        [TestCase("/* only a comment */")]
        [TestCase("#pragma once\n")]
        public void EmptyOrCommentOnlySource_IsValid(string source)
        {
            AssertValid(source);
        }

        [Test]
        public void LeadingBom_DoesNotShiftTheFirstLineAndColumn()
        {
            AssertValid("\uFEFFint main() { return 0; }");

            SyntaxError error = AssertFirstError("\uFEFFint f() {", SyntaxId);
            Assert.That(error.StartLine, Is.EqualTo(1));
            Assert.That(error.StartColumn, Is.EqualTo(9));
            Assert.That(error.Message, Does.Contain("Unclosed '{'"));
        }

        [Test]
        public void C99Constructs_AreValid()
        {
            const string source = @"struct Point { int x; int y; };
struct Point p = { .x = 1, .y = 2 };
int arr[3] = { [0] = 1, [2] = 3 };
";
            AssertValid(source);
        }

        [Test]
        public void Cpp11LambdasAndDigitSeparators_AreValid()
        {
            const string source = @"auto f = [](int a) { return a * 2; };
auto g = [&f](const std::vector<int>& v) { return v.size(); };
long long a = 1'000'000;
unsigned long long b = 0xDEAD'BEEF;
int c = 0b1010'0101;
double d = 3.14'15e-2'0;
int e = 1'000_ms;
";
            AssertValid(source);
        }

        [Test]
        public void SignAfterHexDigitE_EndsTheNumberAsInMsvc()
        {
            AssertValid("int d = 0x1e-'0'; int x = 0x1e+'a';");
            AssertValid("double h = 0x1.8p+1; double k = 0X1P-3'0;");
        }

        [TestCase("const char* a = R\"( { \"unclosed )\";")]
        [TestCase("const char* b = R\"delim( )not_end\" )delim\";")]
        [TestCase("const wchar_t* c = LR\"(x)\";")]
        [TestCase("const char8_t* d = u8R\"(x)\";")]
        [TestCase("const char* e = R\"(line1\nline2)\";")]
        [TestCase("const char* f = R\"a\"(hello)a\"\";")]
        public void RawStringLiterals_AreValid(string source)
        {
            AssertValid(source);
        }

        [TestCase("const char* s = u8\"привет\";")]
        [TestCase("char16_t c = u'x';")]
        [TestCase("wchar_t w = L'x';")]
        [TestCase("const char* t = u8\"a\" \"b\";")]
        [TestCase("wchar_t q = U\"wide\";")]
        public void StringAndCharacterPrefixes_AreValid(string source)
        {
            AssertValid(source);
        }

        [Test]
        public void IdentifierBeforeAStringIsNotARawString()
        {
            AssertValid("const char* s = myR\"normal string\";");
        }

        [Test]
        public void Cpp17AndCpp20Constructs_AreValid()
        {
            const string source = @"template <typename T>
void f(T&& value)
{
    if constexpr (sizeof(T) > 4) { }
}

auto [first, second] = std::make_pair(1, 2);

template <typename T>
concept Sized = requires(T value) { value.size(); };

bool same = (left <=> right) == 0;
std::vector<std::map<int, int>> nested;
auto name = x < y ? 1 : 2;
";
            AssertValid(source);
        }

        [Test]
        public void Cpp20ModuleDeclaration_IsValid()
        {
            AssertValid("export module foo;\nimport bar;\n");
        }

        [Test]
        public void Cpp23ElifdefAndElifndef_AreValid()
        {
            const string source = @"#if defined(A)
int a;
#elifdef B
int b;
#elifndef C
int c;
#else
int d;
#endif
";
            AssertValid(source);
        }

        [Test]
        public void LineSplicingInLineCommentAndMacro_IsValid()
        {
            AssertValid("// comment \\\n still the same comment\nint x;\n");
            AssertValid("#define LONG_MACRO(a) \\\n    do { (a); } while (0)\nLONG_MACRO(1);\n");
        }

        [Test]
        public void MacroBodiesDoNotAffectBracketBalance()
        {
            const string source = @"#define BEGIN_NS namespace a {
#define END_NS }
#define STR(x) #x
#define OPEN_PAREN (
#define CLOSE_PAREN )
#define EMPTY
int x;
";
            AssertValid(source);
        }

        [Test]
        public void ErrorAndWarningDirectivesWithApostrophes_AreValid()
        {
            AssertValid("#error Don't compile this!\n");
            AssertValid("#warning It's deprecated\n");
        }

        [TestCase("int c = 'abcd';")]
        [TestCase("char q = '\\'';")]
        [TestCase("char b = '\\\\';")]
        [TestCase("char n = '\\n';")]
        public void CharacterLiterals_AreValid(string source)
        {
            AssertValid(source);
        }

        [Test]
        public void DollarAndAtSignAreAllowed()
        {
            AssertValid("int @x; int y$; int z = 1;\n");
        }

        [Test]
        public void BracketsInsideStringsAndCommentsAreIgnored()
        {
            const string source = "const char* s = \"{(\";\n// } )\n/* ] } */\nint x;\n";
            AssertValid(source);
        }

        [TestCase("#include \"a.h\"\n")]
        [TestCase("#include <vector>\n")]
        [TestCase("#include_next <vector>\n")]
        [TestCase("#include MY_HEADER\n")]
        [TestCase("#include \"dir/sub/file.hpp\" // trailing comment\n")]
        [TestCase("#include /* note */ \"abc.h\"\n")]
        public void IncludeDirectives_AreValid(string source)
        {
            AssertValid(source);
        }

        [Test]
        public void IncludeGuardHeader_IsValid()
        {
            const string source = @"#ifndef FOO_H
#define FOO_H

struct Forward;

#endif
";
            AssertValid(source);
        }

        [Test]
        public void ExternCHeaderWithBraceIdiom_IsValid()
        {
            const string source = @"#ifndef API_H
#define API_H
#ifdef __cplusplus
extern ""C"" {
#endif

struct S { int x; };
int add(int a, int b);

#ifdef __cplusplus
}
#endif
#endif
";
            AssertValid(source);
        }

        [Test]
        public void ConditionalOpenerLeavesUnclosedOrdinaryBraceReported()
        {
            const string source = @"#ifdef __cplusplus
extern ""C"" {
#endif
struct S {
";
            SyntaxError error = AssertFirstError(source, SyntaxId);
            Assert.That(error.StartLine, Is.EqualTo(4));
            Assert.That(error.Message, Does.Contain("Unclosed '{'"));
        }

        [Test]
        public void UnclosedBraceInsideFullExternCHeader_IsReported()
        {
            const string source = @"#ifdef __cplusplus
extern ""C"" {
#endif
struct S { int x;
#ifdef __cplusplus
}
#endif
";
            SyntaxError error = AssertFirstError(source, SyntaxId);
            Assert.That(error.StartLine, Is.EqualTo(4));
            Assert.That(error.Message, Does.Contain("Unclosed '{'"));
        }

        [TestCase("#ifndef API_H\n#define API_H\n\nstruct S {\n    int x;\n\n#endif\n", 4, "'{'")]
        [TestCase("#ifndef API_H\n#define API_H\nint f(int x;\n#endif\n", 3, "'('")]
        [TestCase("#ifndef API_H // guard\n/* note */\n#define API_H\nint a[2;\n#endif\n", 4, "'['")]
        public void UnclosedBracketInsideIncludeGuard_IsReported(string source, int expectedLine, string bracket)
        {
            SyntaxError error = AssertFirstError(source, SyntaxId);
            Assert.That(error.StartLine, Is.EqualTo(expectedLine));
            Assert.That(error.Message, Does.Contain("Unclosed " + bracket));
        }

        [Test]
        public void UnclosedBraceInsideExternCHeaderWithIncludeGuard_IsReported()
        {
            const string source = @"#ifndef API_H
#define API_H
#ifdef __cplusplus
extern ""C"" {
#endif
struct S { int x;
#ifdef __cplusplus
}
#endif
#endif
";
            SyntaxError error = AssertFirstError(source, SyntaxId);
            Assert.That(error.StartLine, Is.EqualTo(6));
            Assert.That(error.Message, Does.Contain("Unclosed '{'"));
        }

        [TestCase("#ifndef FOO_H\nint a;\n#define FOO_H\nnamespace a {\n#endif\n")]
        [TestCase("#ifndef FOO_H\n#define BAR_H\nnamespace a {\n#endif\n")]
        public void IfndefNotFollowedByDefineOfItsName_KeepsBracketsConditional(string source)
        {
            AssertValid(source);
        }

        [Test]
        public void ConditionalBracketsBalancedOnEachPath_AreValid()
        {
            const string source = "int f() {\n#ifdef X\n    return (\n#endif\n#ifndef X\n    return 1;\n}\n#endif\n#ifdef X\n    2);\n}\n#endif\n";
            AssertValid(source);
        }

        [Test]
        public void BrokenCodeInsideOptionalBranch_IsNotBlamedOnTheClosingBrace()
        {
            const string source = "struct IStill {\n    void A();\n#ifdef NOT_IMPLEMENTED\n    M(B(int) PURE;\n#endif\n};\nint z;\n";
            AssertValid(source);
        }

        [Test]
        public void OrdinaryBracketUnderOptionalOne_IsReportedAsMismatch()
        {
            const string source = "void f() {\n    int x = (1\n#ifdef X\n        + (2\n#endif\n}\n";
            SyntaxError error = AssertFirstError(source, SyntaxId);
            Assert.That(error.StartLine, Is.EqualTo(6));
            Assert.That(error.Message, Does.Contain("Mismatched '}'"));
            Assert.That(error.Message, Does.Contain("opened at line 2"));
        }

        [Test]
        public void StrayCloserInsideExternCHeader_IsStillReported()
        {
            const string source = "#ifdef __cplusplus\nextern \"C\" {\n#endif\nint x = 1);\n#ifdef __cplusplus\n}\n#endif\n";
            SyntaxError error = AssertFirstError(source, SyntaxId);
            Assert.That(error.StartLine, Is.EqualTo(4));
            Assert.That(error.Message, Does.Contain("Mismatched ')'"));
        }

        [Test]
        public void DeepBracketStackAtDirective_DegradesWithoutErrors()
        {
            AssertValid(new string('{', 300) + "\n#ifdef X\n#endif\n");

            SyntaxError error = AssertFirstError(new string('{', 200) + "\n#ifdef X\n#endif\n", SyntaxId);
            Assert.That(error.Message, Does.Contain("Unclosed '{'"));
        }

        [Test]
        public void OptionalCloserOfOrdinaryBraceBalancedLater_IsValid()
        {
            AssertValid("#ifdef X\n{\n#endif\n{\n#ifdef X\n}\n#endif\n}\n");
        }

        [Test]
        public void OrdinaryBraceClosedInComplementaryConditionals_IsValid()
        {
            AssertValid("void f() {\n#ifdef X\n}\n#endif\n#ifndef X\n}\n#endif\n");

            SyntaxError later = AssertFirstError("void f() {\n#ifdef X\n}\n#endif\n#ifndef X\n}\n#endif\nint z = (1;\n", SyntaxId);
            Assert.That(later.StartLine, Is.EqualTo(8));
            Assert.That(later.Message, Does.Contain("Unclosed '('"));
        }

        [Test]
        public void PairedNamespaceIfdefWithoutClosingBrace_IsValid()
        {
            AssertValid("#ifdef NS\nnamespace a {\n#endif\n");

            SyntaxError error = AssertFirstError("#ifdef NS\nnamespace a {\n#endif\nconst char* s = \"abc", StringId);
            Assert.That(error.Message, Does.Contain("Unclosed string literal"));
        }

        [TestCase("#if 0\nconst char* s = R\"(\n#endif\n)\";\n#endif\nint z;\n")]
        [TestCase("#if 0\nauto s = u8R\"xy(\n#endif\n)\"\n)xy\";\n#endif\nint z;\n")]
        [TestCase("#if 0\nauto s = R\"(abc\n#endif\nint z;\n")]
        [TestCase("#if 0\n#define TEXT R\"(\n#endif\n)\"\n#endif\nint z;\n")]
        [TestCase("#pragma message(R\"(\n)\")\nint z;\n")]
        [TestCase("#pragma message(myR\"x\")\nint z;\n")]
        public void RawStringInsideDisabledCodeOrDirectiveTail_IsSkippedWhole(string source)
        {
            AssertValid(source);
        }

        [TestCase("#define ENABLED(x) 1\n\n#if ENABLED(\"/*\")\nint x;\n#endif\n")]
        [TestCase("#define ENABLED(x) 1\n\n#if ENABLED(R\"(\n#endif\n)\")\nint x;\n#endif\n")]
        [TestCase("#if A\n#elif ENABLED(\"/*\")\nint x;\n#endif\n")]
        [TestCase("#if A\n#elif ENABLED(R\"(\n#endif\n)\")\nint x;\n#endif\n")]
        public void LiteralsInsideIfAndElifConditions_AreSkippedWhole(string source)
        {
            AssertValid(source);
        }

        [TestCase("#if 1'000 /* first\n   Don't worry */\nint x;\n#endif\n")]
        [TestCase("#pragma pack(1'0) /* first\n   Don't worry */\nint x;\n")]
        public void DigitSeparatorInDirective_IsNotACharacterLiteral(string source)
        {
            AssertValid(source);
        }

        [TestCase("#if 1'000 /* unclosed\nint x;\n#endif\n")]
        [TestCase("#pragma pack(1'0) /* unclosed\nint x;\n")]
        public void UnclosedCommentAfterDigitSeparatorInDirective_ReportsCppComment(string source)
        {
            AssertFirstError(source, CommentId);
        }

        [TestCase("#if 0 /* note */\nconst char* s = \"x\n#endif\nint z;\n")]
        [TestCase("#if (0)\nconst char* s = \"x\n#endif\nint z;\n")]
        public void ZeroConditionWithCommentOrParentheses_StillDisablesTheBranch(string source)
        {
            AssertValid(source);
        }

        [TestCase("#if 0 == '0'\nconst char* s = \"x\n#endif\n")]
        [TestCase("#if A\n#elif 0 + R\"(\n)\"\nconst char* s = \"x\n#endif\n")]
        public void ZeroConditionWithLiteral_IsNotTreatedAsZero(string source)
        {
            AssertFirstError(source, StringId);
        }

        [Test]
        public void UnclosedRawStringsInsideIfZero_DoNotHideLaterErrors()
        {
            SyntaxError error = AssertFirstError("#if 0\nauto a = R\"(x\nauto b = R\"q(y\nauto c = R\"(z\n#endif\nint z = (1;\n", SyntaxId);
            Assert.That(error.StartLine, Is.EqualTo(6));
            Assert.That(error.Message, Does.Contain("Unclosed '('"));
        }

        [Test]
        public void IfZeroBlockWithBrokenCode_IsValid()
        {
            const string source = "#if 0\nvoid f() {\nconst char* s = \"unclosed\n`garbage`\n#ifdef X\nint y;\n#endif\n#endif\nint z;\n";
            AssertValid(source);
        }

        [Test]
        public void IfZeroWithRealErrorInElseBranch_IsInvalid()
        {
            SyntaxError error = AssertFirstError("#if 0\nint a;\n#else\nconst char* s = \"abc\n#endif\n", StringId);
            Assert.That(error.StartLine, Is.EqualTo(4));
        }

        [Test]
        public void SymmetricSplitBraces_AreValidated()
        {
            AssertValid("#ifdef W\nif (a) {\n#else\nif (b) {\n#endif\n}\n");

            SyntaxError error = AssertFirstError("#ifdef W\nif (a) {\n#else\nif (b) {\n#endif\n", SyntaxId);
            Assert.That(error.Message, Does.Contain("Unclosed '{'"));
        }

        [Test]
        public void AsymmetricSplitBraces_DoNotReportFalsePositives()
        {
            AssertValid("#ifdef X\nif (a) {\n#else\nf();\n#endif\n");

            SyntaxError error = AssertFirstError("#ifdef X\nif (a) {\n#else\nf();\n#endif\nconst char* s = \"abc", StringId);
            Assert.That(error.StartLine, Is.EqualTo(6));
        }

        [Test]
        public void AsymmetricSplitBracesInsideNestedConditionals_DoNotReportFalsePositives()
        {
            AssertValid("#ifdef OUTER\n#ifdef INNER\nif (a) {\n#endif\n#else\nf();\n#endif\n");

            AssertValid("#ifdef A\nint x = (1;\n#else\nint y = 2;\n#endif\n");

            SyntaxError error = AssertFirstError("#ifdef A\nint x = (1;\n#else\nint y = 2;\n#endif\nconst char* s = \"abc", StringId);
            Assert.That(error.StartLine, Is.EqualTo(6));
        }

        [TestCase("#ifdef A\nint a;\n#  endif\n")]
        [TestCase("#  ifdef A\nint a;\n#endif\n")]
        [TestCase("#  ifdef X\nvoid f() {\n#  else\nvoid f(int) {\n#  endif\n}\n")]
        [TestCase("#\tif 0\nconst char* s = \"abc\n# endif\n")]
        [TestCase("#/**/if 1\nint a;\n#endif\n")]
        [TestCase("# /* note */ ifdef A\nint a;\n#\\\nendif\n")]
        public void DirectivesWithSpacesAfterHash_AreRecognized(string source)
        {
            AssertValid(source);
        }

        [Test]
        public void LineSplicesInsideIncludePathAndCommentEnd_AreValid()
        {
            AssertValid("#include <vec\\\ntor>\nint a;\n");
            AssertValid("#include \"my\\\nheader.h\"\nint a;\n");
            AssertValid("/* comment *\\\n/\nint a;\n");
            AssertValid("#include \"dir\\file.h\"\n");
        }

        [Test]
        public void IncludeAndDefineInsideIfZero_AreNotChecked()
        {
            AssertValid("#if 0\n#define OLD \"unclosed\n#include <unclosed\n#endif\nint z;\n");
        }

        [Test]
        public void IfZeroBranch_DoesNotDisableBracketChecks()
        {
            AssertValid("#if 0\nold\n#else\nif (a) {\n#endif\n}\n");

            SyntaxError later = AssertFirstError("#if 0\nold\n#else\nif (a) {\n#endif\n}\nint z = (1;\n", SyntaxId);
            Assert.That(later.StartLine, Is.EqualTo(7));
            Assert.That(later.Message, Does.Contain("Unclosed '('"));
        }

        [Test]
        public void ElseAfterIfZero_ReportsItsUnclosedBrace()
        {
            SyntaxError error = AssertFirstError("#if 0\nold\n#else\nif (a) {\n#endif\n", SyntaxId);
            Assert.That(error.StartLine, Is.EqualTo(4));
            Assert.That(error.Message, Does.Contain("Unclosed '{'"));
        }

        [Test]
        public void ElifZeroBranch_DoesNotDisableBracketChecks()
        {
            AssertValid("#ifdef A\nif (a) {\n#elif 0\nold\n#else\nif (b) {\n#endif\n}\n");

            SyntaxError later = AssertFirstError("#ifdef A\nif (a) {\n#elif 0\nold\n#else\nif (b) {\n#endif\n}\nint z = (1;\n", SyntaxId);
            Assert.That(later.StartLine, Is.EqualTo(9));
            Assert.That(later.Message, Does.Contain("Unclosed '('"));
        }

        [Test]
        public void TypographicQuotesInsideCommentOrString_AreValid()
        {
            AssertValid("/* \u201Cquoted\u201D */\nconst char* s = \"\u2018x\u2019\";\n");
        }

        [Test]
        public void MarkdownFenceOutsideCode_ReportsCppSyntax()
        {
            SyntaxError error = AssertFirstError("```cpp\nint main() {}\n```", SyntaxId);
            Assert.That(error.StartLine, Is.EqualTo(1));
            Assert.That(error.StartColumn, Is.EqualTo(1));
            Assert.That(error.Message, Does.Contain("Unexpected character '`'"));
        }

        [Test]
        public void TypographicQuotesOutsideStrings_ReportCppSyntax()
        {
            SyntaxError error = AssertFirstError("int a = \u201C1\u201D;", SyntaxId);
            Assert.That(error.StartColumn, Is.EqualTo(9));
            Assert.That(error.Message, Does.Contain("outside string or comment"));
        }

        [Test]
        public void UnclosedStringAtEndOfFile_ReportsCppString()
        {
            SyntaxError error = AssertFirstError("int x;\nconst char* s = \"abc", StringId);
            Assert.That(error.StartLine, Is.EqualTo(2));
            Assert.That(error.StartColumn, Is.EqualTo(17));
            Assert.That(error.Message, Does.Contain("Unclosed string literal"));
        }

        [Test]
        public void UnclosedStringAtEndOfFile_DoesNotReportSwallowedBrackets()
        {
            SyntaxError[] errors = Check("void f() {\n    const char* s = \"abc");

            Assert.That(errors.Length, Is.EqualTo(1));
            Assert.That(errors[0].Id, Is.EqualTo(StringId));
        }

        [Test]
        public void NewlineInsideString_ReportsCppString()
        {
            SyntaxError error = AssertFirstError("const char* s = \"abc\ndef\";", StringId);
            Assert.That(error.StartLine, Is.EqualTo(1));
            Assert.That(error.StartColumn, Is.EqualTo(17));
        }

        [Test]
        public void LiteralAfterPlainIdentifier_ReportsQuoteColumn()
        {
            Assert.That(AssertFirstError("x = foo\"abc\n", StringId).StartColumn, Is.EqualTo(8));
            Assert.That(AssertFirstError("x = foo'a\n", CharId).StartColumn, Is.EqualTo(8));
            Assert.That(AssertFirstError("const char* s = u8\"abc\n", StringId).StartColumn, Is.EqualTo(17));
        }

        [Test]
        public void SplicedStringSpanningTwoLines_IsValid()
        {
            AssertValid("const char* s = \"abc\\\ndef\";\n");
        }

        [TestCase("const char* s = \"foo\\\\\nn\";\n")]
        [TestCase("char c = '\\\\\nn';\n")]
        [TestCase("#error \"abc \\\ndef\"\nint x;\n")]
        [TestCase("#pragma message(\"abc \\\ndef\")\nint x;\n")]
        public void LineSpliceBeforeEscapedCharacter_IsValid(string source)
        {
            AssertValid(source);
        }

        [Test]
        public void UnclosedRawString_ReportsCppString()
        {
            SyntaxError error = AssertFirstError("const char* s = R\"(abc", StringId);
            Assert.That(error.Message, Does.Contain("Unclosed raw string literal"));
        }

        [Test]
        public void RawStringDelimiterWithSpace_ReportsCppString()
        {
            SyntaxError error = AssertFirstError("const char* s = R\"a b(...)a b\";", StringId);
            Assert.That(error.StartLine, Is.EqualTo(1));
            Assert.That(error.StartColumn, Is.EqualTo(17));
            Assert.That(error.Message, Does.Contain("raw string"));
        }

        [Test]
        public void RawStringDelimiterLongerThanSixteenCharacters_ReportsCppString()
        {
            AssertFirstError("const char* s = R\"abcdefghijklmnopq(...)abcdefghijklmnopq\";", StringId);
        }

        [Test]
        public void UnclosedCharacterLiteral_ReportsCppChar()
        {
            SyntaxError atNewLine = AssertFirstError("char c = 'a\nint x;\n", CharId);
            Assert.That(atNewLine.StartLine, Is.EqualTo(1));
            Assert.That(atNewLine.Message, Does.Contain("Unclosed character literal"));

            SyntaxError atEndOfFile = AssertFirstError("char c = 'a", CharId);
            Assert.That(atEndOfFile.Message, Does.Contain("Unclosed character literal"));
        }

        [Test]
        [TestCase("char c = '';\n")]
        [TestCase("char c = '\\\n';\n")]
        public void EmptyCharacterLiteral_ReportsCppChar(string source)
        {
            SyntaxError error = AssertFirstError(source, CharId);
            Assert.That(error.Message, Does.Contain("Empty character literal"));
        }

        [Test]
        public void UnclosedBlockComment_ReportsCppComment()
        {
            SyntaxError error = AssertFirstError("int x;\nint y; /* unclosed", CommentId);
            Assert.That(error.StartLine, Is.EqualTo(2));
            Assert.That(error.StartColumn, Is.EqualTo(8));
            Assert.That(error.Message, Does.Contain("Unclosed comment"));
        }

        [TestCase("void f() { } }", 1)]
        [TestCase("int a[2]];", 1)]
        [TestCase("f();)", 1)]
        public void UnmatchedClosingBracket_ReportsCppSyntax(string source, int expectedLine)
        {
            SyntaxError error = AssertFirstError(source, SyntaxId);
            Assert.That(error.StartLine, Is.EqualTo(expectedLine));
            Assert.That(error.Message, Does.Contain("with no matching"));
        }

        [Test]
        public void MismatchedBrackets_ReportCppSyntax()
        {
            SyntaxError error = AssertFirstError("int f() { return (1]; }", SyntaxId);
            Assert.That(error.Message, Does.Contain("Mismatched"));
            Assert.That(error.Message, Does.Contain("to close"));

            AssertFirstError("void f() { ( }", SyntaxId);
        }

        [TestCase("void f() {", "'{'")]
        [TestCase("int x = (1;", "'('")]
        [TestCase("int a[2;", "'['")]
        public void UnclosedBracketAtEndOfFile_ReportsCppSyntax(string source, string bracket)
        {
            SyntaxError error = AssertFirstError(source, SyntaxId);
            Assert.That(error.Message, Does.Contain("Unclosed " + bracket));
            Assert.That(error.StartLine, Is.EqualTo(1));
            Assert.That(error.EndColumn, Is.GreaterThan(error.StartColumn));
        }

        [TestCase("#endif\n", "#endif")]
        [TestCase("#else\n", "#else")]
        [TestCase("#elif X\n", "#elif")]
        public void ConditionalDirectiveWithoutIf_ReportsCppPreproc(string source, string directive)
        {
            SyntaxError error = AssertFirstError(source, PreprocessorId);
            Assert.That(error.Message, Does.Contain(directive));
            Assert.That(error.Message, Does.Contain("without a matching #if"));
        }

        [Test]
        public void DuplicateElseAndElifAfterElse_ReportCppPreproc()
        {
            SyntaxError duplicateElse = AssertFirstError("#if A\n#else\n#else\n#endif\n", PreprocessorId);
            Assert.That(duplicateElse.StartLine, Is.EqualTo(3));
            Assert.That(duplicateElse.Message, Does.Contain("Duplicate #else"));

            SyntaxError elifAfterElse = AssertFirstError("#if A\n#else\n#elif B\n#endif\n", PreprocessorId);
            Assert.That(elifAfterElse.StartLine, Is.EqualTo(3));
            Assert.That(elifAfterElse.Message, Does.Contain("#elif after #else"));
        }

        [TestCase("#ifdef FOO\nint a;\n", "ifdef")]
        [TestCase("#ifndef FOO\nint a;\n", "ifndef")]
        [TestCase("#if 1\nint a;\n", "if")]
        public void UnclosedConditionalDirective_ReportsCppPreproc(string source, string keyword)
        {
            SyntaxError error = AssertFirstError(source, PreprocessorId);
            Assert.That(error.Message, Does.Contain("Unclosed #" + keyword));
            Assert.That(error.StartLine, Is.EqualTo(1));
            Assert.That(error.StartColumn, Is.EqualTo(1));
        }

        [TestCase("#include \"foo.h")]
        [TestCase("#include <vector")]
        [TestCase("#include /* note */ \"abc.h\n")]
        [TestCase("#include \\\n<vector\n")]
        public void UnclosedIncludePath_ReportsCppPreproc(string source)
        {
            SyntaxError error = AssertFirstError(source, PreprocessorId);
            Assert.That(error.Message, Does.Contain("Unclosed #include path"));
        }

        [Test]
        public void UnclosedStringInsideDefine_ReportsCppString()
        {
            AssertFirstError("#define X \"abc", StringId);
        }

        [Test]
        public void MixedLineEndings_KeepLineNumbers()
        {
            Assert.That(AssertFirstError("int a;\r\nint b;\r\n}", SyntaxId).StartLine, Is.EqualTo(3));
            Assert.That(AssertFirstError("int a;\rint b;\r}", SyntaxId).StartLine, Is.EqualTo(3));
            Assert.That(AssertFirstError("int a;\nint b;\n}", SyntaxId).StartLine, Is.EqualTo(3));
        }

        [Test]
        public void MoreThanTenErrors_AreTruncatedToTen()
        {
            SyntaxError[] errors = Check(new string('}', 50));
            Assert.That(errors.Length, Is.EqualTo(10));
        }

        [Test]
        public void OneInstanceKeepsParallelResultsSeparate()
        {
            var failures = new ConcurrentQueue<int>();

            Parallel.For(0, 400, new ParallelOptions { MaxDegreeOfParallelism = 16 }, i =>
            {
                bool expected = i % 2 == 0;
                int line = i % 7 + 2;
                string source = new string('\n', line - 1) + (expected ? "void f() { }" : "void f() {");
                bool actual = _checker.IsSyntaxValid(source, out List<SyntaxError> errors);

                if (actual != expected || (expected && errors.Count != 0) ||
                    (!expected && (errors.Count == 0 || errors[0].Id != SyntaxId || errors[0].StartLine != line)))
                    failures.Enqueue(i);
            });

            Assert.That(failures, Is.Empty);
        }

        private void AssertValid(string source)
        {
            SyntaxError[] errors = Check(source);
            Assert.That(errors, Is.Empty, "expected valid, got:\n" + Describe(errors));
        }

        private SyntaxError AssertFirstError(string source, string expectedId)
        {
            SyntaxError[] errors = Check(source);
            Assert.That(errors, Is.Not.Empty, "expected a syntax error");
            Assert.That(errors[0].Id, Is.EqualTo(expectedId), Describe(errors));
            Assert.That(errors[0].Severity, Is.EqualTo("Error"));
            Assert.That(errors[0].StartLine, Is.GreaterThan(0));
            Assert.That(errors[0].StartColumn, Is.GreaterThan(0));
            Assert.That(errors[0].Message, Does.StartWith("Line "));
            return errors[0];
        }

        private SyntaxError[] Check(string source)
        {
            _checker.IsSyntaxValid(source, out List<SyntaxError> errors);
            return errors.ToArray();
        }

        private static string Describe(IEnumerable<SyntaxError> errors)
        {
            var text = new StringBuilder();
            foreach (SyntaxError error in errors)
                text.AppendLine(error.Id + " " + error.StartLine + ":" + error.StartColumn + " " + error.Message);
            return text.ToString();
        }
    }
}
