using System;
using System.Collections.Generic;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;

namespace LMLocal.Infrastructure.VisualStudio.DebuggerContext
{
    /// <summary>Builds the context of one stop out of the adapters and never turns a failed read into a fake value.</summary>
    internal sealed class DebuggerStopCollector
    {
        private readonly IDebuggerSessionReader _sessionReader;
        private readonly IManagedExceptionReader _managedExceptionReader;
        private readonly IVsDependencies _vsDependencies;
        private readonly DebuggerBudgetFactory _budgetFactory;

        public DebuggerStopCollector(
            IDebuggerSessionReader sessionReader,
            IManagedExceptionReader managedExceptionReader,
            IVsDependencies vsDependencies,
            DebuggerBudgetFactory budgetFactory)
        {
            _sessionReader = sessionReader ?? throw new ArgumentNullException(nameof(sessionReader));
            _managedExceptionReader = managedExceptionReader ?? throw new ArgumentNullException(nameof(managedExceptionReader));
            _vsDependencies = vsDependencies ?? throw new ArgumentNullException(nameof(vsDependencies));
            _budgetFactory = budgetFactory ?? throw new ArgumentNullException(nameof(budgetFactory));
        }

        /// <summary>Reads the stop; null when Visual Studio already left Break Mode, so nothing is read and no evaluator is started.</summary>
        public DebugStopContext Collect(DebugStopInfo info, DebugExceptionEventSnapshot snapshot)
        {
            if (info == null)
                return null;

            if (!_sessionReader.IsBreakMode())
            {
                InternalLogger.Info("ExplainDebugStop: Visual Studio is no longer in Break Mode; nothing is collected.");
                return null;
            }

            DebuggerCollectBudget budget = _budgetFactory.Create();

            DebugRuntimeFamily language = _sessionReader.ReadCurrentRuntimeFamily();
            int maxFrames = language == DebugRuntimeFamily.Native && info.Kind == DebugStopKind.Exception
                ? DebugStopFrameSelector.MaxInspectedNativeFrames
                : DebugStopFrameSelector.MaxFrames;

            DebugStackReadResult stack = _sessionReader.ReadFrames(budget, maxFrames);
            IReadOnlyList<DebugStackFrameInfo> frames = SelectFrames(stack, info, language);

            var context = new DebugStopContext
            {
                Info = info,
                StackState = stack.Availability,
                StackNote = stack.Note,
                Frames = frames,
                Exceptions = ReadExceptions(info, language, budget, snapshot)
            };

            MarkDroppedFrames(context, stack);
            LogSnapshot(info, snapshot);

            context.Locals = _sessionReader.ReadLocals(language, budget);

            return context;
        }

        /// <summary>The frames to send; a native exception keeps the top frame and the frames with source inside the solution.</summary>
        private IReadOnlyList<DebugStackFrameInfo> SelectFrames(
            DebugStackReadResult stack,
            DebugStopInfo info,
            DebugRuntimeFamily language)
        {
            if (stack == null || !stack.HasFrames)
                return new List<DebugStackFrameInfo>();

            IReadOnlyList<DebugStackFrameInfo> selected =
                language == DebugRuntimeFamily.Native && info.Kind == DebugStopKind.Exception
                    ? DebugStopFrameSelector.SelectForNativeException(stack.Frames, IsInSolution)
                    : DebugStopFrameSelector.TakeTop(stack.Frames, DebugStopFrameSelector.MaxFrames);

            FillTopFrameLocation(selected, info);
            return selected;
        }

        /// <summary>Frames read but not sent make the stack incomplete for the model, even when the read itself ended normally.</summary>
        private static void MarkDroppedFrames(DebugStopContext context, DebugStackReadResult stack)
        {
            int read = stack?.Frames?.Count ?? 0;
            int sent = context.Frames?.Count ?? 0;
            if (sent == 0 || sent >= read)
                return;

            string selection = $"{sent} of the {read} inspected frames are shown";
            context.StackState = DebugStackAvailability.Partial;
            context.StackNote = string.IsNullOrWhiteSpace(stack.Note) ? selection : $"{selection}; {stack.Note}";
        }

        /// <summary>One line per collection with the engine event used for this stop; the per-event log is debug level.</summary>
        private static void LogSnapshot(DebugStopInfo info, DebugExceptionEventSnapshot snapshot)
        {
            if (info.Kind != DebugStopKind.Exception)
                return;

            if (snapshot == null)
            {
                InternalLogger.Info("ExplainDebugStop: no debug engine exception event is correlated with this stop.");
                return;
            }

            InternalLogger.Info(
                $"ExplainDebugStop: engine exception '{snapshot.Name}', code 0x{(snapshot.Code ?? 0):X8}, " +
                $"thread {snapshot.ThreadId}, attributes 0x{snapshot.Attributes:X8}.");
        }

        /// <summary>The top frame keeps the stop location when the frame object itself reports none.</summary>
        private static void FillTopFrameLocation(IReadOnlyList<DebugStackFrameInfo> frames, DebugStopInfo info)
        {
            if (frames == null || frames.Count == 0 || frames[0] == null || info == null)
                return;

            if (frames[0].File == null && info.File != null)
                frames[0].File = info.File;

            if (frames[0].Line <= 0 && info.Line > 0)
                frames[0].Line = info.Line;
        }

        /// <summary>The .NET chain is read only for a managed frame; other runtimes take the engine metadata, and a missing event leaves the exception empty.</summary>
        private IReadOnlyList<DebugExceptionInfo> ReadExceptions(
            DebugStopInfo info,
            DebugRuntimeFamily language,
            DebuggerCollectBudget budget,
            DebugExceptionEventSnapshot snapshot)
        {
            if (info.Kind != DebugStopKind.Exception)
                return new List<DebugExceptionInfo>();

            if (language == DebugRuntimeFamily.Managed)
            {
                IReadOnlyList<DebugExceptionInfo> chain = _managedExceptionReader.ReadExceptionChain(budget);
                if (chain != null && chain.Count > 0)
                    return chain;
            }

            return FromEngineMetadata(snapshot);
        }

        private static IReadOnlyList<DebugExceptionInfo> FromEngineMetadata(DebugExceptionEventSnapshot snapshot)
        {
            var result = new List<DebugExceptionInfo>();

            if (snapshot == null)
                return result;

            if (snapshot.Name == null && snapshot.Description == null && !snapshot.Code.HasValue)
                return result;

            result.Add(new DebugExceptionInfo
            {
                Type = snapshot.Name,
                Message = snapshot.Description,
                Code = snapshot.Code
            });

            return result;
        }

        private bool IsInSolution(string file)
        {
            try
            {
                string solutionDirectory = _vsDependencies.GetSolutionDirectory();
                if (string.IsNullOrEmpty(solutionDirectory) || string.IsNullOrEmpty(file))
                    return false;

                string root = solutionDirectory.Replace('/', '\\').TrimEnd('\\') + "\\";
                return file.Replace('/', '\\').StartsWith(root, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"ExplainDebugStop: cannot classify the source '{file}'", ex);
                return false;
            }
        }
    }
}
