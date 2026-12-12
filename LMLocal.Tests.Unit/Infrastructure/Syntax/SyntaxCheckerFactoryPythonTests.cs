using LMLocal.Infrastructure.Syntax;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Syntax
{
    /// <summary>
    /// Python files must reach the Python checker, and a Python extension must not change the checker of another language.
    /// </summary>
    [TestFixture]
    public class SyntaxCheckerFactoryPythonTests
    {
        private readonly SyntaxCheckerFactory _factory = new SyntaxCheckerFactory();

        [TestCase(".py")]
        [TestCase(".pyw")]
        [TestCase(".pyi")]
        [TestCase(".PY")]
        public void GetChecker_PythonExtensions_ReturnThePythonChecker(string extension)
        {
            Assert.That(_factory.GetChecker("example" + extension), Is.TypeOf<PythonSyntaxChecker>());
        }

        [Test]
        public void GetChecker_OneCheckerInstanceIsSharedByThePythonExtensions()
        {
            ISyntaxChecker py = _factory.GetChecker("a.py");
            ISyntaxChecker pyw = _factory.GetChecker("b.pyw");
            ISyntaxChecker pyi = _factory.GetChecker("c.pyi");

            Assert.That(pyw, Is.SameAs(py));
            Assert.That(pyi, Is.SameAs(py));
        }

        [Test]
        public void GetChecker_OtherLanguages_AreNotAffected()
        {
            Assert.That(_factory.GetChecker("a.cs"), Is.Not.TypeOf<PythonSyntaxChecker>());
            Assert.That(_factory.GetChecker("a.txt"), Is.Null);
        }
    }
}
