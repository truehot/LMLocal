using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting
{
    /// <summary>
    /// One symbol a script may not use, with the line of the script it appears on.
    /// </summary>
    internal sealed class ScriptNotAllowed
    {
        public ScriptNotAllowed(int line, string symbol)
        {
            Line = line;
            Symbol = symbol;
        }

        /// <summary>Line of the script code, 1-based.</summary>
        public int Line { get; }

        /// <summary>The forbidden member or type as the model wrote it, so the code can be rewritten.</summary>
        public string Symbol { get; }
    }

    /// <summary>
    /// Checks a script against the allow list on the compilation that is about to be emitted, so the code that runs is
    /// exactly the code that was checked. The compilation resolves implicit calls (<c>foreach</c>, <c>using</c>, operators,
    /// conversions) to symbols as well, so they are covered by the same check.
    /// </summary>
    internal sealed class ScriptAllowListChecker
    {
        /// <summary>Enough entries for the model to fix the code; a script with more is rejected anyway.</summary>
        private const int MaxReported = 20;

        private static readonly SymbolDisplayFormat TypeFormat = new SymbolDisplayFormat(
            globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
            typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
            genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
            miscellaneousOptions: SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

        private readonly ScriptAllowList _allowList;

        public ScriptAllowListChecker(ScriptAllowList allowList = null)
        {
            _allowList = allowList ?? ScriptAllowList.CreateDefault();
        }

        /// <summary>Checks a successful compilation; a failed one has no code to run and an empty result.</summary>
        public IReadOnlyList<ScriptNotAllowed> Check(ScriptCompilationResult compilation)
        {
            if (compilation == null || !compilation.Success || compilation.Compilation == null || compilation.ScriptTree == null)
                return new ScriptNotAllowed[0];

            return Check(compilation.Compilation, compilation.ScriptTree);
        }

        internal IReadOnlyList<ScriptNotAllowed> Check(CSharpCompilation compilation, SyntaxTree scriptTree)
        {
            var collector = new Collector(MaxReported);
            var model = compilation.GetSemanticModel(scriptTree);
            SyntaxNode root = scriptTree.GetRoot();

            foreach (SyntaxToken token in root.DescendantTokens())
            {
                if (token.IsKind(SyntaxKind.ExternKeyword))
                    collector.AddToken(token, "extern");
                else if (token.IsKind(SyntaxKind.UnsafeKeyword))
                    collector.AddToken(token, "unsafe");
            }

            foreach (SyntaxNode node in root.DescendantNodesAndSelf())
            {
                if (collector.IsFull)
                    break;

                if (IsMemberAccessQualifier(node))
                    continue;

                SymbolInfo symbolInfo = model.GetSymbolInfo(node);
                ISymbol symbol = symbolInfo.Symbol;

                if (IsQualifyingTypeName(node, symbol))
                    continue;

                CheckSymbol(collector, node, symbol, scriptTree);

                if (symbolInfo.CandidateSymbols.Length > 0)
                {
                    foreach (ISymbol candidate in symbolInfo.CandidateSymbols)
                        CheckSymbol(collector, node, candidate, scriptTree);
                }

                CheckSymbol(collector, node, model.GetDeclaredSymbol(node), scriptTree);

                if (IsAllowedSymbol(symbol, scriptTree))
                    continue;

                TypeInfo typeInfo = model.GetTypeInfo(node);
                CheckType(collector, node, typeInfo.Type, scriptTree);
                CheckType(collector, node, typeInfo.ConvertedType, scriptTree);
            }

            return collector.Items;
        }

        /// <summary>
        /// True when the node is the left part of a member access (<c>File</c> in <c>File.Delete(...)</c>): the member itself
        /// is checked, so the container type is not reported separately.
        /// </summary>
        private static bool IsMemberAccessQualifier(SyntaxNode node)
        {
            var memberAccess = node.Parent as MemberAccessExpressionSyntax;
            return memberAccess != null && ReferenceEquals(memberAccess.Expression, node);
        }

        /// <summary>
        /// True for <c>Console</c> in <c>System.Console.WriteLine(...)</c>: the type name that ends a qualifier. Only a type is
        /// skipped; a property such as <c>In</c> in <c>Console.In.Peek()</c> is a member and stays checked.
        /// </summary>
        private static bool IsQualifyingTypeName(SyntaxNode node, ISymbol symbol)
        {
            var memberAccess = node.Parent as MemberAccessExpressionSyntax;
            return symbol is ITypeSymbol &&
                   memberAccess != null &&
                   ReferenceEquals(memberAccess.Name, node) &&
                   IsMemberAccessQualifier(memberAccess);
        }

        /// <summary>
        /// True for a member or a type the list allows; the type of such a node is the allowed thing itself, so
        /// <c>Environment.NewLine</c> is not reported because <c>System.Environment</c> as a whole is closed.
        /// </summary>
        private bool IsAllowedSymbol(ISymbol symbol, SyntaxTree scriptTree)
        {
            if (symbol == null || symbol is INamespaceSymbol)
                return false;

            switch (symbol.Kind)
            {
                case SymbolKind.Local:
                case SymbolKind.Parameter:
                case SymbolKind.RangeVariable:
                case SymbolKind.TypeParameter:
                case SymbolKind.Alias:
                    return false;
            }

            if (symbol.IsImplicitlyDeclared || symbol.Locations.Length == 0)
                return FindDeniedImplicit(symbol, scriptTree) == null;

            return _allowList.FindDeniedMember(symbol, scriptTree) == null;
        }

        /// <summary>
        /// A member, or a type used as a value; locals, parameters and compiler-generated symbols carry no permission of their own.
        /// </summary>
        private void CheckSymbol(Collector collector, SyntaxNode node, ISymbol symbol, SyntaxTree scriptTree)
        {
            if (symbol == null || symbol is INamespaceSymbol)
                return;

            if (symbol.IsImplicitlyDeclared || symbol.Locations.Length == 0)
            {
                ISymbol deniedType = FindDeniedImplicit(symbol, scriptTree);
                if (deniedType != null)
                    collector.Add(node, Describe(deniedType));
                return;
            }

            switch (symbol.Kind)
            {
                case SymbolKind.Local:
                case SymbolKind.Parameter:
                case SymbolKind.RangeVariable:
                case SymbolKind.TypeParameter:
                case SymbolKind.Alias:
                    return;
            }

            var method = symbol as IMethodSymbol;
            if (method != null && (method.MethodKind == MethodKind.LocalFunction || method.MethodKind == MethodKind.AnonymousFunction))
                return;

            ISymbol denied = _allowList.FindDeniedMember(symbol, scriptTree);
            if (denied != null)
                collector.Add(node, Describe(denied));
        }

        /// <summary>
        /// Type of an expression and the type it is converted to, which catches a lambda, an implicit conversion or a
        /// <c>foreach</c> over a forbidden collection.
        /// </summary>
        private void CheckType(Collector collector, SyntaxNode node, ITypeSymbol type, SyntaxTree scriptTree)
        {
            if (type == null)
                return;

            if (type.TypeKind == TypeKind.Dynamic)
            {
                collector.Add(node, "dynamic");
                return;
            }

            ITypeSymbol denied = _allowList.FindDeniedType(type, scriptTree);
            if (denied == null)
                return;

            collector.Add(node, denied.TypeKind == TypeKind.Dynamic ? "dynamic" : Describe(denied));
        }

        /// <summary>
        /// A compiler-made symbol has no permission of its own, but a compiler-made constructor (<c>new S()</c> of a struct)
        /// still creates its type, so that type is checked.
        /// </summary>
        private ISymbol FindDeniedImplicit(ISymbol symbol, SyntaxTree scriptTree)
        {
            var method = symbol as IMethodSymbol;
            if (method == null || method.MethodKind != MethodKind.Constructor || method.ContainingType == null)
                return null;

            return _allowList.FindDeniedType(method.ContainingType, scriptTree);
        }

        /// <summary>
        /// Renders a symbol the way the plan reports it: <c>System.IO.File.Delete(string)</c>.
        /// </summary>
        private static string Describe(ISymbol symbol)
        {
            var method = symbol as IMethodSymbol;
            if (method != null)
            {
                string name = method.MethodKind == MethodKind.Constructor && method.ContainingType != null
                    ? method.ContainingType.Name
                    : method.Name;

                string owner = method.ContainingType != null
                    ? method.ContainingType.ToDisplayString(TypeFormat) + "."
                    : string.Empty;

                var parameters = new List<string>(method.Parameters.Length);
                foreach (IParameterSymbol parameter in method.Parameters)
                    parameters.Add(parameter.Type.ToDisplayString(TypeFormat));

                return owner + name + "(" + string.Join(", ", parameters) + ")";
            }

            var named = symbol as INamedTypeSymbol;
            if (named != null)
                return named.ToDisplayString(TypeFormat);

            if (symbol.ContainingType != null)
                return symbol.ContainingType.ToDisplayString(TypeFormat) + "." + symbol.Name;

            return symbol.Name;
        }

        /// <summary>
        /// Collected violations with duplicate suppression, so one forbidden symbol on one line is reported once.
        /// </summary>
        private sealed class Collector
        {
            private readonly int _max;
            private readonly List<ScriptNotAllowed> _items = new List<ScriptNotAllowed>();
            private readonly HashSet<string> _seen = new HashSet<string>(StringComparer.Ordinal);

            internal Collector(int max)
            {
                _max = max;
            }

            internal bool IsFull => _items.Count >= _max;

            internal IReadOnlyList<ScriptNotAllowed> Items => RemoveOwnersOfReportedMembers(_items);

            internal void Add(SyntaxNode node, string symbol)
            {
                Add(node.GetLocation(), symbol);
            }

            internal void AddToken(SyntaxToken token, string symbol)
            {
                Add(token.GetLocation(), symbol);
            }

            /// <summary>
            /// A denied type is not reported when the same line already reports one of its members: <c>File.Delete</c> alone is
            /// the actionable message, not <c>File</c> together with <c>File.Delete</c>.
            /// </summary>
            private static IReadOnlyList<ScriptNotAllowed> RemoveOwnersOfReportedMembers(List<ScriptNotAllowed> items)
            {
                var result = new List<ScriptNotAllowed>(items.Count);

                foreach (ScriptNotAllowed item in items)
                {
                    bool isOwner = false;

                    foreach (ScriptNotAllowed other in items)
                    {
                        if (other.Line == item.Line &&
                            other.Symbol.Length > item.Symbol.Length &&
                            other.Symbol.StartsWith(item.Symbol + ".", StringComparison.Ordinal))
                        {
                            isOwner = true;
                            break;
                        }
                    }

                    if (!isOwner)
                        result.Add(item);
                }

                return result;
            }

            private void Add(Location location, string symbol)
            {
                if (IsFull || location == null || !location.IsInSource || string.IsNullOrEmpty(symbol))
                    return;

                int line = location.GetLineSpan().StartLinePosition.Line + 1;
                string key = line.ToString(CultureInfo.InvariantCulture) + "|" + symbol;

                if (!_seen.Add(key))
                    return;

                _items.Add(new ScriptNotAllowed(line, symbol));
            }
        }
    }
}
