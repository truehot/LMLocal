using System.Collections.Generic;
using LMLocal.Infrastructure.Syntax;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Syntax
{
    /// <summary>
    /// C and C++ files reach the C/C++ checker, C++ project files reach the XML checker, and other languages are not affected.
    /// </summary>
    [TestFixture]
    public class SyntaxCheckerFactoryCppTests
    {
        private readonly SyntaxCheckerFactory _factory = new SyntaxCheckerFactory();

        [TestCase(".c")]
        [TestCase(".cpp")]
        [TestCase(".cc")]
        [TestCase(".cxx")]
        [TestCase(".c++")]
        [TestCase(".ixx")]
        [TestCase(".cppm")]
        [TestCase(".h")]
        [TestCase(".hh")]
        [TestCase(".hpp")]
        [TestCase(".hxx")]
        [TestCase(".h++")]
        [TestCase(".inl")]
        [TestCase(".ipp")]
        [TestCase(".tpp")]
        [TestCase(".txx")]
        [TestCase(".CPP")]
        [TestCase(".HPP")]
        [TestCase(".H")]
        public void GetChecker_CppExtensions_ReturnTheCppChecker(string extension)
        {
            Assert.That(_factory.GetChecker("example" + extension), Is.TypeOf<CppSyntaxChecker>());
        }

        [Test]
        public void GetChecker_OneCheckerInstanceIsSharedByTheCppExtensions()
        {
            ISyntaxChecker cpp = _factory.GetChecker("a.cpp");
            ISyntaxChecker header = _factory.GetChecker("b.hpp");
            ISyntaxChecker module = _factory.GetChecker("c.ixx");

            Assert.That(header, Is.SameAs(cpp));
            Assert.That(module, Is.SameAs(cpp));
        }

        [TestCase("app.vcxproj")]
        [TestCase("App.vcxproj.filters")]
        [TestCase("APP.VCXPROJ")]
        public void GetChecker_CppProjectFiles_ReturnTheXmlChecker(string path)
        {
            Assert.That(_factory.GetChecker(path), Is.TypeOf<XmlSyntaxChecker>());
        }

        [Test]
        public void GetChecker_CppProjectFiles_AreValidatedAsXml()
        {
            ISyntaxChecker checker = _factory.GetChecker("App.vcxproj.filters");

            Assert.That(
                checker.IsSyntaxValid("<Project><ItemGroup><Filter Include=\"src\" /></ItemGroup></Project>", out List<SyntaxError> validErrors),
                Is.True);
            Assert.That(validErrors, Is.Empty);

            Assert.That(checker.IsSyntaxValid("<Project><ItemGroup></Project>", out List<SyntaxError> invalidErrors), Is.False);
            Assert.That(invalidErrors[0].Id, Is.EqualTo("XML-SYNTAX"));
        }

        [TestCase(".def")]
        [TestCase(".idl")]
        [TestCase(".inc")]
        [TestCase(".txt")]
        [TestCase(".rc")]
        public void GetChecker_FilesWithTheirOwnSyntax_AreNotChecked(string extension)
        {
            Assert.That(_factory.GetChecker("example" + extension), Is.Null);
        }

        [Test]
        public void GetChecker_OtherLanguages_AreNotAffected()
        {
            Assert.That(_factory.GetChecker("a.cs"), Is.Not.TypeOf<CppSyntaxChecker>());
            Assert.That(_factory.GetChecker("a.py"), Is.Not.TypeOf<CppSyntaxChecker>());
            Assert.That(_factory.GetChecker("a.js"), Is.Not.TypeOf<CppSyntaxChecker>());
        }

        [Test]
        public void GetChecker_CppFile_ReportsBraceError()
        {
            ISyntaxChecker checker = _factory.GetChecker("broken.cpp");

            Assert.That(checker.IsSyntaxValid("void f() {", out List<SyntaxError> errors), Is.False);
            Assert.That(errors[0].Id, Is.EqualTo("CPP-SYNTAX"));
            Assert.That(errors[0].Message, Does.Contain("Unclosed '{'"));
        }
    }
}
