using System;
using System.Collections.Generic;

namespace LMLocal.Core.Common
{
    /// <summary>
    /// Source-file extensions per language, used to decide which files count as project source files.
    /// </summary>
    internal static class SourceFileExtensions
    {
        private static readonly HashSet<string> DotNet = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".cs", ".vb", ".fs", ".xaml", ".resx"
        };

        private static readonly HashSet<string> Cpp = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".cpp", ".cc", ".cxx", ".c++", ".c", ".ixx", ".cppm",
            ".h", ".hh", ".hpp", ".hxx", ".h++",
            ".inl", ".ipp", ".tpp", ".txx", ".def", ".idl"
        };

        private static readonly HashSet<string> Python = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".py", ".pyw", ".pyi"
        };

        private static readonly HashSet<string> JavaScript = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".js", ".jsx", ".mjs", ".cjs", ".ts", ".tsx"
        };

        /// <summary>
        /// Returns true when <paramref name="extension"/> (e.g. ".cs") is a source file for the given <paramref name="language"/>.
        /// </summary>
        public static bool IsSourceFile(string extension, string language)
        {
            if (string.IsNullOrEmpty(extension))
                return false;

            if (language?.IndexOf("C++", StringComparison.OrdinalIgnoreCase) >= 0)
                return Cpp.Contains(extension);

            if (language?.IndexOf("Python", StringComparison.OrdinalIgnoreCase) >= 0)
                return Python.Contains(extension);

            if (language?.IndexOf("JavaScript", StringComparison.OrdinalIgnoreCase) >= 0)
                return JavaScript.Contains(extension);

            return DotNet.Contains(extension);
        }
    }
}
