using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting
{
    /// <summary>
    /// What a script may use: an explicit list of types and members, everything else is denied, with a few members allowed
    /// on types that are otherwise closed (<c>Environment.NewLine</c>) and a few denied inside otherwise allowed types
    /// (<c>Path.GetTempPath</c>). Types and members the script declares itself are always allowed.
    /// </summary>
    internal sealed class ScriptAllowList
    {
        private static readonly SymbolDisplayFormat KeyFormat = new SymbolDisplayFormat(
            globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
            typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
            genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
            miscellaneousOptions: SymbolDisplayMiscellaneousOptions.ExpandValueTuple);

        private readonly HashSet<string> _allowedTypes;
        private readonly HashSet<string> _deniedTypes;
        private readonly HashSet<string> _allowedMembers;
        private readonly HashSet<string> _deniedMembers;
        private readonly string[] _deniedNamespaces;

        private ScriptAllowList(
            HashSet<string> allowedTypes,
            HashSet<string> deniedTypes,
            HashSet<string> allowedMembers,
            HashSet<string> deniedMembers,
            string[] deniedNamespaces)
        {
            _allowedTypes = allowedTypes;
            _deniedTypes = deniedTypes;
            _allowedMembers = allowedMembers;
            _deniedMembers = deniedMembers;
            _deniedNamespaces = deniedNamespaces;
        }

        /// <summary>The list a script is checked against: primitives, collections, LINQ, Regex, JSON and XML reading, and the script API.</summary>
        internal static ScriptAllowList CreateDefault()
        {
            var allowedTypes = new HashSet<string>(StringComparer.Ordinal)
            {
                "System.Object", "System.String", "System.Boolean", "System.Byte", "System.SByte", "System.Char",
                "System.Int16", "System.UInt16", "System.Int32", "System.UInt32", "System.Int64", "System.UInt64",
                "System.Single", "System.Double", "System.Decimal", "System.Void", "System.ValueType", "System.Enum",
                "System.Nullable<T>", "System.Array", "System.BitConverter", "System.Math", "System.Convert",
                "System.DateTime", "System.DateTimeOffset", "System.TimeSpan", "System.Guid", "System.DayOfWeek",
                "System.MidpointRounding", "System.Index", "System.Range",
                "System.ValueTuple", "System.ValueTuple<T1>", "System.ValueTuple<T1, T2>", "System.ValueTuple<T1, T2, T3>",
                "System.ValueTuple<T1, T2, T3, T4>", "System.ValueTuple<T1, T2, T3, T4, T5>",
                "System.ValueTuple<T1, T2, T3, T4, T5, T6>", "System.ValueTuple<T1, T2, T3, T4, T5, T6, T7>",
                "System.ValueTuple<T1, T2, T3, T4, T5, T6, T7, TRest>",
                "System.Tuple", "System.Tuple<T1>", "System.Tuple<T1, T2>", "System.Tuple<T1, T2, T3>", "System.Tuple<T1, T2, T3, T4>",
                "System.Random",

                "System.IDisposable", "System.IComparable", "System.IComparable<T>", "System.IEquatable<T>",
                "System.Collections.IEqualityComparer", "System.Collections.Generic.IEqualityComparer<T>",
                "System.Collections.Generic.IComparer<T>", "System.IFormattable", "System.IFormatProvider",
                "System.Action", "System.Action<T>", "System.Action<T1, T2>", "System.Action<T1, T2, T3>",
                "System.Action<T1, T2, T3, T4>",
                "System.Func<TResult>", "System.Func<T, TResult>", "System.Func<T1, T2, TResult>",
                "System.Func<T1, T2, T3, TResult>", "System.Func<T1, T2, T3, T4, TResult>",
                "System.Predicate<T>", "System.Comparison<T>", "System.Converter<TInput, TOutput>",

                "System.Exception", "System.SystemException", "System.ArgumentException", "System.ArgumentNullException",
                "System.ArgumentOutOfRangeException", "System.FormatException", "System.InvalidOperationException",
                "System.Collections.Generic.KeyNotFoundException", "System.IndexOutOfRangeException", "System.NullReferenceException",
                "System.NotImplementedException", "System.NotSupportedException", "System.OverflowException",
                "System.InvalidCastException", "System.TimeoutException", "System.OperationCanceledException",
                "System.DivideByZeroException",

                "System.StringComparison", "System.StringComparer", "System.StringSplitOptions",
                "System.Globalization.CultureInfo", "System.Globalization.NumberStyles", "System.Globalization.DateTimeStyles",
                "System.Text.StringBuilder", "System.Text.Encoding",

                "System.Text.RegularExpressions.Regex", "System.Text.RegularExpressions.Match",
                "System.Text.RegularExpressions.MatchCollection", "System.Text.RegularExpressions.Group",
                "System.Text.RegularExpressions.GroupCollection", "System.Text.RegularExpressions.Capture",
                "System.Text.RegularExpressions.CaptureCollection", "System.Text.RegularExpressions.RegexOptions",
                "System.Text.RegularExpressions.MatchEvaluator", "System.Text.RegularExpressions.RegexMatchTimeoutException",

                "System.Collections.IEnumerable", "System.Collections.IEnumerator",
                "System.Collections.Generic.IEnumerable<T>", "System.Collections.Generic.IEnumerator<T>",
                "System.Collections.Generic.ICollection<T>", "System.Collections.Generic.IList<T>",
                "System.Collections.Generic.IDictionary<TKey, TValue>", "System.Collections.Generic.ISet<T>",
                "System.Collections.Generic.IReadOnlyCollection<T>", "System.Collections.Generic.IReadOnlyList<T>",
                "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>",
                "System.Collections.Generic.KeyValuePair<TKey, TValue>", "System.Collections.Generic.Dictionary<TKey, TValue>",
                "System.Collections.Generic.HashSet<T>", "System.Collections.Generic.List<T>",
                "System.Collections.Generic.Queue<T>", "System.Collections.Generic.Stack<T>",
                "System.Collections.Generic.SortedDictionary<TKey, TValue>", "System.Collections.Generic.SortedSet<T>",
                "System.Collections.Generic.EqualityComparer<T>", "System.Collections.Generic.Comparer<T>",

                "System.Linq.Enumerable", "System.Linq.EnumerableNet6", "System.Linq.IGrouping<TKey, TElement>",
                "System.Linq.ILookup<TKey, TElement>", "System.Linq.IOrderedEnumerable<TElement>",
                "System.Linq.Lookup<TKey, TElement>",

                "System.Diagnostics.Stopwatch",
                "System.Runtime.CompilerServices.MethodImplAttribute", "System.Runtime.CompilerServices.MethodImplOptions",

                "Newtonsoft.Json.Linq.JToken", "Newtonsoft.Json.Linq.JContainer", "Newtonsoft.Json.Linq.JObject",
                "Newtonsoft.Json.Linq.JArray", "Newtonsoft.Json.Linq.JValue", "Newtonsoft.Json.Linq.JProperty",
                "Newtonsoft.Json.Linq.JTokenType", "Newtonsoft.Json.Linq.Extensions", "Newtonsoft.Json.Linq.JEnumerable<T>",
                "Newtonsoft.Json.Linq.IJEnumerable<T>", "Newtonsoft.Json.Formatting",
                "Newtonsoft.Json.JsonException", "Newtonsoft.Json.JsonReaderException", "Newtonsoft.Json.JsonSerializationException",
                "System.Xml.Linq.XDocument", "System.Xml.Linq.XElement", "System.Xml.Linq.XAttribute",
                "System.Xml.Linq.XName", "System.Xml.Linq.XNamespace", "System.Xml.Linq.XObject", "System.Xml.Linq.XNode",
                "System.Xml.Linq.XContainer", "System.Xml.Linq.XText", "System.Xml.Linq.XComment", "System.Xml.Linq.XCData",
                "System.Xml.Linq.XDeclaration", "System.Xml.Linq.Extensions", "System.Xml.Linq.LoadOptions",
                "System.Xml.Linq.SaveOptions", "System.Xml.XmlNodeType", "System.Xml.IXmlLineInfo", "System.Xml.XmlException",

                "System.IO.Path",

                "LMLocal.ScriptHost.Api.Solution", "LMLocal.ScriptHost.Api.Files", "LMLocal.ScriptHost.Api.Scratch",
                "LMLocal.ScriptHost.Api.Json", "LMLocal.ScriptHost.Api.Csv", "LMLocal.ScriptHost.Api.Bench",
                "LMLocal.ScriptHost.Api.Llm", "LMLocal.ScriptHost.Api.LlmOptions",
                "LMLocal.ScriptHost.Api.BenchResult", "LMLocal.ScriptHost.Api.FileEntry",
                "LMLocal.ScriptHost.ScriptApiException"
            };

            var deniedTypes = new HashSet<string>(StringComparer.Ordinal)
            {
                "System.Type", "System.Activator", "System.AppDomain", "System.Environment", "System.GC",
                "System.WeakReference", "System.ResolveEventArgs",
                "System.IO.File", "System.IO.FileInfo", "System.IO.Directory", "System.IO.DirectoryInfo",
                "System.IO.FileStream", "System.IO.Stream", "System.IO.MemoryStream", "System.IO.StreamReader",
                "System.IO.StreamWriter", "System.IO.FileSystemWatcher", "System.IO.DriveInfo",
                "System.Diagnostics.Process", "System.Diagnostics.ProcessStartInfo", "System.Diagnostics.Debugger",
                "System.Threading.Thread", "System.Threading.Tasks.Task", "System.Threading.Tasks.Task<TResult>",
                "System.Xml.XmlReader", "System.Xml.XmlWriter", "System.Xml.XmlDocument",
                "Newtonsoft.Json.JsonConvert", "Newtonsoft.Json.JsonSerializer", "Newtonsoft.Json.JsonSerializerSettings",
                "Microsoft.CSharp.RuntimeBinder.Binder", "Microsoft.CSharp.RuntimeBinder.CSharpArgumentInfo"
            };

            var allowedMembers = new HashSet<string>(StringComparer.Ordinal)
            {
                "System.Environment.NewLine",
                // stdin and stdout carry the broker protocol, so the console is closed except for writing.
                "System.Console.Write", "System.Console.WriteLine"
            };

            var deniedMembers = new HashSet<string>(StringComparer.Ordinal)
            {
                "System.Object.GetType", "System.Object.MemberwiseClone",
                "System.Array.CreateInstance",
                "System.IO.Path.GetTempPath", "System.IO.Path.GetTempFileName", "System.IO.Path.GetFullPath",
                "System.IO.Path.GetRandomFileName", "System.IO.Path.GetPathRoot",
                "Newtonsoft.Json.Linq.JToken.ToObject", "Newtonsoft.Json.Linq.JToken.FromObject",
                "Newtonsoft.Json.Linq.JToken.Parse", "Newtonsoft.Json.Linq.JToken.Load",
                "Newtonsoft.Json.Linq.JObject.Parse", "Newtonsoft.Json.Linq.JObject.Load",
                "Newtonsoft.Json.Linq.JArray.Parse", "Newtonsoft.Json.Linq.JArray.Load",
                "System.Xml.Linq.XDocument.Load", "System.Xml.Linq.XDocument.Save",
                "System.Xml.Linq.XElement.Load", "System.Xml.Linq.XElement.Save"
            };

            var deniedNamespaces = new[]
            {
                "System.IO", "System.Net", "System.Reflection", "System.Linq.Expressions", "System.Runtime.InteropServices",
                "System.Runtime.Serialization", "System.Runtime.CompilerServices.Unsafe", "System.Security",
                "System.Threading", "Microsoft.Win32", "System.Management", "System.Windows", "System.Diagnostics.Eventing",
                "System.Xml", "Microsoft.CSharp"
            };

            return new ScriptAllowList(allowedTypes, deniedTypes, allowedMembers, deniedMembers, deniedNamespaces);
        }

        /// <summary>
        /// The first type of <paramref name="type"/> that is not allowed, looking into arrays, tuples and generic arguments;
        /// null when all of it is allowed.
        /// </summary>
        internal ITypeSymbol FindDeniedType(ITypeSymbol type, SyntaxTree scriptTree = null)
        {
            if (type == null)
                return null;

            switch (type.TypeKind)
            {
                case TypeKind.Error:
                    return null;
                case TypeKind.Dynamic:
                case TypeKind.Pointer:
                case TypeKind.FunctionPointer:
                    return type;
                case TypeKind.Array:
                    return FindDeniedType(((IArrayTypeSymbol)type).ElementType, scriptTree);
                case TypeKind.TypeParameter:
                    return null;
            }

            if (!(type is INamedTypeSymbol named))
                return type;

            if (named.IsTupleType && named.TupleUnderlyingType != null)
                return FindDeniedType(named.TupleUnderlyingType, scriptTree);

            INamedTypeSymbol definition = named.OriginalDefinition;

            if (named.IsAnonymousType || named.IsImplicitlyDeclared || definition.Locations.Length == 0)
                return FindDeniedTypeArgument(named, scriptTree);

            if (IsDeclaredInScript(definition, scriptTree) || definition.SpecialType == SpecialType.System_Void)
                return FindDeniedTypeArgument(named, scriptTree);

            if (!IsAllowedTypeDefinition(definition))
                return named;

            return FindDeniedTypeArgument(named, scriptTree);
        }

        /// <summary>
        /// The member itself when the script may not use it, otherwise null; a member of an allowed type is allowed unless it
        /// is denied by name, and a member of a type the script declares is always allowed.
        /// </summary>
        internal ISymbol FindDeniedMember(ISymbol member, SyntaxTree scriptTree = null)
        {
            if (member == null || member is INamespaceSymbol)
                return null;

            if (member is ITypeSymbol typeSymbol)
                return FindDeniedType(typeSymbol, scriptTree);

            // Type arguments are checked even when the compiler inferred them, so an allowed generic method cannot carry a denied type.
            if (member is IMethodSymbol method)
            {
                foreach (ITypeSymbol argument in method.TypeArguments)
                {
                    if (FindDeniedType(argument, scriptTree) != null)
                        return member;
                }
            }

            ITypeSymbol containingType = member.ContainingType;
            if (containingType == null)
                return null;

            var owner = containingType as INamedTypeSymbol;

            if (owner != null && (owner.IsImplicitlyDeclared || owner.IsTupleType || owner.Locations.Length == 0))
                return null;

            if (IsDeclaredInScript(owner, scriptTree))
                return null;

            if (owner != null && FindDeniedTypeArgument(owner, scriptTree) != null)
                return member;

            string key = MemberKey(containingType, member.Name);

            if (_allowedMembers.Contains(key))
                return null;

            if (_deniedMembers.Contains(key))
                return member;

            return FindDeniedType(containingType, scriptTree) == null ? null : member;
        }

        /// <summary>
        /// Key of a type as the lists store it: the full name of the generic definition, such as
        /// <c>System.Collections.Generic.List&lt;T&gt;</c>.
        /// </summary>
        internal static string TypeKey(ITypeSymbol type)
        {
            if (type is INamedTypeSymbol named)
                return named.OriginalDefinition.ToDisplayString(KeyFormat);

            return type.ToDisplayString(KeyFormat);
        }

        /// <summary>
        /// True when the symbol is declared by the script itself: the model may define its own helpers, records and classes.
        /// </summary>
        private static bool IsDeclaredInScript(ISymbol symbol, SyntaxTree scriptTree)
        {
            if (symbol == null || scriptTree == null)
                return false;

            foreach (SyntaxReference reference in symbol.DeclaringSyntaxReferences)
            {
                if (ReferenceEquals(reference.SyntaxTree, scriptTree))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// A type declared inside the script, such as a record the script uses for its own data.
        /// </summary>
        private static bool IsDeclaredInScript(ITypeSymbol type, SyntaxTree scriptTree)
        {
            return type != null && IsDeclaredInScript((ISymbol)type.OriginalDefinition, scriptTree);
        }

        private static string MemberKey(ITypeSymbol containingType, string memberName)
        {
            return TypeKey(containingType) + "." + memberName;
        }

        private ITypeSymbol FindDeniedTypeArgument(INamedTypeSymbol named, SyntaxTree scriptTree)
        {
            if (!named.IsGenericType)
                return null;

            foreach (ITypeSymbol argument in named.TypeArguments)
            {
                ITypeSymbol denied = FindDeniedType(argument, scriptTree);
                if (denied != null)
                    return denied;
            }

            return null;
        }

        /// <summary>
        /// Allowed entries win over denied namespaces, so <c>System.IO.Path</c> stays usable while the rest of
        /// <c>System.IO</c> is closed; everything missing from the list is denied.
        /// </summary>
        private bool IsAllowedTypeDefinition(INamedTypeSymbol definition)
        {
            string key = TypeKey(definition);

            if (key != null && _allowedTypes.Contains(key))
                return true;

            if (key != null && _deniedTypes.Contains(key))
                return false;

            INamedTypeSymbol outer = definition.ContainingType;
            if (outer != null && IsAllowedTypeDefinition(outer.OriginalDefinition))
                return true;

            string ns = definition.ContainingNamespace?.ToDisplayString();

            if (!string.IsNullOrEmpty(ns))
            {
                foreach (string denied in _deniedNamespaces)
                {
                    if (string.Equals(ns, denied, StringComparison.Ordinal) ||
                        ns.StartsWith(denied + ".", StringComparison.Ordinal))
                    {
                        return false;
                    }
                }
            }

            return false;
        }
    }
}
