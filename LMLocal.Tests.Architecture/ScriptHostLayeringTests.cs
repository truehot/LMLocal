using System.IO;
using System.Linq;
using Mono.Cecil;
using NUnit.Framework;

namespace LMLocal.Tests.Architecture
{
    /// <summary>
    /// The script host runs the model's code in the sandbox, so it must stay a standalone process that knows nothing about the
    /// extension: it gets the compiled image and answers API calls, and it never links the assistant's types.
    /// </summary>
    [TestFixture]
    public class ScriptHostLayeringTests
    {
        private static string ScriptHostPath
        {
            get { return Path.Combine(TestContext.CurrentContext.TestDirectory, "LMLocal.ScriptHost.exe"); }
        }

        [Test]
        public void ScriptHostAssembly_Exists()
        {
            Assert.That(File.Exists(ScriptHostPath), Is.True, "LMLocal.ScriptHost.exe not found: " + ScriptHostPath);
        }

        [Test]
        public void ScriptHost_DoesNotReference_Extension()
        {
            Assert.That(File.Exists(ScriptHostPath), Is.True, "LMLocal.ScriptHost.exe not found: " + ScriptHostPath);

            using (var module = ModuleDefinition.ReadModule(ScriptHostPath))
            {
                var references = module.AssemblyReferences.Select(r => r.Name).ToList();

                Assert.That(references, Does.Not.Contain("LMLocal"), "the script host must not reference the extension assembly");
                Assert.That(references, Does.Not.Contain("LMLocal.Tests.Unit"));
            }
        }
    }
}
