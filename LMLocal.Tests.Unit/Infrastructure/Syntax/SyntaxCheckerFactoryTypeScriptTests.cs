using LMLocal.Infrastructure.Syntax;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Syntax
{
    /// <summary>TypeScript files reach the TypeScript checker, TSX has its own instance, and the checkers of other languages do not change.</summary>
    [TestFixture]
    public class SyntaxCheckerFactoryTypeScriptTests
    {
        private readonly SyntaxCheckerFactory _factory = new SyntaxCheckerFactory();

        [TestCase(".ts")]
        [TestCase(".mts")]
        [TestCase(".cts")]
        [TestCase(".TS")]
        public void GetChecker_TypeScriptExtensions_ReturnTheTypeScriptChecker(string extension)
        {
            Assert.That(_factory.GetChecker("example" + extension), Is.TypeOf<TypeScriptSyntaxChecker>());
        }

        [Test]
        public void GetChecker_OneCheckerInstanceIsSharedByThePlainTypeScriptExtensions()
        {
            ISyntaxChecker ts = _factory.GetChecker("a.ts");
            ISyntaxChecker mts = _factory.GetChecker("b.mts");
            ISyntaxChecker cts = _factory.GetChecker("c.cts");
            ISyntaxChecker declaration = _factory.GetChecker("d.d.ts");

            Assert.That(mts, Is.SameAs(ts));
            Assert.That(cts, Is.SameAs(ts));
            Assert.That(declaration, Is.SameAs(ts));
        }

        [Test]
        public void GetChecker_Tsx_HasItsOwnCheckerInstance()
        {
            ISyntaxChecker ts = _factory.GetChecker("a.ts");
            ISyntaxChecker tsx = _factory.GetChecker("a.tsx");

            Assert.That(tsx, Is.TypeOf<TypeScriptSyntaxChecker>());
            Assert.That(tsx, Is.Not.SameAs(ts));
        }

        [Test]
        public void GetChecker_OtherLanguages_AreNotAffected()
        {
            Assert.That(_factory.GetChecker("a.js"), Is.TypeOf<JsSyntaxChecker>());
            Assert.That(_factory.GetChecker("a.json"), Is.TypeOf<JsonSyntaxChecker>());
            Assert.That(_factory.GetChecker("a.jsx"), Is.Null);
            Assert.That(_factory.GetChecker("a.txt"), Is.Null);
        }
    }
}
