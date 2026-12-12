using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using EnvDTE;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using Microsoft.VisualStudio.Shell;
using StackFrame2 = EnvDTE90a.StackFrame2;

namespace LMLocal.Infrastructure.VisualStudio.DebuggerContext
{
    /// <summary>Reads the debugger state through the DTE automation model; every property of it can fail on its own.</summary>
    internal sealed class DteDebuggerSessionReader : IDebuggerSessionReader
    {
        /// <summary>Hard cap on a single value read from the debugger, before the prompt limit applies.</summary>
        private const int MaxRawValueLength = 500;

        private const int MaxLocals = 20;

        private readonly IVsDependencies _vsDependencies;

        public DteDebuggerSessionReader(IVsDependencies vsDependencies)
        {
            _vsDependencies = vsDependencies ?? throw new ArgumentNullException(nameof(vsDependencies));
        }

        /// <inheritdoc />
        public bool IsBreakMode()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                return _vsDependencies.GetDTE()?.Debugger?.CurrentMode == dbgDebugMode.dbgBreakMode;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("DteDebuggerSessionReader: cannot read the debugger mode", ex);
                return false;
            }
        }

        /// <inheritdoc />
        public DebugFrameLocation ReadLocation()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var location = new DebugFrameLocation();

            try
            {
                if (!(ReadCurrentFrame() is StackFrame2 frame))
                {
                    InternalLogger.Info("DteDebuggerSessionReader: the current stack frame exposes no source location.");
                    return location;
                }

                location.File = Trimmed(SafeRead(() =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    return frame.FileName;
                }));
                location.Line = SafeReadLineNumber(() =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    return frame.LineNumber;
                });
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("DteDebuggerSessionReader: cannot read the stopping frame", ex);
            }

            return location;
        }

        /// <inheritdoc />
        public DebugRuntimeFamily ReadCurrentRuntimeFamily()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                StackFrame frame = ReadCurrentFrame();
                if (frame == null)
                    return DebugRuntimeFamily.Unknown;

                string languageName = SafeRead(() =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    return frame.Language;
                });
                DebugRuntimeFamily family = DebugStopPolicy.FromFrameLanguageName(languageName);

                // The raw name is logged: the managed chain depends on it and the DTE strings are not verified for every language.
                InternalLogger.Info($"DteDebuggerSessionReader: current frame language '{languageName}' is treated as {family}.");
                return family;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("DteDebuggerSessionReader: cannot read the language of the current frame", ex);
                return DebugRuntimeFamily.Unknown;
            }
        }

        /// <inheritdoc />
        public int ReadCurrentThreadId()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                Thread thread = _vsDependencies.GetDTE()?.Debugger?.CurrentThread;
                if (thread == null)
                    return 0;

                return SafeReadInt(() =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    return thread.ID;
                });
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("DteDebuggerSessionReader: cannot read the current thread", ex);
                return 0;
            }
        }

        /// <inheritdoc />
        public DebugStackReadResult ReadFrames(DebuggerCollectBudget budget, int maxFrames)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            Thread thread;
            try
            {
                thread = _vsDependencies.GetDTE()?.Debugger?.CurrentThread;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("DteDebuggerSessionReader: cannot read the current thread", ex);
                return DebugStackReadResult.Unavailable("the current thread cannot be read");
            }

            if (thread == null)
                return DebugStackReadResult.Unavailable("the debugger has no current thread");

            StackFrames stackFrames;
            try
            {
                stackFrames = thread.StackFrames;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("DteDebuggerSessionReader: cannot read the stack frame collection", ex);
                return DebugStackReadResult.Unavailable("the stack frame collection cannot be read");
            }

            if (stackFrames == null)
                return DebugStackReadResult.Unavailable("the debugger returned no stack frame collection");

            var frames = new List<DebugStackFrameInfo>();
            string note = null;

            try
            {
                foreach (StackFrame frame in stackFrames)
                {
                    if (frames.Count >= maxFrames)
                    {
                        note = $"the stack is limited to {maxFrames} frames";
                        break;
                    }

                    if (budget != null && !budget.TryContinue("the stack"))
                    {
                        note = "the collection budget is exhausted";
                        break;
                    }

                    if (frame == null)
                        continue;

                    frames.Add(ReadFrame(frame));
                }
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("DteDebuggerSessionReader: cannot enumerate the stack frames", ex);

                if (frames.Count == 0)
                    return DebugStackReadResult.Unavailable("the stack frames cannot be read");

                note = "the stack frames cannot be read to the end";
            }

            // Empty only when the enumeration ended by itself; a budget stop before the first frame is unavailable.
            return DebugStackReadResult.FromEnumeration(frames, note);
        }

        /// <inheritdoc />
        public IReadOnlyList<DebugLocalVariable> ReadLocals(DebugRuntimeFamily language, DebuggerCollectBudget budget)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var locals = new List<DebugLocalVariable>();

            try
            {
                Expressions expressions = _vsDependencies.GetDTE()?.Debugger?.CurrentStackFrame?.Locals;
                if (expressions == null)
                    return locals;

                foreach (Expression expression in expressions)
                {
                    if (locals.Count >= MaxLocals)
                        break;

                    if (budget != null && !budget.TryContinue("the local variables"))
                        break;

                    if (expression == null)
                        continue;

                    string name = ReadName(expression);
                    if (string.IsNullOrWhiteSpace(name))
                        continue;

                    string type = ReadType(expression);
                    string value = DebugLocalVariable.IsSensitiveName(name)
                        ? DebugLocalVariable.HiddenValue
                        : ReadValue(expression, type, language);

                    locals.Add(new DebugLocalVariable { Name = name, Type = type, Value = value });
                }
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("DteDebuggerSessionReader: cannot read the local variables", ex);
            }

            return locals;
        }

        /// <summary>Reads one frame property at a time: a missing source position or a broken module does not remove the frame.</summary>
        private static DebugStackFrameInfo ReadFrame(StackFrame frame)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var item = new DebugStackFrameInfo
            {
                FunctionName = Trimmed(SafeRead(() =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    return frame.FunctionName;
                })),
                Module = Trimmed(SafeRead(() =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    return frame.Module;
                })),
                Language = DebugStopPolicy.FromFrameLanguageName(SafeRead(() =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    return frame.Language;
                }))
            };

            if (frame is StackFrame2 frame2)
            {
                item.File = Trimmed(SafeRead(() =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    return frame2.FileName;
                }));
                item.Line = SafeReadLineNumber(() =>
                {
                    ThreadHelper.ThrowIfNotOnUIThread();
                    return frame2.LineNumber;
                });
            }

            return item;
        }

        /// <summary>The value of a local is read only for types that cannot run code: a DebuggerDisplay or ToString call would run inside the debugged process.</summary>
        private static string ReadValue(Expression expression, string type, DebugRuntimeFamily language)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (!DebugStopText.IsSimpleType(type, language))
                return null;

            string value = SafeRead(() =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                return expression.Value;
            });

            if (string.IsNullOrEmpty(value))
                return null;

            return value.Length > MaxRawValueLength ? value.Substring(0, MaxRawValueLength) : value;
        }

        private StackFrame ReadCurrentFrame()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return _vsDependencies.GetDTE()?.Debugger?.CurrentStackFrame;
        }

        private static string ReadName(Expression expression)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            return SafeRead(() =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                return expression.Name;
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

        private static string SafeRead(Func<string> read, [CallerLineNumber] int callerLine = 0)
        {
            try
            {
                return read();
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"DteDebuggerSessionReader: a debugger read failed (called at line {callerLine})", ex);
                return null;
            }
        }

        private static int SafeReadInt(Func<int> read, [CallerLineNumber] int callerLine = 0)
        {
            try
            {
                return read();
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"DteDebuggerSessionReader: a debugger read failed (called at line {callerLine})", ex);
                return 0;
            }
        }

        /// <summary>Reads a one-based line number; 0 stands for "unknown".</summary>
        private static int SafeReadLineNumber(Func<uint> read, [CallerLineNumber] int callerLine = 0)
        {
            try
            {
                uint line = read();
                return line > 0 && line <= int.MaxValue ? (int)line : 0;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"DteDebuggerSessionReader: a debugger read failed (called at line {callerLine})", ex);
                return 0;
            }
        }

        private static string Trimmed(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
    }
}
