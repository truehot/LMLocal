using System;
using System.Collections.Generic;
using System.IO;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.NodeJs;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Python;

namespace LMLocal.Infrastructure.Syntax
{
    /// <summary>
    /// Resolves the appropriate <see cref="ISyntaxChecker"/> for a given file path based on its file extension.
    /// </summary>
    public interface ISyntaxCheckerFactory
    {
        /// <summary>
        /// Returns a checker for the file, or null if no checker supports the file extension.
        /// </summary>
        ISyntaxChecker GetChecker(string filePath);
    }

    internal sealed class SyntaxCheckerFactory : ISyntaxCheckerFactory
    {
        private readonly Dictionary<string, ISyntaxChecker> _map;

        public SyntaxCheckerFactory(
            IPythonExecutableLocator pythonLocator = null,
            IToolProcessRunner processRunner = null,
            ITypeScriptToolLocator typeScriptLocator = null)
        {
            var htmlChecker = new HtmlSyntaxChecker();
            var xmlChecker = new XmlSyntaxChecker();
            var yamlChecker = new YamlSyntaxChecker();
            var pythonChecker = new PythonSyntaxChecker(pythonLocator, processRunner);
            var cppChecker = new CppSyntaxChecker();
            var typeScriptChecker = new TypeScriptSyntaxChecker(false, typeScriptLocator, processRunner);
            var tsxChecker = new TypeScriptSyntaxChecker(true, typeScriptLocator, processRunner);

            _map = new Dictionary<string, ISyntaxChecker>(StringComparer.OrdinalIgnoreCase)
            {
                [".cs"] = new CSharpSyntaxChecker(),
                [".vb"] = new VisualBasicSyntaxChecker(),
                [".html"] = htmlChecker,
                [".htm"] = htmlChecker,
                [".css"] = new CssSyntaxChecker(),
                [".xml"] = xmlChecker,
                [".csproj"] = xmlChecker,
                [".xaml"] = xmlChecker,
                [".props"] = xmlChecker,
                [".targets"] = xmlChecker,
                [".config"] = xmlChecker,
                [".vcxproj"] = xmlChecker,
                [".filters"] = xmlChecker,
                [".json"] = new JsonSyntaxChecker(),
                [".yaml"] = yamlChecker,
                [".yml"] = yamlChecker,
                [".js"] = new JsSyntaxChecker(JsParseMode.Auto),
                [".mjs"] = new JsSyntaxChecker(JsParseMode.ModuleOnly),
                [".cjs"] = new JsSyntaxChecker(JsParseMode.ScriptOnly),
                [".ts"] = typeScriptChecker,
                [".mts"] = typeScriptChecker,
                [".cts"] = typeScriptChecker,
                [".tsx"] = tsxChecker,
                [".py"] = pythonChecker,
                [".pyw"] = pythonChecker,
                [".pyi"] = pythonChecker,
                [".c"] = cppChecker,
                [".cpp"] = cppChecker,
                [".cc"] = cppChecker,
                [".cxx"] = cppChecker,
                [".c++"] = cppChecker,
                [".ixx"] = cppChecker,
                [".cppm"] = cppChecker,
                [".h"] = cppChecker,
                [".hh"] = cppChecker,
                [".hpp"] = cppChecker,
                [".hxx"] = cppChecker,
                [".h++"] = cppChecker,
                [".inl"] = cppChecker,
                [".ipp"] = cppChecker,
                [".tpp"] = cppChecker,
                [".txx"] = cppChecker
            };
        }

        public ISyntaxChecker GetChecker(string filePath)
        {
            if (string.IsNullOrEmpty(filePath))
                return null;

            string extension = Path.GetExtension(filePath);
            if (string.IsNullOrEmpty(extension))
                return null;

            return _map.TryGetValue(extension, out var checker) ? checker : null;
        }
    }
}
