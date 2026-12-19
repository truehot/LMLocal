using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LMLocal.Core.Common;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting
{
    /// <summary>
    /// One compile error of a script, with the line of the model's code it belongs to.
    /// </summary>
    internal sealed class ScriptDiagnostic
    {
        public ScriptDiagnostic(int line, string id, string message)
        {
            Line = line;
            Id = id;
            Message = message;
        }

        /// <summary>Line of the script code, 1-based; global usings are in a separate tree and never shift it.</summary>
        public int Line { get; }

        public string Id { get; }

        public string Message { get; }
    }

    /// <summary>
    /// Outcome of a script compilation: the in-memory image to run, or the errors that stopped it.
    /// </summary>
    internal sealed class ScriptCompilationResult
    {
        private ScriptCompilationResult()
        {
        }

        public bool Success { get; private set; }

        public byte[] AssemblyImage { get; private set; }

        public byte[] PdbImage { get; private set; }

        public IReadOnlyList<ScriptDiagnostic> Errors { get; private set; }

        /// <summary>The compilation the allow-list check runs on, so the checked code is exactly the emitted code.</summary>
        public CSharpCompilation Compilation { get; private set; }

        /// <summary>The syntax tree of the model's code, the only tree with line numbers that belong to the script.</summary>
        public SyntaxTree ScriptTree { get; private set; }

        internal static ScriptCompilationResult Failed(IReadOnlyList<ScriptDiagnostic> errors, CSharpCompilation compilation, SyntaxTree scriptTree)
        {
            return new ScriptCompilationResult
            {
                Success = false,
                Errors = errors ?? new List<ScriptDiagnostic>(),
                Compilation = compilation,
                ScriptTree = scriptTree
            };
        }

        internal static ScriptCompilationResult Succeeded(byte[] image, byte[] pdb, CSharpCompilation compilation, SyntaxTree scriptTree)
        {
            return new ScriptCompilationResult
            {
                Success = true,
                AssemblyImage = image,
                PdbImage = pdb,
                Errors = new ScriptDiagnostic[0],
                Compilation = compilation,
                ScriptTree = scriptTree
            };
        }
    }

    /// <summary>
    /// Compiles script code into an in-memory assembly; compiling never runs the code.
    /// </summary>
    internal interface IScriptCompiler
    {
        /// <summary>Compiles the code and returns the image to run or the errors that stopped it.</summary>
        ScriptCompilationResult Compile(string code);
    }

    /// <summary>
    /// Roslyn compilation of one script: release mode with a portable PDB, so an exception names its script line and benchmarks measure release code.
    /// </summary>
    internal sealed class ScriptCompiler : IScriptCompiler
    {
        /// <summary>Longest code the tool accepts, checked before parsing.</summary>
        internal const int MaxCodeLength = 100000;

        /// <summary>Path given to the script tree; it appears in stack traces as the script file name.</summary>
        internal const string ScriptFileName = "script.cs";

        private const string GlobalUsingsFileName = "script-globals.cs";

        /// <summary>Namespaces every script starts with, so the model does not spend context on them.</summary>
        private const string GlobalUsingsSource =
@"global using System;
global using System.Collections.Generic;
global using System.Diagnostics;
global using System.Globalization;
global using System.IO;
global using System.Linq;
global using System.Text;
global using System.Text.RegularExpressions;
global using Newtonsoft.Json.Linq;
global using System.Xml.Linq;
global using LMLocal.ScriptHost.Api;
";

        private const string PolyfillsFileName = "script-polyfills.cs";

        /// <summary>
        /// Array slices (<c>array[1..3]</c>) need <c>RuntimeHelpers.GetSubArray</c>, which .NET Framework 4.8 lacks; mscorlib
        /// already has a <c>RuntimeHelpers</c>, so a copy in the script host is ignored and only a type in the script's own
        /// compilation is used. It is outside the script tree and not on the allow list, so a direct call is rejected.
        /// </summary>
        private const string PolyfillsSource =
@"namespace System.Runtime.CompilerServices
{
    internal static class RuntimeHelpers
    {
        public static T[] GetSubArray<T>(T[] array, System.Range range)
        {
            if (array == null) throw new System.ArgumentNullException(nameof(array));
            var slice = range.GetOffsetAndLength(array.Length);
            var result = new T[slice.Length];
            System.Array.Copy(array, slice.Offset, result, 0, slice.Length);
            return result;
        }
    }
}
";

        private static readonly ConcurrentDictionary<string, IReadOnlyList<MetadataReference>> ReferenceCache =
            new ConcurrentDictionary<string, IReadOnlyList<MetadataReference>>(StringComparer.OrdinalIgnoreCase);

        private static readonly CSharpParseOptions ParseOptions = new CSharpParseOptions(LanguageVersion.Latest);

        private static readonly CSharpCompilationOptions CompilationOptions = new CSharpCompilationOptions(
            OutputKind.ConsoleApplication,
            optimizationLevel: OptimizationLevel.Release,
            allowUnsafe: false,
            checkOverflow: false,
            platform: Platform.AnyCpu,
            concurrentBuild: true,
            deterministic: true);

        private static readonly EmitOptions EmitOptions = new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb);

        private readonly string _scriptHostAssemblyPath;

        /// <param name="scriptHostAssemblyPath">Explicit path of LMLocal.ScriptHost.exe; by default the file next to the extension assembly is used.</param>
        public ScriptCompiler(string scriptHostAssemblyPath = null)
        {
            _scriptHostAssemblyPath = scriptHostAssemblyPath;
        }

        /// <summary>Path of the script host assembly the compilation references; null when it was not found.</summary>
        public string ScriptHostAssemblyPath => ResolveScriptHostAssemblyPath();

        public ScriptCompilationResult Compile(string code)
        {
            if (code == null)
                code = string.Empty;

            if (code.Length > MaxCodeLength)
            {
                return ScriptCompilationResult.Failed(
                    new[] { new ScriptDiagnostic(1, "SC001", $"The script is longer than {MaxCodeLength} characters.") },
                    null,
                    null);
            }

            string scriptHostPath = ResolveScriptHostAssemblyPath();
            if (scriptHostPath == null)
            {
                InternalLogger.Warn("LMLocal.ScriptHost.exe was not found next to the extension; scripts that use the script API will not compile.");
            }

            SyntaxTree globalUsingsTree = CSharpSyntaxTree.ParseText(GlobalUsingsSource, ParseOptions, GlobalUsingsFileName, System.Text.Encoding.UTF8);
            SyntaxTree scriptTree = CSharpSyntaxTree.ParseText(code, ParseOptions, ScriptFileName, System.Text.Encoding.UTF8);

            var trees = new List<SyntaxTree> { globalUsingsTree, scriptTree };

            if (scriptHostPath != null)
                trees.Add(CSharpSyntaxTree.ParseText(PolyfillsSource, ParseOptions, PolyfillsFileName, System.Text.Encoding.UTF8));

            CSharpCompilation compilation = CSharpCompilation.Create(
                "LMLocalScript_" + Guid.NewGuid().ToString("N"),
                trees,
                GetReferences(scriptHostPath),
                CompilationOptions);

            using (var imageStream = new MemoryStream())
            using (var pdbStream = new MemoryStream())
            {
                EmitResult emitResult = compilation.Emit(imageStream, pdbStream, options: EmitOptions);

                if (!emitResult.Success)
                {
                    List<ScriptDiagnostic> errors = new List<ScriptDiagnostic>(ToDiagnostics(emitResult.Diagnostics, scriptTree));

                    if (scriptHostPath == null)
                        errors.Add(new ScriptDiagnostic(0, "SC003", "LMLocal.ScriptHost.exe is not deployed next to the extension, so the script API (Solution, Files, Scratch, Json, Csv, Bench) is unavailable."));

                    return ScriptCompilationResult.Failed(errors, compilation, scriptTree);
                }

                return ScriptCompilationResult.Succeeded(imageStream.ToArray(), pdbStream.ToArray(), compilation, scriptTree);
            }
        }

        /// <summary>
        /// Metadata references of a script: the runtime assemblies of the Visual Studio process, the script host's Newtonsoft.Json and the script host API.
        /// </summary>
        private static IReadOnlyList<MetadataReference> GetReferences(string scriptHostAssemblyPath)
        {
            return ReferenceCache.GetOrAdd(scriptHostAssemblyPath ?? string.Empty, CreateReferences);
        }

        private static IReadOnlyList<MetadataReference> CreateReferences(string scriptHostAssemblyPath)
        {
            var paths = new List<string>
            {
                TryGetAssemblyLocation(typeof(object).Assembly),
                TryGetAssemblyLocation(typeof(System.Linq.Enumerable).Assembly),
                TryGetAssemblyLocation(typeof(System.Text.RegularExpressions.Regex).Assembly),
                TryGetAssemblyLocation(typeof(System.Xml.Linq.XDocument).Assembly),
                TryGetAssemblyLocation(typeof(System.Xml.XmlReader).Assembly),
                TryGetAssemblyLocation(typeof(Microsoft.CSharp.RuntimeBinder.Binder).Assembly),
                ResolveNewtonsoftAssemblyPath(scriptHostAssemblyPath),
                scriptHostAssemblyPath
            };

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var references = new List<MetadataReference>(paths.Count);

            foreach (string path in paths)
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path) || !seen.Add(path))
                    continue;

                references.Add(MetadataReference.CreateFromFile(path));
            }

            return references;
        }

        /// <summary>
        /// Prefers the Newtonsoft.Json assembly shipped beside LMLocal.ScriptHost.exe so scripts compile against the same version the sandbox loads.
        /// </summary>
        internal static string ResolveNewtonsoftAssemblyPath(string scriptHostAssemblyPath)
        {
            if (!string.IsNullOrEmpty(scriptHostAssemblyPath))
            {
                string directory = Path.GetDirectoryName(scriptHostAssemblyPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    string hostNewtonsoft = Path.Combine(directory, "Newtonsoft.Json.dll");
                    if (File.Exists(hostNewtonsoft))
                        return hostNewtonsoft;
                }
            }

            return TryGetAssemblyLocation(typeof(Newtonsoft.Json.JsonConvert).Assembly);
        }

        private static string TryGetAssemblyLocation(System.Reflection.Assembly assembly)
        {
            try
            {
                return assembly?.Location;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// Errors of the compilation; a diagnostic that belongs to the global usings file has no script line, so a line is
        /// reported only for diagnostics of the script code itself.
        /// </summary>
        private static IReadOnlyList<ScriptDiagnostic> ToDiagnostics(IEnumerable<Diagnostic> diagnostics, SyntaxTree scriptTree)
        {
            var errors = new List<ScriptDiagnostic>();

            foreach (Diagnostic diagnostic in diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error))
            {
                bool inScript = diagnostic.Location.IsInSource && ReferenceEquals(diagnostic.Location.SourceTree, scriptTree);
                int line = inScript ? diagnostic.Location.GetLineSpan().StartLinePosition.Line + 1 : 0;

                errors.Add(new ScriptDiagnostic(line, diagnostic.Id, diagnostic.GetMessage()));
            }

            return errors;
        }

        /// <summary>
        /// Locates the script host assembly: the explicit path, the file next to the extension assembly, or its own subfolder in the extension.
        /// </summary>
        private string ResolveScriptHostAssemblyPath()
        {
            if (!string.IsNullOrEmpty(_scriptHostAssemblyPath))
                return File.Exists(_scriptHostAssemblyPath) ? _scriptHostAssemblyPath : null;

            return ScriptHostLocator.Find();
        }
    }
}
