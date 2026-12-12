using System;
using System.Text;
using LMLocal.Core.Models;

namespace LMLocal.Core.Common
{
    /// <summary>Pure rules about the text of a debugger stop: which values may be read, how a printed value is cleaned up and how a message is flattened.</summary>
    internal static class DebugStopText
    {
        /// <summary>True for the managed types whose value can be read without running any code of the debugged process.</summary>
        public static bool IsSimpleType(string type)
        {
            return IsSimpleType(type, DebugRuntimeFamily.Managed);
        }

        /// <summary>True when a value of this type may be read in the language of the frame; anything else could run code or invent a value.</summary>
        public static bool IsSimpleType(string type, DebugRuntimeFamily language)
        {
            string name = Trimmed(type);
            if (name == null)
                return false;

            switch (language)
            {
                case DebugRuntimeFamily.Managed:
                    return IsManagedSimpleType(name);
                case DebugRuntimeFamily.Python:
                    return IsPythonSimpleType(name);
                case DebugRuntimeFamily.Native:
                    return IsNativeSimpleType(name);
                default:
                    return false;
            }
        }

        /// <summary>Drops the quotes a debugger puts around a string value; anything else is returned unchanged.</summary>
        public static string Unquote(string value)
        {
            if (value == null || value.Length < 2 || value[0] != '"' || value[value.Length - 1] != '"')
                return value;

            return value.Substring(1, value.Length - 2);
        }

        /// <summary>False for the sign that an expression evaluated to nothing.</summary>
        public static bool HasValue(string value)
        {
            return !string.IsNullOrEmpty(value)
                && !string.Equals(value, "null", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(value, "Nothing", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>One line out of a multi-line text: real line breaks and the <c>\r\n</c> escape become spaces, runs of whitespace collapse.</summary>
        public static string Flatten(string value)
        {
            if (string.IsNullOrEmpty(value))
                return value;

            var result = new StringBuilder(value.Length);
            bool pendingSpace = false;

            for (int i = 0; i < value.Length; i++)
            {
                char current = value[i];

                if (current == '\\' && IsEscapedLineBreak(value, i))
                {
                    i += 3;
                    pendingSpace = true;
                    continue;
                }

                if (char.IsWhiteSpace(current))
                {
                    pendingSpace = true;
                    continue;
                }

                if (pendingSpace && result.Length > 0)
                    result.Append(' ');

                pendingSpace = false;
                result.Append(current);
            }

            return result.ToString();
        }

        /// <summary>True for the four characters of an escaped line break: <c>\r\n</c>.</summary>
        private static bool IsEscapedLineBreak(string value, int index)
        {
            return index + 3 < value.Length
                && value[index + 1] == 'r'
                && value[index + 2] == '\\'
                && value[index + 3] == 'n';
        }

        /// <summary>The managed set; <c>int?</c> and <c>System.Nullable&lt;System.Int32&gt;</c> carry a simple value too.</summary>
        private static bool IsManagedSimpleType(string name)
        {
            name = UnwrapNullable(name);

            switch (name)
            {
                case "bool":
                case "byte":
                case "sbyte":
                case "char":
                case "short":
                case "ushort":
                case "int":
                case "uint":
                case "long":
                case "ulong":
                case "float":
                case "double":
                case "decimal":
                case "string":
                case "System.Boolean":
                case "System.Byte":
                case "System.SByte":
                case "System.Char":
                case "System.Int16":
                case "System.UInt16":
                case "System.Int32":
                case "System.UInt32":
                case "System.Int64":
                case "System.UInt64":
                case "System.Single":
                case "System.Double":
                case "System.Decimal":
                case "System.String":
                case "System.Guid":
                case "System.DateTime":
                case "System.DateTimeOffset":
                case "System.TimeSpan":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>The Python scalars the debugger prints as a literal; a container or an object is never read, printing it would run <c>repr</c>.</summary>
        private static bool IsPythonSimpleType(string name)
        {
            switch (name)
            {
                case "str":
                case "int":
                case "bool":
                case "float":
                case "NoneType":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Explicit list of native built-in numeric types, including the <c>unsigned __int64</c> the debugger prints for a <c>size_t</c>.</summary>
        private static bool IsNativeSimpleType(string name)
        {
            string normalized = NormalizeNativeType(name);

            switch (normalized)
            {
                case "bool":
                case "char":
                case "signed char":
                case "unsigned char":
                case "wchar_t":
                case "char16_t":
                case "char32_t":
                case "short":
                case "short int":
                case "signed short":
                case "signed short int":
                case "unsigned short":
                case "unsigned short int":
                case "int":
                case "signed":
                case "signed int":
                case "unsigned":
                case "unsigned int":
                case "long":
                case "long int":
                case "signed long":
                case "unsigned long":
                case "unsigned long int":
                case "long long":
                case "long long int":
                case "unsigned long long":
                case "unsigned long long int":
                case "__int8":
                case "unsigned __int8":
                case "__int16":
                case "unsigned __int16":
                case "__int32":
                case "unsigned __int32":
                case "__int64":
                case "unsigned __int64":
                case "float":
                case "double":
                case "long double":
                case "size_t":
                case "intptr_t":
                case "uintptr_t":
                case "ptrdiff_t":
                case "int8_t":
                case "uint8_t":
                case "int16_t":
                case "uint16_t":
                case "int32_t":
                case "uint32_t":
                case "int64_t":
                case "uint64_t":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Collapses whitespace and drops leading <c>const</c> and <c>volatile</c>; <c>*</c> and <c>&amp;</c> stay, so such a type never matches.</summary>
        private static string NormalizeNativeType(string name)
        {
            var result = new StringBuilder(name.Length);
            bool pendingSpace = false;

            foreach (char current in name)
            {
                if (char.IsWhiteSpace(current))
                {
                    pendingSpace = result.Length > 0;
                    continue;
                }

                if (pendingSpace)
                    result.Append(' ');

                pendingSpace = false;
                result.Append(current);
            }

            string normalized = result.ToString();
            bool stripped = true;

            while (stripped)
            {
                stripped = false;

                if (normalized.StartsWith("const ", StringComparison.Ordinal))
                {
                    normalized = normalized.Substring("const ".Length).TrimStart();
                    stripped = true;
                }
                else if (normalized.StartsWith("volatile ", StringComparison.Ordinal))
                {
                    normalized = normalized.Substring("volatile ".Length).TrimStart();
                    stripped = true;
                }
            }

            return normalized;
        }

        private static string UnwrapNullable(string name)
        {
            if (name.EndsWith("?", StringComparison.Ordinal))
                name = name.Substring(0, name.Length - 1);

            const string nullablePrefix = "System.Nullable<";

            if (name.StartsWith(nullablePrefix, StringComparison.Ordinal) && name.EndsWith(">", StringComparison.Ordinal))
                name = name.Substring(nullablePrefix.Length, name.Length - nullablePrefix.Length - 1);

            return name.Trim();
        }

        private static string Trimmed(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
    }
}
