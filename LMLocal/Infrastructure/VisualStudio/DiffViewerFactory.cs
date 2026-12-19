using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using LMLocal.Core.Common;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Differencing;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;
using Microsoft.VisualStudio.Utilities;

namespace LMLocal.Infrastructure.VisualStudio
{
    /// <summary>A diff viewer embedded in a WPF host, plus the invisible editor that keeps its right buffer alive.</summary>
    internal sealed class EmbeddedDiffViewer
    {
        private IVsInvisibleEditor _invisibleEditor;

        internal EmbeddedDiffViewer(IWpfDifferenceViewer viewer, IVsInvisibleEditor invisibleEditor, string description)
        {
            Viewer = viewer;
            _invisibleEditor = invisibleEditor;
            Description = description;
        }

        public IWpfDifferenceViewer Viewer { get; }

        /// <summary>Content type and where the right buffer came from, for tooltips and logs.</summary>
        public string Description { get; }

        public void Close()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (Viewer != null && !Viewer.IsClosed)
                Viewer.Close();
            if (_invisibleEditor != null && Marshal.IsComObject(_invisibleEditor))
                Marshal.ReleaseComObject(_invisibleEditor);
            _invisibleEditor = null;
        }
    }

    /// <summary>An extra item of the viewer context menu: its header and what it does with the view it was opened in.</summary>
    internal sealed class ViewMenuCommand
    {
        internal ViewMenuCommand(string header, Func<IWpfTextView, bool> canExecute, Action<IWpfTextView> execute)
        {
            Header = header;
            CanExecute = canExecute;
            Execute = execute;
        }

        /// <summary>Text of the menu item.</summary>
        public string Header { get; }

        /// <summary>Whether the item may be clicked; null keeps it always enabled.</summary>
        public Func<IWpfTextView, bool> CanExecute { get; }

        /// <summary>What a click does; the view is the one the menu was opened in.</summary>
        public Action<IWpfTextView> Execute { get; }
    }

    /// <summary>Builds read-only VS diff viewers for embedding in the combined review window.</summary>
    internal static class DiffViewerFactory
    {
        // Internal editor option ("Summary" mode of VS diff); SummaryDiffMode is internal, Summarize = 0.
        private const string SummaryDiffOptionName = "Diff/View/SummaryDiff";
        private const string SummaryDiffModeTypeName = "Microsoft.VisualStudio.Text.Differencing.SummaryDiffMode";

        /// <summary>Left side is a copy of the original; right side is the open document, else an invisible editor buffer (Roslyn coloring), else a copy.</summary>
        public static EmbeddedDiffViewer Create(string relativePath, string originalText, Func<string> readCurrentText, string currentFullPath, bool sideBySide)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var cm = (IComponentModel)Package.GetGlobalService(typeof(SComponentModel));
            var bufferFactory = cm.GetService<ITextBufferFactoryService>();
            var extensions = cm.GetService<IFileExtensionRegistryService>();
            var contentTypes = cm.GetService<IContentTypeRegistryService>();

            var contentType = extensions.GetContentTypeForExtension(Path.GetExtension(relativePath).TrimStart('.'));
            if (contentType == null || contentType == contentTypes.UnknownContentType)
                contentType = contentTypes.GetContentType("text");

            var left = bufferFactory.CreateTextBuffer(originalText ?? string.Empty, contentType);
            IVsInvisibleEditor invisibleEditor = null;
            var right = TryGetOpenDocumentBuffer(cm, currentFullPath);
            var source = "live document";
            if (right == null && File.Exists(currentFullPath))
            {
                right = TryOpenInvisible(cm, currentFullPath, out invisibleEditor);
                source = "invisible editor";
            }
            if (right == null)
            {
                right = bufferFactory.CreateTextBuffer(readCurrentText?.Invoke() ?? string.Empty, contentType);
                source = "copy";
            }

            try
            {
                var buffer = cm.GetService<IDifferenceBufferFactoryService>().CreateDifferenceBuffer(left, right);
                var viewer = cm.GetService<IWpfDifferenceViewerFactoryService>().CreateDifferenceView(buffer, null);
                viewer.Options.SetOptionValue(DifferenceViewerOptions.ViewModeId, sideBySide ? DifferenceViewMode.SideBySide : DifferenceViewMode.Inline);
                viewer.Options.SetOptionValue(DifferenceViewerOptions.ScrollToFirstDiffId, false);
                return new EmbeddedDiffViewer(viewer, invisibleEditor, $"content type: {contentType.TypeName}; right buffer: {source}");
            }
            catch
            {
                new EmbeddedDiffViewer(null, invisibleEditor, null).Close();
                throw;
            }
        }

        /// <summary>Read-only, without own vertical scrolling or editor chrome; options are set per text view.</summary>
        public static void ConfigureViews(IWpfDifferenceViewer viewer, bool lineNumbers)
        {
            foreach (var view in new[] { viewer.InlineView, viewer.LeftView, viewer.RightView })
            {
                if (view == null || view.IsClosed)
                    continue;
                TrySet(view, DefaultTextViewOptions.ViewProhibitUserInputId, true);
                TrySet(view, DefaultTextViewHostOptions.VerticalScrollBarId, false);
                TrySet(view, DefaultTextViewHostOptions.ZoomControlId, false);
                TrySet(view, DefaultTextViewHostOptions.EnableFileHealthIndicatorOptionId, false);
                TrySet(view, DefaultTextViewHostOptions.RowColMarginOptionId, false);
                TrySet(view, DefaultTextViewHostOptions.IndentationCharacterMarginOptionId, false);
                TrySet(view, DefaultTextViewHostOptions.LineEndingMarginOptionId, false);
                TrySet(view, DefaultTextViewHostOptions.EditingStateMarginOptionId, false);
                TrySet(view, DefaultTextViewHostOptions.OutliningMarginId, false);
                TrySet(view, DefaultTextViewHostOptions.LineNumberMarginId, lineNumbers);
            }
        }

        /// <summary>True when the view holds a text selection, so Copy has something to copy.</summary>
        public static bool HasSelection(IWpfTextView view) => view != null && !view.IsClosed && !view.Selection.IsEmpty;

        /// <summary>Selected text of a view, the spans joined by new lines; null when nothing is selected.</summary>
        public static string SelectedText(IWpfTextView view)
        {
            return HasSelection(view)
                ? string.Join(Environment.NewLine, view.Selection.SelectedSpans.Select(span => span.GetText()))
                : null;
        }

        /// <summary>Copies the selected text of a view; a clipboard locked by another process is logged instead of thrown.</summary>
        public static void CopySelection(IWpfTextView view)
        {
            var text = SelectedText(view);
            if (text == null)
                return;
            try
            {
                Clipboard.SetText(text);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("DiffViewerFactory: copying the selected text failed: " + ex.Message);
            }
        }

        /// <summary>Adds the viewer context menu: Copy, a separator, then the given items; a view that already has a menu keeps it.</summary>
        public static void AttachContextMenu(IWpfTextView view, params ViewMenuCommand[] extra)
        {
            var element = view?.VisualElement;
            if (element == null || element.ContextMenu != null)
                return;

            var copy = new MenuItem { Header = "Copy", InputGestureText = "Ctrl+C" };
            var menu = new ContextMenu();
            menu.SetResourceReference(FrameworkElement.StyleProperty, VsResourceKeys.ContextMenuStyleKey);
            menu.Items.Add(copy);
            var added = new List<KeyValuePair<MenuItem, ViewMenuCommand>>();
            foreach (var command in extra ?? new ViewMenuCommand[0])
            {
                if (command == null)
                    continue;
                if (added.Count == 0)
                    menu.Items.Add(new Separator());
                var item = new MenuItem { Header = command.Header };
                item.Click += (s, e) => command.Execute?.Invoke(view);
                added.Add(new KeyValuePair<MenuItem, ViewMenuCommand>(item, command));
                menu.Items.Add(item);
            }

            menu.Opened += (s, e) =>
            {
                copy.IsEnabled = HasSelection(view);
                foreach (var pair in added)
                    pair.Key.IsEnabled = pair.Value.CanExecute == null || pair.Value.CanExecute(view);
            };
            copy.Click += (s, e) => CopySelection(view);
            element.ContextMenu = menu;
            // Opened from the preview handler, which also marks the event handled: the menu then does not depend on the text view letting the right-button event through.
            element.PreviewMouseRightButtonUp += (s, e) =>
            {
                menu.PlacementTarget = element;
                menu.IsOpen = true;
                e.Handled = true;
            };
        }

        /// <summary>Global VS option: affects every diff window, not only the embedded viewers.</summary>
        public static bool IsSummaryMode()
        {
            try
            {
                return string.Equals(GlobalOptions().GetOptionValue(SummaryDiffOptionName)?.ToString(), "Summarize", StringComparison.Ordinal);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("DiffViewerFactory: reading summary option failed: " + ex.Message);
                return false;
            }
        }

        /// <summary>Sets the global VS summary option; returns false when the internal option is not available.</summary>
        public static bool SetSummaryMode(bool summarize)
        {
            try
            {
                var modeType = typeof(DifferenceViewMode).Assembly.GetType(SummaryDiffModeTypeName, true);
                GlobalOptions().SetOptionValue(SummaryDiffOptionName, Enum.Parse(modeType, summarize ? "Summarize" : "Expand"));
                return true;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("DiffViewerFactory: setting summary option failed", ex);
                return false;
            }
        }

        private static IEditorOptions GlobalOptions()
        {
            var cm = (IComponentModel)Package.GetGlobalService(typeof(SComponentModel));
            return cm.GetService<IEditorOptionsFactoryService>().GlobalOptions;
        }

        private static void TrySet(IWpfTextView view, EditorOptionKey<bool> key, bool value)
        {
            try { view.Options.SetOptionValue(key, value); }
            catch (Exception ex) { InternalLogger.Warn($"DiffViewerFactory: option {key.Name} rejected: {ex.Message}"); }
        }

        private static ITextBuffer TryGetOpenDocumentBuffer(IComponentModel cm, string fullPath)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (string.IsNullOrEmpty(fullPath))
                return null;
            try
            {
                var docData = new RunningDocumentTable(ServiceProvider.GlobalProvider).FindDocument(fullPath);
                return docData is IVsTextBuffer vsBuffer
                    ? cm.GetService<IVsEditorAdaptersFactoryService>().GetDocumentBuffer(vsBuffer)
                    : null;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"DiffViewerFactory: open document lookup failed for '{fullPath}': {ex.Message}");
                return null;
            }
        }

        // An invisible editor puts the document into the RDT without a window.
        private static ITextBuffer TryOpenInvisible(IComponentModel cm, string fullPath, out IVsInvisibleEditor editor)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            editor = null;
            IntPtr docData = IntPtr.Zero;
            try
            {
                IVsProject project = null;
                var openDoc = (IVsUIShellOpenDocument)Package.GetGlobalService(typeof(SVsUIShellOpenDocument));
                if (openDoc != null
                    && ErrorHandler.Succeeded(openDoc.IsDocumentInAProject(fullPath, out var hierarchy, out _, out _, out int inProject))
                    && inProject != 0)
                {
                    project = hierarchy as IVsProject;
                }

                var manager = (IVsInvisibleEditorManager)Package.GetGlobalService(typeof(SVsInvisibleEditorManager));
                ErrorHandler.ThrowOnFailure(manager.RegisterInvisibleEditor(
                    fullPath, project, (uint)_EDITORREGFLAGS.RIEF_ENABLECACHING, null, out editor));

                var iid = typeof(IVsTextLines).GUID;
                ErrorHandler.ThrowOnFailure(editor.GetDocData(0, ref iid, out docData));
                return Marshal.GetObjectForIUnknown(docData) is IVsTextLines lines
                    ? cm.GetService<IVsEditorAdaptersFactoryService>().GetDocumentBuffer(lines)
                    : null;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"DiffViewerFactory: invisible editor failed for '{fullPath}': {ex.Message}");
                if (editor != null && Marshal.IsComObject(editor))
                    Marshal.ReleaseComObject(editor);
                editor = null;
                return null;
            }
            finally
            {
                if (docData != IntPtr.Zero)
                    Marshal.Release(docData);
            }
        }
    }
}
