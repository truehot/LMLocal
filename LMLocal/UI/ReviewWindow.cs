using System;
using System.Collections.Generic;
using System.ComponentModel.Design;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using LMLocal.Application.Changes;
using LMLocal.Application.ChatSession;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.DependencyInjection;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Snapshot;
using LMLocal.Infrastructure.VisualStudio;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Differencing;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Threading;

namespace LMLocal
{
    /// <summary>Combined review: every pending change stacked in one VS tab of native diff viewers.</summary>
    [Guid("6f1d4b8e-3c2a-4e7b-9a51-2d8c7e0f4b13")]
    public sealed class ReviewWindow : ToolWindowPane
    {
        private readonly ReviewWindowControl _control;

        public ReviewWindow() : base(null)
        {
            Caption = "LM Local Review";
            _control = new ReviewWindowControl(CloseAfterOwnAction);
            Content = _control;
        }

        /// <summary>Closes the pane after the review window itself removed the last file; the frame close runs the usual shutdown.</summary>
        private void CloseAfterOwnAction()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(Frame is IVsWindowFrame frame))
                return;
            var result = frame.CloseFrame((uint)__FRAMECLOSE.FRAMECLOSE_NoSave);
            if (ErrorHandler.Failed(result))
                InternalLogger.Warn($"ReviewWindow: closing the window failed with 0x{result:X8}");
        }

        /// <summary>Registers Edit.Copy; the pane forwards IOleCommandTarget to its command service, which is how Ctrl+C reaches the window.</summary>
        protected override void Initialize()
        {
            base.Initialize();
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!(GetService(typeof(IMenuCommandService)) is OleMenuCommandService commands))
                return;
            var id = new CommandID(VSConstants.GUID_VSStandardCommandSet97, (int)VSConstants.VSStd97CmdID.Copy);
            var copy = new OleMenuCommand(OnCopy, id);
            copy.BeforeQueryStatus += (s, e) => copy.Enabled = _control.HasSelection();
            commands.AddCommand(copy);
        }

        private void OnCopy(object sender, EventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _control.CopySelection();
        }

        /// <summary>Applies the review mode and rebuilds from the pending changes (one file when <paramref name="relativePath"/> is set).</summary>
        public void Open(bool changesOnly, string relativePath)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _control.Open(changesOnly, relativePath);
        }

        protected override void OnClose()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            _control.Shutdown();
            base.OnClose();
        }

        // VS shutdown may dispose the pane without OnClose; Shutdown is idempotent.
        protected override void Dispose(bool disposing)
        {
            // Dispose must not throw, so the UI-thread check is a condition, not ThrowIfNotOnUIThread.
#pragma warning disable VSTHRD010
            if (disposing && ThreadHelper.CheckAccess())
                _control.Shutdown();
#pragma warning restore VSTHRD010
            base.Dispose(disposing);
        }
    }

    /// <summary>Decides when an empty review closes itself: only after the window's own Accept/Discard, never after changes made elsewhere; kept out of the control so it is testable without WPF.</summary>
    internal static class ReviewWindowClosePolicy
    {
        /// <summary>True when the review window removed the last file itself, so its empty state ends the review.</summary>
        internal static bool ShouldClose(bool ownAction, int fileCount) => ownAction && fileCount == 0;
    }

    // Texts are not kept: they are read for the counts, then again by the viewer when it is created.
    internal sealed class ReviewFileInput
    {
        public SnapshotFileChange Change;
        // Relative path with '\' separators, used for every comparison.
        public string Key;
        public string LeftPath;
        public string FullPath;
        public int Added;
        public int Removed;
        // Set for files shown without a diff (binary, too large or unreadable).
        public string Placeholder;
        // Unreadable (locked, no access): read again on the next reload even if the signature is the same.
        public bool ReadFailed;
        // Size and write time of both sides: an unchanged signature skips reading the file again.
        public string Signature;
        // Hash of both texts (or the signature): identity of the Viewed mark, so touching a file keeps it.
        public string ContentHash;
        // Height estimates (in lines) of a card whose viewer is not created yet: full file, and changes with context.
        public int FullLines;
        public int SummaryLines;

        /// <summary>True when a reload may keep this input instead of reading the files again; a copy of the repository can have the same relative paths, sizes and times.</summary>
        internal bool IsUpToDate(SnapshotFileChange change, string leftPath, string rightPath, string signature) =>
            !ReadFailed
            && string.Equals(Signature, signature, StringComparison.Ordinal)
            && string.Equals(Change.Status, change.Status, StringComparison.Ordinal)
            && string.Equals(LeftPath, leftPath, StringComparison.OrdinalIgnoreCase)
            && string.Equals(FullPath, rightPath, StringComparison.OrdinalIgnoreCase);

        /// <summary>True when the card of one input can show the other: its viewer and buttons stay bound to the file they were created with.</summary>
        internal static bool CanShareCard(ReviewFileInput a, ReviewFileInput b) =>
            ReferenceEquals(a, b)
            || (string.Equals(a.Key, b.Key, StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.FullPath, b.FullPath, StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.Change.Status, b.Change.Status, StringComparison.Ordinal)
                && string.Equals(a.Placeholder, b.Placeholder, StringComparison.Ordinal)
                && string.Equals(a.ContentHash, b.ContentHash, StringComparison.Ordinal));
    }

    internal sealed class ReviewWindowControl : DockPanel
    {
        // Viewers are created within this many viewport heights around the viewport and released beyond ReleaseRange.
        private const double RealizeRange = 1.0;
        private const double ReleaseRange = 3.0;
        private const int MaxRealizePerPass = 3;
        // Cards built at once; "Show all" lifts it. Thousands of cards (a formatter over the whole repo) would freeze the UI.
        private const int CardLimit = 500;

        private const long MaxFileBytes = 1024 * 1024;

        private sealed class Section
        {
            public ReviewFileInput Input;
            public EmbeddedDiffViewer Diff;
            // Keeps the card height while the viewer is not created or released, so scrolling does not jump.
            public Border Host;
            public bool Failed;
            // The original is being read in the background; the viewer is created when it arrives.
            public bool Realizing;
            public bool KeepTopPending;
            public int KeepTopAt;
            public FrameworkElement Card;
            public FrameworkElement Body;
            public ToggleButton Expander;
            public CheckBox Viewed;
            public ListBoxItem ListItem;
        }

        private bool _subscribed;
        private int _reloadQueued;
        private int _reloadGeneration;
        // Reload generation at the last successful Accept/Discard in this window: a rebuild started after it closes the window when nothing is left.
        private int _closeWhenEmptyAfter;
        // Diff view holding the keyboard focus, null when the focus is elsewhere; Edit.Copy acts only on it.
        private IWpfTextView _focusedView;
        private ISnapshotManager _snapshotSource;
        // Inputs by Key; replaced on the UI thread (merged in single-file review), read by the background reload.
        private Dictionary<string, ReviewFileInput> _inputCache = new Dictionary<string, ReviewFileInput>(StringComparer.OrdinalIgnoreCase);
        // Own factory instead of ThreadHelper.JoinableTaskFactory for fire-and-forget work (VSSDK007).
        private readonly JoinableTaskFactory _jtf = ThreadHelper.JoinableTaskContext.Factory;
        // Called when this window removed the last file; the pane closes itself, a rebuild must not shut down from inside itself.
        private readonly Action _closeWindow;
        // VS summary option before the window changed it; restored on close because the option is global.
        private bool? _summaryBeforeOpen;
        // Single-file review: only this change is shown and the files panel is hidden; null shows every pending change.
        private string _onlyPath;
        private readonly List<Section> _sections = new List<Section>();
        private readonly HashSet<string> _viewed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly StackPanel _files = new StackPanel { Margin = new Thickness(8) };
        private readonly ScrollViewer _scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        private readonly ListBox _list = new ListBox { BorderThickness = new Thickness(0) };
        private readonly ColumnDefinition _listColumn = new ColumnDefinition { Width = new GridLength(260) };
        private readonly ColumnDefinition _splitterColumn = new ColumnDefinition { Width = GridLength.Auto };
        private readonly GridSplitter _splitter = new GridSplitter { Width = 4, HorizontalAlignment = HorizontalAlignment.Stretch };
        private readonly TextBlock _status = Text("", gray: true);
        // Accept all / Discard all: hidden in single-file review, where they would act on files that are not shown.
        private readonly StackPanel _bulkActions = new StackPanel { Orientation = Orientation.Horizontal };
        private readonly CheckBox _sideBySide = Check("Side-by-side");
        private readonly CheckBox _changesOnly = Check("Changes only");
        private readonly CheckBox _showList = Check("Files panel", isChecked: true);
        private readonly CheckBox _lineNumbers = Check("Line numbers", isChecked: true);
        // Copy of the header of the file under the viewport top, so its actions stay reachable while reading it.
        private readonly ContentControl _sticky = new ContentControl { VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
        // Horizontal scrollbar of the card crossing the viewport bottom: its own bar is below the visible area.
        private readonly ScrollBar _hScroll = new ScrollBar { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
        private Section _hScrollSection;
        private double? _pendingOffset;
        private bool _syncingList;
        private int _pendingSince;
        private Section _stickySection;
        // After Accept/Discard the next file is put where the handled one was, instead of restoring the raw offset.
        private string _anchorPath;
        private double _anchorY;
        private bool _realizePending;
        private bool _showAll;
        private readonly Button _showAllButton = Btn("Show all", "Build cards for every changed file; can be slow for thousands of files");
        // Files in the last reload, including those beyond CardLimit: Accept all / Discard all act on all of them.
        private int _totalFiles;
        // Editor line height, taken from the first created view; used for estimates.
        private double _lineHeight = 16;

        public ReviewWindowControl(Action closeWindow)
        {
            _closeWindow = closeWindow ?? throw new ArgumentNullException(nameof(closeWindow));
            SetResourceReference(BackgroundProperty, VsBrushes.ToolWindowBackgroundKey);
            SetResourceReference(TextElement.ForegroundProperty, VsBrushes.ToolWindowTextKey);

            var reload = Btn("Reload", "Rebuild from the current pending changes");
            reload.Click += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                _inputCache = new Dictionary<string, ReviewFileInput>(StringComparer.OrdinalIgnoreCase);
                Reload(fullRebuild: true);
            };
            _status.TextTrimming = TextTrimming.CharacterEllipsis;
            _status.MaxWidth = 420;
            _status.ToolTipOpening += (s, e) => _status.ToolTip = string.IsNullOrEmpty(_status.Text) ? null : _status.Text;
            _status.ToolTip = "";
            _sideBySide.Click += (s, e) =>
            {
                var mode = _sideBySide.IsChecked == true ? DifferenceViewMode.SideBySide : DifferenceViewMode.Inline;
                foreach (var section in _sections.Where(x => x.Diff?.Viewer != null && !x.Diff.Viewer.IsClosed))
                    section.Diff.Viewer.Options.SetOptionValue(DifferenceViewerOptions.ViewModeId, mode);
            };
            _changesOnly.ToolTip = "Collapse unchanged lines. This VS option applies to every diff window while this window is open.";
            _changesOnly.Click += (s, e) =>
            {
                if (_summaryBeforeOpen == null)
                    _summaryBeforeOpen = DiffViewerFactory.IsSummaryMode();
                SetSummary(_changesOnly.IsChecked == true);
                ReestimateUnrealized();
            };
            _showList.Click += (s, e) => UpdateListVisibility();
            _lineNumbers.Click += (s, e) =>
            {
                foreach (var section in _sections.Where(x => x.Diff?.Viewer != null && !x.Diff.Viewer.IsClosed))
                    DiffViewerFactory.ConfigureViews(section.Diff.Viewer, _lineNumbers.IsChecked == true);
            };

            var discardAll = Btn("Discard all", "Revert all changed files");
            discardAll.Click += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (Confirm("Revert all changed files to their state before the changes?" + HiddenFilesNote()))
                    RunSnapshotAction("Discard all", m => m.RollbackAllAsync(), _bulkActions);
            };
            var acceptAll = Btn("Accept all", "Keep the changes in all files");
            acceptAll.Click += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (HiddenFiles() == 0 || Confirm("Keep the changes in all files?" + HiddenFilesNote()))
                    RunSnapshotAction("Accept all", m => m.CommitAllAsync(), _bulkActions);
            };
            _showAllButton.Visibility = Visibility.Collapsed;
            _showAllButton.Click += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                _showAll = !_showAll;
                Reload();
            };

            var toolbarLeft = new StackPanel { Orientation = Orientation.Horizontal };
            toolbarLeft.Children.Add(reload);
            toolbarLeft.Children.Add(_changesOnly);
            toolbarLeft.Children.Add(_sideBySide);
            toolbarLeft.Children.Add(_showList);
            toolbarLeft.Children.Add(_lineNumbers);
            toolbarLeft.Children.Add(_status);
            toolbarLeft.Children.Add(_showAllButton);
            var toolbarRight = _bulkActions;
            toolbarRight.Children.Add(discardAll);
            toolbarRight.Children.Add(acceptAll);
            var toolbar = new DockPanel { Margin = new Thickness(8, 6, 8, 6), LastChildFill = false };
            DockPanel.SetDock(toolbarLeft, Dock.Left);
            DockPanel.SetDock(toolbarRight, Dock.Right);
            toolbar.Children.Add(toolbarRight);
            toolbar.Children.Add(toolbarLeft);
            var toolbarHost = new Border { Child = toolbar, BorderThickness = new Thickness(0, 0, 0, 1) };
            toolbarHost.SetResourceReference(Border.BorderBrushProperty, VsBrushes.ToolWindowBorderKey);
            SetDock(toolbarHost, Dock.Top);
            Children.Add(toolbarHost);

            _list.SetResourceReference(StyleProperty, VsResourceKeys.ThemedDialogListBoxStyleKey);
            _list.SelectionChanged += (s, e) =>
            {
                // Card top at the viewport top; BringIntoView scrolls minimally and leaves a card below at the bottom edge.
                if (!_syncingList && (_list.SelectedItem as ListBoxItem)?.Tag is Section section)
                    ScrollToCard(section, alignTop: true);
            };
            _scroll.SetResourceReference(StyleProperty, VsResourceKeys.ScrollViewerStyleKey);
            _scroll.Content = _files;
            _scroll.ScrollChanged += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (_pendingOffset is double p && (Math.Abs(p - _scroll.VerticalOffset) < 1 || p > _scroll.ScrollableHeight))
                    _pendingOffset = null;
                UpdateSticky();
                UpdateListSelection();
                UpdateHScroll();
                ScheduleRealize();
            };
            _sticky.PreviewMouseWheel += (s, e) =>
            {
                ScrollBy(-e.Delta);
                e.Handled = true;
            };
            _splitter.SetResourceReference(BackgroundProperty, VsBrushes.ToolWindowBorderKey);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(_listColumn);
            grid.ColumnDefinitions.Add(_splitterColumn);
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(_list, 0);
            Grid.SetColumn(_splitter, 1);
            Grid.SetColumn(_scroll, 2);
            grid.Children.Add(_list);
            grid.Children.Add(_splitter);
            grid.Children.Add(_scroll);
            Grid.SetColumn(_sticky, 2);
            grid.Children.Add(_sticky);
            _hScroll.SetResourceReference(StyleProperty, VsResourceKeys.ScrollBarStyleKey);
            _hScroll.Scroll += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                if (_hScrollSection?.Diff == null || _hScrollSection.Diff.Viewer.IsClosed)
                    return;
                foreach (var view in Views(_hScrollSection.Diff.Viewer))
                {
                    if (!view.IsClosed)
                        view.ViewportLeft = e.NewValue;
                }
            };
            _hScroll.PreviewMouseWheel += (s, e) =>
            {
                ScrollBy(-e.Delta);
                e.Handled = true;
            };
            Grid.SetColumn(_hScroll, 2);
            grid.Children.Add(_hScroll);
            Children.Add(grid);

            Loaded += (s, e) =>
            {
                if (_subscribed)
                    return;
                _changesOnly.IsChecked = DiffViewerFactory.IsSummaryMode();
                Reload();
            };
        }

        public void Open(bool changesOnly, string relativePath)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_summaryBeforeOpen == null)
                _summaryBeforeOpen = DiffViewerFactory.IsSummaryMode();
            SetSummary(changesOnly);
            var onlyPath = string.IsNullOrWhiteSpace(relativePath) ? null : NormalizePath(relativePath);
            if (!string.Equals(_onlyPath, onlyPath, StringComparison.OrdinalIgnoreCase))
            {
                _pendingOffset = null;
                _scroll.ScrollToVerticalOffset(0);
            }
            _onlyPath = onlyPath;
            Reload();
        }

        public void Shutdown()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            Unsubscribe();
            CloseViewers();
            _showAll = false;
            // A flag left by an Accept/Discard whose rebuild never came (the window was closed first) must not close the next review.
            _closeWhenEmptyAfter = 0;
            if (_summaryBeforeOpen.HasValue)
                DiffViewerFactory.SetSummaryMode(_summaryBeforeOpen.Value);
            _summaryBeforeOpen = null;
        }

        /// <summary>True when the focused diff view has selected text, which enables Edit.Copy.</summary>
        public bool HasSelection()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return DiffViewerFactory.HasSelection(_focusedView);
        }

        /// <summary>Copies the selected text of the focused diff view.</summary>
        public void CopySelection()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            DiffViewerFactory.CopySelection(_focusedView);
        }

        // Offered only while the chat is idle; a card whose viewer was released has no file to send.
        private static bool CanSendToChat(Section section)
        {
            if (section.Diff == null || section.Diff.Viewer.IsClosed)
                return false;
            try
            {
                return !ServiceConfiguration.GetService<ISessionManager>().IsSessionRunning;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"ReviewWindow: the chat state is not available: {ex.Message}");
                return false;
            }
        }

        // Puts the selection, or the whole file with its unsaved edits, into the chat input; the message itself is not sent.
        private void SendToChat(Section section, IWpfTextView view)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var input = section.Input;
            var selected = DiffViewerFactory.SelectedText(view);
            var fullText = string.IsNullOrWhiteSpace(selected) ? section.Diff?.Viewer.DifferenceBuffer?.RightBuffer?.CurrentSnapshot.GetText() : null;
            var text = ReviewSendText.Build(selected, fullText, input.FullPath, input.Change.RelativePath);
            if (text == null)
            {
                InternalLogger.Warn($"ReviewWindow: nothing to send from '{input.Change.RelativePath}'");
                return;
            }

            _ = _jtf.RunAsync(async () =>
            {
                try
                {
                    await ChatInjectionService.Instance.InjectPromptAsync(text);
                }
                catch (Exception ex)
                {
                    InternalLogger.Error("ReviewWindow: sending the file to the chat failed", ex);
                }
            });
        }

        // Idempotent, so the view mode switch can call it again for views that are already tracked.
        private void TrackFocus(IWpfTextView view)
        {
            view.GotAggregateFocus -= OnViewGotFocus;
            view.GotAggregateFocus += OnViewGotFocus;
            view.LostAggregateFocus -= OnViewLostFocus;
            view.LostAggregateFocus += OnViewLostFocus;
            view.Closed -= OnViewLostFocus;
            view.Closed += OnViewLostFocus;
        }

        private void OnViewGotFocus(object sender, EventArgs e) => _focusedView = sender as IWpfTextView;

        private void OnViewLostFocus(object sender, EventArgs e)
        {
            if (ReferenceEquals(_focusedView, sender))
                _focusedView = null;
        }

        // Same ISnapshotManager calls as the Changes panel; the control stays disabled until the action ends.
        private void RunSnapshotAction(string name, Func<ISnapshotManager, Task> action, UIElement busyControl)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            busyControl.IsEnabled = false;
            _ = _jtf.RunAsync(async () =>
            {
                bool succeeded = false;
                try
                {
                    await action(ServiceConfiguration.GetService<ISnapshotManager>());
                    succeeded = true;
                }
                catch (Exception ex)
                {
                    InternalLogger.Error($"ReviewWindow: {name} failed", ex);
                    await _jtf.SwitchToMainThreadAsync();
                    _status.Text = $"{name} failed: {ex.Message}";
                }
                finally
                {
                    try
                    {
                        await _jtf.SwitchToMainThreadAsync();
                        if (succeeded)
                            _closeWhenEmptyAfter = _reloadGeneration;
                        busyControl.IsEnabled = true;
                    }
                    catch (Exception ex)
                    {
                        InternalLogger.Error($"ReviewWindow: re-enabling after {name} failed", ex);
                    }
                }
            });
        }

        private int HiddenFiles() => Math.Max(0, _totalFiles - _sections.Count);

        private string HiddenFilesNote()
        {
            int hidden = HiddenFiles();
            return hidden == 0 ? "" : $"\n\nThis also affects {hidden} files that have no card in this window (more than {CardLimit} changed files).";
        }

        private static bool Confirm(string message)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            return VsShellUtilities.ShowMessageBox(
                ServiceProvider.GlobalProvider,
                message,
                "LM Local Review",
                OLEMSGICON.OLEMSGICON_WARNING,
                OLEMSGBUTTON.OLEMSGBUTTON_OKCANCEL,
                OLEMSGDEFBUTTON.OLEMSGDEFBUTTON_SECOND) == 1;
        }

        // Runs from Loaded and click handlers: an exception here must not reach the dispatcher.
        private bool Subscribe()
        {
            if (_subscribed)
                return true;
            try
            {
                var source = ServiceConfiguration.GetService<ISnapshotManager>();
                if (source == null)
                {
                    _status.Text = "Pending changes are not available";
                    return false;
                }
                source.SnapshotChangedAsync += OnSnapshotChangedAsync;
                _snapshotSource = source;
                _subscribed = true;
                return true;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("ReviewWindow: subscribing to pending changes failed", ex);
                _status.Text = "Error: " + ex.Message;
                return false;
            }
        }

        // Unsubscribes from the instance it subscribed to: no container lookup, so it also works while the package is disposing.
        private void Unsubscribe()
        {
            if (!_subscribed)
                return;
            _snapshotSource.SnapshotChangedAsync -= OnSnapshotChangedAsync;
            _snapshotSource = null;
            _subscribed = false;
        }

        // Coalesces bursts of snapshot events (agent edits, accept/discard) into one rebuild.
        private Task OnSnapshotChangedAsync(IReadOnlyList<SnapshotFileChange> changes)
        {
            if (Interlocked.Exchange(ref _reloadQueued, 1) == 1)
                return Task.CompletedTask;
            _ = _jtf.RunAsync(async () =>
            {
                try
                {
                    await Task.Delay(300);
                    Interlocked.Exchange(ref _reloadQueued, 0);
                    await _jtf.SwitchToMainThreadAsync();
                    if (_subscribed)
                        Reload();
                }
                catch (Exception ex)
                {
                    InternalLogger.Error("ReviewWindow: queued reload failed", ex);
                }
            });
            return Task.CompletedTask;
        }

        private void Reload(bool fullRebuild = false)
        {
            if (!Subscribe())
                return;
            int generation = ++_reloadGeneration;
            var onlyKey = _onlyPath;
            var snapshots = _snapshotSource;
            var cache = _inputCache;
            int cardLimit = _showAll ? int.MaxValue : CardLimit;
            _ = _jtf.RunAsync(async () =>
            {
                try
                {
                    await TaskScheduler.Default;
                    var changes = await snapshots.GetChangedFilesWithStatusAsync() ?? Array.Empty<SnapshotFileChange>();
                    var inputs = new List<ReviewFileInput>();
                    var ordered = changes
                        .Where(c => onlyKey == null || string.Equals(NormalizePath(c.RelativePath), onlyKey, StringComparison.OrdinalIgnoreCase))
                        .OrderBy(c => IsTestFile(c.RelativePath))
                        .ToList();
                    foreach (var change in ordered.Take(cardLimit))
                    {
                        var paths = await snapshots.GetFilePathsAsync(change.RelativePath);
                        if (paths == null)
                            continue;
                        var leftPath = paths.BackupPath;
                        var rightPath = paths.CurrentPath;
                        var key = NormalizePath(change.RelativePath);
                        var signature = FileSignature(leftPath) + "|" + FileSignature(rightPath);
                        if (cache.TryGetValue(key, out var known) && known.IsUpToDate(change, leftPath, rightPath, signature))
                        {
                            inputs.Add(known);
                            continue;
                        }
                        inputs.Add(LoadInput(change, key, leftPath, rightPath, signature));
                    }

                    await _jtf.SwitchToMainThreadAsync();
                    // Window closed meanwhile (viewers would never be closed), or a newer reload started.
                    if (!_subscribed || generation != _reloadGeneration)
                        return;
                    if (fullRebuild)
                        CloseViewers();
                    var nextCache = onlyKey == null
                        ? new Dictionary<string, ReviewFileInput>(StringComparer.OrdinalIgnoreCase)
                        : new Dictionary<string, ReviewFileInput>(_inputCache, StringComparer.OrdinalIgnoreCase);
                    foreach (var input in inputs)
                        nextCache[input.Key] = input;
                    _inputCache = nextCache;
                    _totalFiles = ordered.Count;
                    Build(inputs, generation);
                }
                catch (Exception ex)
                {
                    InternalLogger.Error("ReviewWindow reload failed", ex);
                    await _jtf.SwitchToMainThreadAsync();
                    _status.Text = "Error: " + ex.Message;
                }
            });
        }

        // Reads both sides once for the counts and height estimates; the texts are dropped afterwards.
        private static ReviewFileInput LoadInput(SnapshotFileChange change, string key, string leftPath, string rightPath, string signature)
        {
            var input = new ReviewFileInput { Change = change, Key = key, LeftPath = leftPath, FullPath = rightPath, Signature = signature, ContentHash = signature, Added = -1, Removed = -1 };
            try
            {
                if (FileLength(leftPath) > MaxFileBytes || FileLength(rightPath) > MaxFileBytes)
                {
                    input.Placeholder = "Too large to show (over 1 MB). Open the file to review it.";
                    return input;
                }
                var left = ReadOrEmpty(leftPath);
                var right = ReadOrEmpty(rightPath);
                input.ContentHash = HashText(left) + "|" + HashText(right);
                if (left.IndexOf('\0') >= 0 || right.IndexOf('\0') >= 0)
                {
                    input.Placeholder = "Binary file, no text diff. Open the file to review it.";
                    return input;
                }
                var rightLines = UnifiedDiffBuilder.SplitLines(right);
                var hunks = UnifiedDiffBuilder.Compute(UnifiedDiffBuilder.SplitLines(left), rightLines);
                input.Added = UnifiedDiffBuilder.CountAdded(hunks);
                input.Removed = UnifiedDiffBuilder.CountRemoved(hunks);
                input.FullLines = rightLines.Length + input.Removed;
                input.SummaryLines = UnifiedDiffBuilder.CountRenderedLines(hunks) + hunks.Count + 1;
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                InternalLogger.Warn($"ReviewWindow: cannot read '{change.RelativePath}': {ex.Message}");
                input.Placeholder = "Cannot read the file: " + ex.Message;
                input.ReadFailed = true;
            }
            return input;
        }

        private void CloseViewers()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            foreach (var section in _sections)
                section.Diff?.Close();
            _sections.Clear();
            _files.Children.Clear();
            _list.Items.Clear();
            _stickySection = null;
            _sticky.Content = null;
            _sticky.Visibility = Visibility.Collapsed;
            _hScrollSection = null;
            _hScroll.Visibility = Visibility.Collapsed;
        }

        // Incremental: unchanged files (absolute path, status, content) keep their card and viewer; gone files are closed.
        private void Build(List<ReviewFileInput> inputs, int generation)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            bool ownAction = _closeWhenEmptyAfter != 0 && generation > _closeWhenEmptyAfter;
            if (ownAction)
                _closeWhenEmptyAfter = 0;
            var offset = _scroll.VerticalOffset;

            var old = _sections.ToDictionary(x => x.Input.Key, StringComparer.OrdinalIgnoreCase);
            var next = new List<Section>();
            foreach (var input in inputs)
            {
                if (old.TryGetValue(input.Key, out var reused) && !reused.Failed && ReviewFileInput.CanShareCard(reused.Input, input))
                {
                    old.Remove(input.Key);
                    reused.Input = input;
                    next.Add(reused);
                    continue;
                }

                var section = new Section { Input = input };
                section.ListItem = BuildListItem(section);
                if (input.Placeholder != null)
                {
                    var note = Text(input.Placeholder, gray: true);
                    note.Margin = new Thickness(12, 8, 8, 8);
                    section.Body = note;
                }
                else
                {
                    section.Body = section.Host = CreateHost(section);
                }
                section.Card = BuildCard(section);
                ApplyViewed(section);
                next.Add(section);
            }

            foreach (var gone in old.Values)
            {
                Release(gone);
                _files.Children.Remove(gone.Card);
                _list.Items.Remove(gone.ListItem);
            }
            _sections.Clear();
            _sections.AddRange(next);
            // Moves only out-of-place elements: re-parenting a kept viewer would reload its text views.
            Arrange(_files.Children, next.Select(x => (UIElement)x.Card).ToList());
            ArrangeItems(_list.Items, next.Select(x => (object)x.ListItem).ToList());
            _stickySection = null;

            int hidden = HiddenFiles();
            if (ReviewWindowClosePolicy.ShouldClose(ownAction, inputs.Count))
                RequestClose();
            else if (_onlyPath != null)
                _status.Text = inputs.Count == 0 ? "This file has no pending changes" : "";
            else if (inputs.Count == 0)
                _status.Text = "No pending changes";
            else
                _status.Text = hidden > 0 ? $"{inputs.Count} of {_totalFiles} files" : inputs.Count == 1 ? "1 file" : $"{inputs.Count} files";
            _showAllButton.Content = _showAll ? $"Show first {CardLimit}" : $"Show all ({_totalFiles})";
            _showAllButton.Visibility = hidden > 0 || (_showAll && _totalFiles > CardLimit) ? Visibility.Visible : Visibility.Collapsed;
            UpdateListVisibility();
            if (_onlyPath == null)
                _viewed.IntersectWith(_sections.Select(x => ViewedKey(x.Input)));

            var anchor = _anchorPath == null ? null : _sections.FirstOrDefault(x => string.Equals(x.Input.Key, _anchorPath, StringComparison.OrdinalIgnoreCase));
            var anchorY = _anchorY;
            _anchorPath = null;
            _anchorY = 0;
            _ = _jtf.RunAsync(async () =>
            {
                try
                {
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
                    await _jtf.SwitchToMainThreadAsync();
                    _pendingOffset = null;
                    _scroll.ScrollToVerticalOffset(offset);
                    if (anchor != null)
                    {
                        _scroll.UpdateLayout();
                        var y = YInViewport(anchor.Card);
                        if (!double.IsNaN(y))
                            ScrollBy(y - anchorY);
                    }
                    UpdateSticky();
                    UpdateRealization();
                }
                catch (Exception ex)
                {
                    InternalLogger.Error("ReviewWindow: restoring the scroll position failed", ex);
                }
            });
        }

        // Closing the pane runs the shutdown, so it is yielded out of the rebuild instead of running inside it.
        private void RequestClose()
        {
            _ = _jtf.RunAsync(async () =>
            {
                try
                {
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                    await _jtf.SwitchToMainThreadAsync();
                    _closeWindow();
                }
                catch (Exception ex)
                {
                    InternalLogger.Error("ReviewWindow: closing after the last file failed", ex);
                }
            });
        }

        private Border CreateHost(Section section)
        {
            var host = new Border { Height = EstimateHeight(section.Input) };
            host.PreviewMouseWheel += (s, e) =>
            {
                ScrollBy(-e.Delta);
                e.Handled = true;
            };
            // Focus inside the viewer would make the outer ScrollViewer jump to the viewer's top.
            host.RequestBringIntoView += (s, e) => e.Handled = true;
            return host;
        }

        private double EstimateHeight(ReviewFileInput input)
        {
            int lines = _changesOnly.IsChecked == true ? Math.Min(input.SummaryLines, input.FullLines + 1) : input.FullLines;
            return Math.Max(lines, 1) * _lineHeight + SystemParameters.HorizontalScrollBarHeight + 8;
        }

        // Summary on/off changes the height of every card; created viewers re-fit themselves, the others re-estimate.
        private void ReestimateUnrealized()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            foreach (var section in _sections.Where(x => x.Host != null && x.Diff == null && !x.Failed))
                section.Host.Height = EstimateHeight(section.Input);
            ScheduleRealize();
        }

        private void ScheduleRealize()
        {
            if (_realizePending)
                return;
            _realizePending = true;
            _ = _jtf.RunAsync(async () =>
            {
                try
                {
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Background);
                    await _jtf.SwitchToMainThreadAsync();
                    _realizePending = false;
                    UpdateRealization();
                }
                catch (Exception ex)
                {
                    _realizePending = false;
                    InternalLogger.Error("ReviewWindow: creating viewers failed", ex);
                }
            });
        }

        // Creates viewers of expanded cards near the viewport (a few per pass) and releases the far ones.
        private void UpdateRealization()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            double viewport = _scroll.ViewportHeight;
            if (!_subscribed || viewport <= 0)
                return;

            int created = 0;
            bool more = false;
            foreach (var section in _sections)
            {
                if (section.Host == null || section.Failed)
                    continue;
                bool expanded = section.Body.Visibility == Visibility.Visible;
                var top = YInViewport(section.Card);
                if (double.IsNaN(top))
                    continue;
                var bottom = top + section.Card.ActualHeight;
                bool near = expanded && bottom > -RealizeRange * viewport && top < (1 + RealizeRange) * viewport;
                bool far = !expanded || bottom < -ReleaseRange * viewport || top > (1 + ReleaseRange) * viewport;

                if (near && section.Diff == null)
                {
                    if (section.Realizing)
                        continue;
                    if (created < MaxRealizePerPass)
                    {
                        StartRealize(section);
                        created++;
                    }
                    else
                    {
                        more = true;
                    }
                }
                else if (far && section.Diff != null)
                {
                    Release(section);
                }
            }
            if (more)
                ScheduleRealize();
        }

        // The host keeps its last height after release, so the cards below do not move.
        private void Release(Section section)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (section.Diff == null)
                return;
            section.Diff.Close();
            section.Diff = null;
            if (section.Host != null)
                section.Host.Child = null;
            if (section == _hScrollSection)
                UpdateHScroll();
        }

        // The original is read on the thread pool (network drive, antivirus), the viewer is created on the UI thread.
        private void StartRealize(Section section)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            section.Realizing = true;
            var leftPath = section.Input.LeftPath;
            _ = _jtf.RunAsync(async () =>
            {
                string left = null;
                Exception readError = null;
                try
                {
                    await TaskScheduler.Default;
                    left = ReadOrEmpty(leftPath);
                }
                catch (Exception ex)
                {
                    readError = ex;
                }

                try
                {
                    await _jtf.SwitchToMainThreadAsync();
                    section.Realizing = false;
                    if (!_subscribed || section.Diff != null || !_sections.Contains(section) || section.Body.Visibility != Visibility.Visible || IsFar(section))
                        return;
                    if (readError != null)
                        FailRealize(section, readError);
                    else
                        Realize(section, left);
                }
                catch (Exception ex)
                {
                    InternalLogger.Error("ReviewWindow: creating a viewer failed", ex);
                }
            });
        }

        // Beyond ReleaseRange: the next realization pass would release a viewer created there at once.
        private bool IsFar(Section section)
        {
            double viewport = _scroll.ViewportHeight;
            var top = YInViewport(section.Card);
            if (viewport <= 0 || double.IsNaN(top))
                return true;
            var bottom = top + section.Card.ActualHeight;
            return bottom < -ReleaseRange * viewport || top > (1 + ReleaseRange) * viewport;
        }

        private void FailRealize(Section section, Exception ex)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            InternalLogger.Error($"ReviewWindow: building '{section.Input.Change.RelativePath}' failed", ex);
            section.Failed = true;
            section.Host.Height = double.NaN;
            section.Host.Child = new TextBlock
            {
                Text = $"{ex.GetType().Name}: {ex.Message}",
                Foreground = Brushes.IndianRed,
                Margin = new Thickness(8)
            };
        }

        private void Realize(Section section, string originalText)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var input = section.Input;
            var host = section.Host;
            try
            {
                section.Diff = DiffViewerFactory.Create(input.Change.RelativePath, originalText, () => ReadOrEmpty(input.FullPath), input.FullPath, _sideBySide.IsChecked == true);
            }
            catch (Exception ex)
            {
                FailRealize(section, ex);
                return;
            }

            var viewer = section.Diff.Viewer;
            DiffViewerFactory.ConfigureViews(viewer, _lineNumbers.IsChecked == true);
            host.Child = viewer.VisualElement;

            // One item per card: a click acts on the view the menu was opened in, whatever the view mode is.
            var send = new ViewMenuCommand("Send to LM Local", view => CanSendToChat(section), view => SendToChat(section, view));
            void onLayout(object s, TextViewLayoutChangedEventArgs e)
            {
                Fit(section, host);
                if (s is IWpfTextView changed && IsScrolledDown(changed))
                    ScheduleKeepTop(section);
                if (_hScrollSection == null || _hScrollSection == section)
                    UpdateHScroll();
            };
            foreach (var view in Views(viewer))
            {
                view.LayoutChanged += onLayout;
                TrackFocus(view);
                DiffViewerFactory.AttachContextMenu(view, send);
            }
            viewer.ViewModeChanged += (s, e) =>
            {
                DiffViewerFactory.ConfigureViews(viewer, _lineNumbers.IsChecked == true);
                foreach (var view in Views(viewer))
                {
                    view.LayoutChanged -= onLayout;
                    view.LayoutChanged += onLayout;
                    TrackFocus(view);
                    DiffViewerFactory.AttachContextMenu(view, send);
                }
            };
        }

        // The host shows the whole view; a click or a height change can scroll it and hide the first line under the header.
        private static bool IsScrolledDown(IWpfTextView view)
        {
            if (view.IsClosed || view.InLayout)
                return false;
            var first = view.TextViewLines?.FirstVisibleLine;
            return first != null && (first.Start.Position != 0 || first.Top < view.ViewportTop - 0.5);
        }

        private void ScheduleKeepTop(Section section)
        {
            // At most once per 300 ms so it cannot loop; unsigned ticks because TickCount wraps negative.
            if (section.KeepTopPending || unchecked((uint)(Environment.TickCount - section.KeepTopAt)) < 300)
                return;
            section.KeepTopPending = true;
            _ = _jtf.RunAsync(async () =>
            {
                try
                {
                    // Out of the LayoutChanged handler: the view must not be re-laid out from inside its own layout event.
                    await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
                    await _jtf.SwitchToMainThreadAsync();
                    section.KeepTopPending = false;
                    section.KeepTopAt = Environment.TickCount;
                    if (section.Diff == null || section.Diff.Viewer.IsClosed)
                        return;
                    foreach (var view in Views(section.Diff.Viewer))
                    {
                        if (IsScrolledDown(view))
                            view.DisplayTextLineContainingBufferPosition(new SnapshotPoint(view.TextSnapshot, 0), 0, ViewRelativePosition.Top);
                    }
                }
                catch (Exception ex)
                {
                    section.KeepTopPending = false;
                    InternalLogger.Error("ReviewWindow: keeping the first line visible failed", ex);
                }
            });
        }

        private static void Arrange(UIElementCollection children, IList<UIElement> order)
        {
            for (int i = 0; i < order.Count; i++)
            {
                if (i < children.Count && ReferenceEquals(children[i], order[i]))
                    continue;
                children.Remove(order[i]);
                children.Insert(i, order[i]);
            }
        }

        private static void ArrangeItems(ItemCollection items, IList<object> order)
        {
            for (int i = 0; i < order.Count; i++)
            {
                if (i < items.Count && ReferenceEquals(items[i], order[i]))
                    continue;
                items.Remove(order[i]);
                items.Insert(i, order[i]);
            }
        }

        private double YInViewport(FrameworkElement element)
        {
            try { return element.TransformToAncestor(_scroll).Transform(new Point(0, 0)).Y; }
            catch (InvalidOperationException) { return double.NaN; }
        }

        private void UpdateSticky()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            double stickyHeight = _sticky.ActualHeight > 0 ? _sticky.ActualHeight : 32;
            Section current = null;
            foreach (var section in _sections)
            {
                if (section.Card == null || section.Body?.Visibility != Visibility.Visible)
                    continue;
                var top = YInViewport(section.Card);
                if (double.IsNaN(top) || top >= 0)
                    continue;
                if (top + section.Card.ActualHeight > stickyHeight)
                {
                    current = section;
                    break;
                }
            }

            if (current != _stickySection)
            {
                _stickySection = current;
                _sticky.Content = current == null ? null : BuildHeader(current, sticky: true);
            }
            _sticky.Visibility = current == null ? Visibility.Collapsed : Visibility.Visible;
            _sticky.Margin = new Thickness(9, 0, 0, 0);
            _sticky.Width = Math.Max(0, _scroll.ViewportWidth - 18);
        }

        // Selects the top file on screen, collapsed ones included: the first card showing more than a header's height.
        private void UpdateListSelection()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_list.Visibility != Visibility.Visible || _scroll.ViewportHeight <= 0)
                return;
            double stickyHeight = _sticky.ActualHeight > 0 ? _sticky.ActualHeight : 32;
            Section current = null;
            foreach (var section in _sections)
            {
                var top = YInViewport(section.Card);
                if (double.IsNaN(top))
                    continue;
                if (top + section.Card.ActualHeight > stickyHeight)
                {
                    current = section;
                    break;
                }
            }
            if (current?.ListItem == null)
                return;

            // At the end of the feed a clicked card below cannot reach the top; keep it selected while it is on screen.
            if ((_list.SelectedItem as ListBoxItem)?.Tag is Section selected && selected != current
                && _scroll.VerticalOffset >= _scroll.ScrollableHeight - 1)
            {
                var selectedTop = YInViewport(selected.Card);
                if (!double.IsNaN(selectedTop) && selectedTop >= 0 && selectedTop < _scroll.ViewportHeight)
                    return;
            }

            if (_list.SelectedItem == current.ListItem)
                return;
            _syncingList = true;
            try
            {
                _list.SelectedItem = current.ListItem;
                _list.ScrollIntoView(current.ListItem);
            }
            finally
            {
                _syncingList = false;
            }
        }

        private void UpdateHScroll()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            double viewport = _scroll.ViewportHeight;
            Section current = null;
            if (viewport > 0)
            {
                foreach (var section in _sections)
                {
                    if (section.Diff == null || section.Diff.Viewer.IsClosed || section.Body?.Visibility != Visibility.Visible)
                        continue;
                    var top = YInViewport(section.Host);
                    if (double.IsNaN(top) || top >= viewport)
                        continue;
                    if (top + section.Host.ActualHeight > viewport)
                    {
                        current = section;
                        break;
                    }
                }
            }

            double max = 0, width = 0, left = 0;
            if (current != null)
            {
                foreach (var view in Views(current.Diff.Viewer))
                {
                    if (view.IsClosed)
                        continue;
                    max = Math.Max(max, view.MaxTextRightCoordinate);
                    width = Math.Max(width, view.ViewportWidth);
                    left = Math.Max(left, view.ViewportLeft);
                }
            }
            if (current == null || width <= 0 || max <= width + 1)
            {
                _hScrollSection = null;
                _hScroll.Visibility = Visibility.Collapsed;
                return;
            }

            _hScrollSection = current;
            _hScroll.Minimum = 0;
            _hScroll.Maximum = max - width;
            _hScroll.ViewportSize = width;
            _hScroll.LargeChange = width;
            _hScroll.SmallChange = _lineHeight * 2;
            _hScroll.Value = Math.Min(left, max - width);
            double x = 0;
            try { x = current.Host.TransformToAncestor(_scroll).Transform(new Point(0, 0)).X; }
            catch (InvalidOperationException) { }
            _hScroll.Margin = new Thickness(Math.Max(0, x), 0, 0, 0);
            _hScroll.Width = Math.Max(0, Math.Min(current.Host.ActualWidth, _scroll.ViewportWidth - x));
            _hScroll.Visibility = Visibility.Visible;
        }

        // ScrollToVerticalOffset applies at the next layout, so shifts made before it must add up to the pending target.
        private void ScrollBy(double delta)
        {
            bool pending = _pendingOffset.HasValue && unchecked((uint)(Environment.TickCount - _pendingSince)) < 500;
            var target = Math.Max(0, (pending ? _pendingOffset.Value : _scroll.VerticalOffset) + delta);
            _pendingOffset = target;
            _pendingSince = Environment.TickCount;
            _scroll.ScrollToVerticalOffset(target);
        }

        private void ScrollToCard(Section section, bool alignTop = false)
        {
            _scroll.UpdateLayout();
            _pendingOffset = null;
            var y = YInViewport(section.Card);
            if (!double.IsNaN(y) && (y < 0 || (alignTop && y > 0)))
                ScrollBy(y);
        }

        private void RememberAnchor(Section section)
        {
            int index = _sections.IndexOf(section);
            var next = index >= 0 && index + 1 < _sections.Count ? _sections[index + 1] : null;
            _anchorPath = next?.Input.Key;
            var y = YInViewport(section.Card);
            _anchorY = double.IsNaN(y) ? 0 : Math.Max(0, y);
        }

        private FrameworkElement BuildCard(Section section)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var headerHost = BuildHeader(section, sticky: false);
            var card = new DockPanel();
            DockPanel.SetDock(headerHost, Dock.Top);
            card.Children.Add(headerHost);
            card.Children.Add(section.Body);

            var frame = new Border { Child = card, BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 12) };
            frame.SetResourceReference(Border.BorderBrushProperty, VsBrushes.ToolWindowBorderKey);
            return frame;
        }

        // The sticky copy drives the same section state; collapsing from it scrolls back to the card top so the next file follows.
        private Border BuildHeader(Section section, bool sticky)
        {
            var input = section.Input;
            bool expanded = section.Body?.Visibility != Visibility.Collapsed;

            var expander = new ToggleButton
            {
                Content = expanded ? "▾" : "▸",
                IsChecked = expanded,
                Width = 22,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Focusable = false
            };
            expander.SetResourceReference(Control.ForegroundProperty, VsBrushes.ToolWindowTextKey);
            expander.Click += (s, e) =>
            {
                SetExpanded(section, expander.IsChecked == true);
                if (sticky)
                    ScrollToCard(section);
            };
            if (!sticky)
                section.Expander = expander;

            var name = Text(Path.GetFileName(input.Change.RelativePath));
            name.FontWeight = FontWeights.SemiBold;
            name.Cursor = System.Windows.Input.Cursors.Hand;
            name.ToolTip = "Open in editor";
            name.MouseEnter += (s, e) => name.TextDecorations = TextDecorations.Underline;
            name.MouseLeave += (s, e) => name.TextDecorations = null;
            name.MouseLeftButtonUp += (s, e) =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                OpenInEditor(input.FullPath);
            };
            var dir = Path.GetDirectoryName(input.Change.RelativePath);
            var path = Text(string.IsNullOrEmpty(dir) ? "" : dir, gray: true);
            path.Margin = new Thickness(8, 0, 0, 0);

            var viewed = Check("Viewed");
            viewed.IsChecked = _viewed.Contains(ViewedKey(input));
            viewed.Click += (s, e) =>
            {
                bool isViewed = viewed.IsChecked == true;
                if (isViewed)
                    _viewed.Add(ViewedKey(input));
                else
                    _viewed.Remove(ViewedKey(input));
                if (section.Viewed != null)
                    section.Viewed.IsChecked = isViewed;
                ApplyViewed(section);
                if (sticky)
                    ScrollToCard(section);
                ThreadHelper.ThrowIfNotOnUIThread();
                _stickySection = null;
                UpdateSticky();
            };
            if (!sticky)
                section.Viewed = viewed;

            var discard = Btn("Discard", "Revert this file to its state before the changes", KnownMonikers.Undo);
            discard.Margin = new Thickness(24, 0, 0, 0);
            discard.Click += (s, e) =>
            {
                RememberAnchor(section);
                RunSnapshotAction("Discard", m => m.RollbackFilesAsync(new[] { input.Change.RelativePath }), discard);
            };
            var accept = Btn("Accept", "Keep the changes in this file", KnownMonikers.Checkmark);
            accept.Margin = new Thickness(12, 0, 0, 0);
            accept.Click += (s, e) =>
            {
                RememberAnchor(section);
                RunSnapshotAction("Accept", m => m.CommitFilesAsync(new[] { input.Change.RelativePath }), accept);
            };

            var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(expander);
            left.Children.Add(Badge(input.Change.Status));
            left.Children.Add(new FrameworkElementSpacer(6));
            left.Children.Add(name);
            left.Children.Add(path);
            left.Children.Add(Delta(input.Added, input.Removed));

            var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            right.Children.Add(viewed);
            right.Children.Add(discard);
            right.Children.Add(accept);

            var header = new DockPanel { Margin = new Thickness(4, 4, 8, 4), LastChildFill = false };
            DockPanel.SetDock(left, Dock.Left);
            DockPanel.SetDock(right, Dock.Right);
            header.Children.Add(right);
            header.Children.Add(left);

            var headerHost = new Border { Child = header, BorderThickness = new Thickness(0, 0, 0, 1) };
            headerHost.SetResourceReference(Border.BackgroundProperty, VsBrushes.CommandBarGradientBeginKey);
            // Lets CrispImage icons pick their light/dark variant from the header background.
            headerHost.SetResourceReference(ImageThemingUtilities.ImageBackgroundColorProperty, VsColors.CommandBarGradientBeginKey);
            headerHost.SetResourceReference(Border.BorderBrushProperty, VsBrushes.ToolWindowBorderKey);
            section.ListItem.ToolTip = headerHost.ToolTip = input.Change.RelativePath;
            headerHost.ToolTipOpening += (s, e) => headerHost.ToolTip = section.Diff == null
                ? input.Change.RelativePath
                : $"{input.Change.RelativePath}\n{section.Diff.Description}; {section.Body?.Tag}";
            return headerHost;
        }

        private ListBoxItem BuildListItem(Section section)
        {
            var input = section.Input;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(Badge(input.Change.Status));
            row.Children.Add(new FrameworkElementSpacer(6));
            row.Children.Add(Text(Path.GetFileName(input.Change.RelativePath)));
            row.Children.Add(Delta(input.Added, input.Removed));
            return new ListBoxItem { Content = row, Tag = section, Padding = new Thickness(6, 3, 6, 3) };
        }

        private void ApplyViewed(Section section)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            bool viewed = section.Viewed?.IsChecked == true;
            section.ListItem.Opacity = viewed ? 0.5 : 1.0;
            SetExpanded(section, !viewed);
        }

        // A collapsed card frees its viewer at once; expanding lets the next realization pass create it again.
        private void SetExpanded(Section section, bool expanded)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (section.Expander != null)
            {
                section.Expander.IsChecked = expanded;
                section.Expander.Content = expanded ? "▾" : "▸";
            }
            if (section.Body != null)
                section.Body.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            if (expanded)
                ScheduleRealize();
            else
                Release(section);
        }

        private void UpdateListVisibility()
        {
            bool single = _onlyPath != null;
            _showList.Visibility = single ? Visibility.Collapsed : Visibility.Visible;
            _bulkActions.Visibility = single ? Visibility.Collapsed : Visibility.Visible;
            bool show = _showList.IsChecked == true && !single;
            _list.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            _splitter.Visibility = _list.Visibility;
            _listColumn.Width = show ? new GridLength(260) : new GridLength(0);
        }

        // Height = visible (non-collapsed) lines of the tallest view, so the outer ScrollViewer owns scrolling.
        private void Fit(Section section, Border host)
        {
            if (section.Diff == null || section.Diff.Viewer.IsClosed)
                return;
            int visual = 0, total = 0;
            double lineHeight = 0;
            foreach (var view in Views(section.Diff.Viewer))
            {
                if (view.IsClosed)
                    continue;
                visual = Math.Max(visual, view.VisualSnapshot.LineCount);
                total = Math.Max(total, view.TextSnapshot.LineCount);
                lineHeight = Math.Max(lineHeight, view.LineHeight);
            }
            if (lineHeight <= 0)
                return;

            _lineHeight = lineHeight;
            var height = visual * lineHeight + SystemParameters.HorizontalScrollBarHeight + 8;
            var old = host.Height;
            if (double.IsNaN(old) || Math.Abs(old - height) > 1)
            {
                // Only cards entirely above the viewport: inside the card being read, expanding hidden lines must not move the view.
                var top = YInViewport(section.Card);
                bool above = !double.IsNaN(top) && top + section.Card.ActualHeight <= 0;
                host.Height = height;
                if (above && !double.IsNaN(old))
                    ScrollBy(height - old);
            }
            host.Tag = $"visual lines: {visual} / buffer lines: {total}";
        }

        private static IEnumerable<IWpfTextView> Views(IWpfDifferenceViewer viewer)
        {
            switch (viewer.ViewMode)
            {
                case DifferenceViewMode.SideBySide:
                    if (viewer.LeftView != null) yield return viewer.LeftView;
                    if (viewer.RightView != null) yield return viewer.RightView;
                    break;
                case DifferenceViewMode.LeftViewOnly:
                    if (viewer.LeftView != null) yield return viewer.LeftView;
                    break;
                case DifferenceViewMode.RightViewOnly:
                    if (viewer.RightView != null) yield return viewer.RightView;
                    break;
                default:
                    if (viewer.InlineView != null) yield return viewer.InlineView;
                    break;
            }
        }

        private void SetSummary(bool summarize)
        {
            if (!DiffViewerFactory.SetSummaryMode(summarize))
                _status.Text = "Changes-only mode is not available in this Visual Studio version";
            _changesOnly.IsChecked = DiffViewerFactory.IsSummaryMode();
        }

        private static void OpenInEditor(string fullPath)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (!string.IsNullOrEmpty(fullPath) && File.Exists(fullPath))
                VsShellUtilities.OpenDocument(ServiceProvider.GlobalProvider, fullPath);
        }

        private static string NormalizePath(string path) => (path ?? string.Empty).Replace('/', '\\').TrimStart('\\');

        private static readonly HashSet<string> TestFolderWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "test", "tests", "testing", "unittests", "integrationtests", "spec", "specs"
        };

        // Whole words only ("Latest" is not a test): a folder word, a PascalCase name ending in Test/Tests, or a .test/.spec script.
        private static bool IsTestFile(string relativePath)
        {
            var parts = NormalizePath(relativePath).Split('\\');
            bool inTestFolder = parts.Take(parts.Length - 1)
                .SelectMany(p => p.Split(new[] { '.', '-', '_' }, StringSplitOptions.RemoveEmptyEntries))
                .Any(TestFolderWords.Contains);
            var name = Path.GetFileNameWithoutExtension(parts[parts.Length - 1]);
            return inTestFolder
                || name.EndsWith("Test", StringComparison.Ordinal)
                || name.EndsWith("Tests", StringComparison.Ordinal)
                || name.EndsWith(".test", StringComparison.OrdinalIgnoreCase)
                || name.EndsWith(".spec", StringComparison.OrdinalIgnoreCase);
        }

        private static string ViewedKey(ReviewFileInput input) => input.Key + "|" + input.ContentHash;

        // SHA-256 of the UTF-16 text; only compared within the session, so the encoding of the file does not matter.
        private static string HashText(string text)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(System.Text.Encoding.Unicode.GetBytes(text ?? string.Empty)));
        }

        private static FrameworkElement Badge(string status)
        {
            string letter;
            Color color;
            switch (status)
            {
                case "created": letter = "A"; color = Color.FromRgb(0x2E, 0x9E, 0x44); break;
                case "deleted": letter = "D"; color = Color.FromRgb(0xC9, 0x3C, 0x37); break;
                default: letter = "M"; color = Color.FromRgb(0x2F, 0x7D, 0xD1); break;
            }
            return new Border
            {
                Background = new SolidColorBrush(color),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(5, 0, 5, 0),
                VerticalAlignment = VerticalAlignment.Center,
                ToolTip = status,
                Child = new TextBlock { Text = letter, Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 11 }
            };
        }

        private static FrameworkElement Delta(int added, int removed)
        {
            var panel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            if (added < 0 || removed < 0)
                return panel; // not counted (binary or too large)
            panel.Children.Add(new TextBlock { Text = "+" + added, Foreground = new SolidColorBrush(Color.FromRgb(0x3F, 0xB9, 0x50)) });
            panel.Children.Add(new TextBlock { Text = " -" + removed, Foreground = new SolidColorBrush(Color.FromRgb(0xE5, 0x53, 0x4B)) });
            return panel;
        }

        private static TextBlock Text(string text, bool gray = false)
        {
            var block = new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center };
            block.SetResourceReference(TextBlock.ForegroundProperty, gray ? VsBrushes.GrayTextKey : VsBrushes.ToolWindowTextKey);
            if (gray)
                block.Margin = new Thickness(12, 0, 0, 0);
            return block;
        }

        private static CheckBox Check(string text, bool isChecked = false)
        {
            var box = new CheckBox { Content = text, IsChecked = isChecked, Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Focusable = false };
            box.SetResourceReference(StyleProperty, VsResourceKeys.CheckBoxStyleKey);
            return box;
        }

        private static Button Btn(string text, string tooltip, ImageMoniker? icon = null)
        {
            object content = text;
            if (icon.HasValue)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                row.Children.Add(new CrispImage { Moniker = icon.Value, Width = 14, Height = 14, Margin = new Thickness(0, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
                content = row;
            }
            // Not focusable: otherwise the first toolbar button shows the focus frame when the window opens.
            var button = new Button { Content = content, ToolTip = tooltip, Padding = new Thickness(8, 1, 8, 1), Margin = new Thickness(8, 0, 0, 0), Focusable = false };
            button.SetResourceReference(StyleProperty, VsResourceKeys.ButtonStyleKey);
            return button;
        }

        private static long FileLength(string path) =>
            !string.IsNullOrEmpty(path) && File.Exists(path) ? new FileInfo(path).Length : 0;

        private static string FileSignature(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
                return "-";
            var info = new FileInfo(path);
            return info.Length + ":" + info.LastWriteTimeUtc.Ticks;
        }

        // May throw (locked file, no access): LoadInput turns it into a placeholder, Realize into an error line.
        private static string ReadOrEmpty(string path) =>
            !string.IsNullOrEmpty(path) && File.Exists(path) ? File.ReadAllText(path) : string.Empty;

        private sealed class FrameworkElementSpacer : FrameworkElement
        {
            public FrameworkElementSpacer(double width) { Width = width; }
        }
    }
}
