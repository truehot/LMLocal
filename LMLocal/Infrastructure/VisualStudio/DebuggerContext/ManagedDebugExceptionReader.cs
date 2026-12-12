using System;
using System.Collections.Generic;
using EnvDTE;
using Debugger = EnvDTE.Debugger;
using Stopwatch = System.Diagnostics.Stopwatch;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using Microsoft.VisualStudio.Shell;

namespace LMLocal.Infrastructure.VisualStudio.DebuggerContext
{
    /// <summary>Reads the .NET chain '$exception, .Message, .InnerException' with the AggregateException fallback; managed frames only.</summary>
    internal sealed class ManagedDebugExceptionReader : IManagedExceptionReader
    {
        private const int MaxExceptionDepth = 3;
        private const int ExpressionTimeoutMs = 1000;

        /// <summary>The pseudo variable that holds the exception the debugger stopped on.</summary>
        private const string ExceptionRoot = "$exception";

        private readonly IVsDependencies _vsDependencies;

        public ManagedDebugExceptionReader(IVsDependencies vsDependencies)
        {
            _vsDependencies = vsDependencies ?? throw new ArgumentNullException(nameof(vsDependencies));
        }

        /// <inheritdoc />
        public IReadOnlyList<DebugExceptionInfo> ReadExceptionChain(DebuggerCollectBudget budget)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var chain = new List<DebugExceptionInfo>();

            try
            {
                Debugger debugger = _vsDependencies.GetDTE()?.Debugger;
                if (debugger == null)
                    return chain;

                // Set by the first timeout or by the exhausted budget: no further expression is evaluated.
                bool stopped = false;

                string path = ExceptionRoot;
                Expression current = Evaluate(debugger, path, budget, ref stopped);

                // A root that timed out is not trusted; a level whose message timed out keeps its type and ends the chain.
                while (current != null && !stopped && chain.Count < MaxExceptionDepth)
                {
                    string type = Trimmed(ReadType(current));
                    string message = Trimmed(DebugStopText.Unquote(ValueOf(Evaluate(debugger, path + ".Message", budget, ref stopped))));

                    if (type == null && message == null)
                        break;

                    chain.Add(new DebugExceptionInfo { Type = type, Message = message });

                    if (stopped)
                        break;

                    Expression inner = Evaluate(debugger, path + ".InnerException", budget, ref stopped);
                    if (!stopped && HasValue(inner))
                    {
                        path += ".InnerException";
                        current = inner;
                        continue;
                    }

                    if (!stopped && IsAggregate(type))
                    {
                        inner = Evaluate(debugger, path + ".InnerExceptions[0]", budget, ref stopped);
                        if (!stopped && HasValue(inner))
                        {
                            path += ".InnerExceptions[0]";
                            current = inner;
                            continue;
                        }
                    }

                    break;
                }
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("ManagedDebugExceptionReader: cannot read '$exception'", ex);
            }

            if (chain.Count == 0)
                InternalLogger.Info("ManagedDebugExceptionReader: '$exception' is not available; the prompt has no exception chain.");

            return chain;
        }

        private static bool IsAggregate(string type)
        {
            return type?.IndexOf("AggregateException", StringComparison.Ordinal) >= 0;
        }

        /// <summary>Evaluates one strict expression, or nothing once <paramref name="stopped"/> is set; a timeout or an exhausted budget sets it.</summary>
        private static Expression Evaluate(
            Debugger debugger,
            string expression,
            DebuggerCollectBudget budget,
            ref bool stopped)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (stopped)
                return null;

            if (!TryGetExpressionTimeout(budget, out int timeout))
            {
                stopped = true;
                return null;
            }

            try
            {
                Stopwatch stopwatch = Stopwatch.StartNew();
                Expression result = debugger.GetExpression(expression, true, timeout);

                if (stopwatch.ElapsedMilliseconds >= timeout)
                {
                    InternalLogger.Warn($"ManagedDebugExceptionReader: evaluating '{expression}' timed out; the chain is incomplete.");
                    stopped = true;
                }

                if (result == null || !IsValid(result))
                    return null;

                return result;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"ManagedDebugExceptionReader: cannot evaluate '{expression}'", ex);
                return null;
            }
        }

        /// <summary>False once the shared budget is used up, so no evaluation starts; otherwise the timeout never exceeds what is left of it.</summary>
        internal static bool TryGetExpressionTimeout(DebuggerCollectBudget budget, out int timeout)
        {
            timeout = ExpressionTimeoutMs;

            if (budget == null)
                return true;

            if (!budget.TryContinue("the exception chain"))
            {
                timeout = 0;
                return false;
            }

            long remaining = budget.RemainingMilliseconds;
            if (remaining <= 0)
            {
                timeout = 0;
                return false;
            }

            if (remaining < ExpressionTimeoutMs)
                timeout = (int)remaining;

            return true;
        }

        private static string ValueOf(Expression expression)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            return expression == null ? null : SafeRead(() =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                return expression.Value;
            });
        }

        private static string ReadType(Expression expression)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            return SafeRead(() =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                return expression.Type;
            });
        }

        private static bool IsValid(Expression expression)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                return expression.IsValidValue;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("ManagedDebugExceptionReader: cannot read 'IsValidValue'", ex);
                return false;
            }
        }

        /// <summary>True when the expression evaluated to anything but null.</summary>
        private static bool HasValue(Expression expression)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            return DebugStopText.HasValue(ValueOf(expression));
        }

        private static string SafeRead(Func<string> read)
        {
            try
            {
                return read();
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("ManagedDebugExceptionReader: a debugger read failed", ex);
                return null;
            }
        }

        private static string Trimmed(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
    }
}
