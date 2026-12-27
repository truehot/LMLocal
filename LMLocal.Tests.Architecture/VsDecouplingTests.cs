using System.IO;
using System.Linq;
using Mono.Cecil;
using NUnit.Framework;

namespace LMLocal.Tests.Architecture
{
    /// <summary>
    /// The shared classes must hold no Visual Studio dependency: the container supplies the implementation, so the code
    /// stays usable outside Visual Studio.
    /// </summary>
    [TestFixture]
    public class VsDecouplingTests
    {
        /// <summary>The classes that took Visual Studio in through a default constructor, a helper call or a nested DTO.</summary>
        private static readonly string[] VsFreeTypes =
        {
            "LMLocal.Application.SubAgents.ReadRefs.SymbolReferenceRecorder",
            "LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing.FolderSource",
            "LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing.WorkspaceSourceFactory",
            "LMLocal.Infrastructure.Tooling.BuiltInVs.Common.ToolFileOpener",
            "LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileLinkResolver",
            "LMLocal.Infrastructure.Tooling.ConsoleCommands.RunCommandPreparer",
        };

        private static readonly string[] ForbiddenNamespaces =
        {
            "Microsoft.VisualStudio",
            "EnvDTE",
            "LMLocal.Infrastructure.VisualStudio",
        };

        /// <summary>VS classes of the extension a shared class must reach through a port, not directly.</summary>
        private static readonly string[] ForbiddenExtensionTypes =
        {
            "LMLocal.Infrastructure.Tooling.BuiltInVs.Common.FileListing.SolutionSource",
            "LMLocal.Infrastructure.Tooling.BuiltInVs.Common.SolutionInspector",
            "LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations.GetSymbolInfo",
        };

        /// <summary>Separate NuGet package that works without Visual Studio: it is not a Visual Studio dependency.</summary>
        private const string ThreadingNamespace = "Microsoft.VisualStudio.Threading";

        private static string AssemblyPath
        {
            get { return Path.Combine(TestContext.CurrentContext.TestDirectory, "LMLocal.dll"); }
        }

        [TestCaseSource(nameof(VsFreeTypes))]
        public void Type_DoesNotReference_VisualStudio(string typeName)
        {
            Assert.That(File.Exists(AssemblyPath), Is.True, "LMLocal.dll not found: " + AssemblyPath);

            using (var module = ModuleDefinition.ReadModule(AssemblyPath))
            {
                var type = module.Types.FirstOrDefault(t => t.FullName == typeName);
                Assert.That(type, Is.Not.Null, typeName + " not found in LMLocal.dll");

                var violations = TypeReferenceCollector.Collect(type).Where(IsForbidden).OrderBy(n => n).ToList();

                Assert.That(violations, Is.Empty, typeName + " references Visual Studio:\n  " + string.Join("\n  ", violations));
            }
        }

        private static bool IsForbidden(string typeName)
        {
            if (ForbiddenExtensionTypes.Contains(typeName))
                return true;

            if (typeName == ThreadingNamespace || typeName.StartsWith(ThreadingNamespace + "."))
                return false;

            return ForbiddenNamespaces.Any(ns => typeName == ns || typeName.StartsWith(ns + "."));
        }
    }
}
