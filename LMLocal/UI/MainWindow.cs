using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Infrastructure.DependencyInjection;
using LMLocal.Infrastructure.VisualStudio;
using LMLocal.Infrastructure.WebView.Initialization;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Threading;

namespace LMLocal
{
    /// <summary>
    /// This class implements the tool window exposed by this package and hosts a user control.
    /// </summary>
    [Guid("ae3b51e3-5a57-49b6-baf2-ed10eda982cc")]
    public class MainWindow : ToolWindowPane
    {
        private readonly MainWindowControl _control;
        private readonly VsShortcutForwarder _shortcutForwarder = new VsShortcutForwarder();
        private bool _isChordPending;

        public static readonly Guid ImagesGuid = new Guid("2c0b0238-d41a-467b-ac92-d8e0f7af00b7");

        /// <summary>
        /// Initializes a new instance of the <see cref="MainWindow"/> class.
        /// </summary>
        public MainWindow() : base(null)
        {
            this.Caption = "LM Local - AI Assistant";
            this.BitmapImageMoniker = new ImageMoniker { Guid = ImagesGuid, Id = 1 };

            var initializer = ServiceConfiguration.GetService<IWebViewInitializer>();
            var debuggerContextService = ServiceConfiguration.GetService<IDebuggerContextService>();
            _control = new MainWindowControl(initializer, debuggerContextService);
            this.Content = _control;

            _control.PreviewKeyDown += OnControlPreviewKeyDown;
            _control.PreviewKeyUp += OnControlPreviewKeyUp;
            _control.LostKeyboardFocus += OnControlLostKeyboardFocus;
        }

        /// <summary>
        /// Injects markdown text into the chat input field. Used by the "Ask LM Local" context menu command.
        /// </summary>
        public async Task InjectPromptAsync(string markdownText)
        {
            await _control.InjectTextIntoInputAsync(markdownText);
        }

        /// <summary>
        /// Routes a key pressed while Visual Studio waits for the second key of a two-step shortcut to Visual Studio instead of the chat,
        /// and sends every other key through the chat routing. A key from the chat page is swallowed while the focus still belongs to the browser.
        /// </summary>
        private void OnControlPreviewKeyDown(object sender, KeyEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (_isChordPending)
            {
                if (_control.IsChatPageSource(e.OriginalSource))
                    e.Handled = true;

                return;
            }

            // Handle Home, End, Left, Right arrow keys (optionally with Shift/Ctrl)
            if (e.Key == Key.Home || e.Key == Key.End || e.Key == Key.Left || e.Key == Key.Right)
            {
                int keyCode = GetKeyCode(e.Key);
                bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
                bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;

                _control?.SendKeyToWebView(keyCode, shift, ctrl);
                e.Handled = true;
                return;
            }

            ModifierKeys modifiers = Keyboard.Modifiers;
            if (ChatKeyRouting.BelongsToChat(e.Key, modifiers, Keyboard.IsKeyDown(Key.RightAlt)))
                return;

            switch (_shortcutForwarder.TryForward(e.Key, modifiers))
            {
                case VsShortcutForwarder.ForwardResult.ChordStarted:
                    StartChord();
                    e.Handled = true;
                    break;
                case VsShortcutForwarder.ForwardResult.Handled:
                    e.Handled = true;
                    break;
                default:
                    e.Handled = ChatKeyRouting.IsUnwantedBrowserKey(e.Key, modifiers);
                    break;
            }
        }

        /// <summary>
        /// Leaves Visual Studio waiting for the second key of the shortcut and moves the focus from the browser to the panel,
        /// so that Visual Studio routes the second key. The move is delayed until the key handler returns, because the browser process
        /// is blocked until then.
        /// </summary>
        private void StartChord()
        {
            _isChordPending = true;
            RunLater(DispatcherPriority.Normal, () =>
            {
                ThreadHelper.ThrowIfNotOnUIThread();

                if (_isChordPending && !_control.Focus())
                {
                    _isChordPending = false;
                    _shortcutForwarder.CancelChord();
                }
            });
        }

        /// <summary>
        /// Returns the focus to the chat once Visual Studio stops waiting for the second key of the shortcut.
        /// The focus is asked for at idle priority, so a command opened by the second key shows its own window first and keeps the focus.
        /// </summary>
        private void OnControlPreviewKeyUp(object sender, KeyEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (!_isChordPending || _shortcutForwarder.IsChordPending())
                return;

            _isChordPending = false;
            if (!_control.IsKeyboardFocused)
                return;

            RunLater(DispatcherPriority.ApplicationIdle, () =>
            {
                if (_control.IsKeyboardFocused)
                    _control.FocusChat();
            });
        }

        /// <summary>
        /// Runs the action on the UI thread at the given priority, never before the current key handler returns.
        /// </summary>
        private void RunLater(DispatcherPriority priority, Action action)
        {
            JoinableTaskFactory factory = ThreadHelper.JoinableTaskFactory.WithPriority(_control.Dispatcher, priority);
            _ = factory.RunAsync(async () =>
            {
                await factory.SwitchToMainThreadAsync(alwaysYield: true);
                action();
            });
        }

        /// <summary>
        /// Cancels the pending shortcut when the panel itself loses the keyboard focus, for example after a click into the chat or another window.
        /// The focus loss of the chat page while the focus moves to the panel is not a cancellation.
        /// </summary>
        private void OnControlLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (!_isChordPending || !ReferenceEquals(e.OriginalSource, _control))
                return;

            _isChordPending = false;
            _shortcutForwarder.CancelChord();
        }

        /// <summary>
        /// Injects markdown text and automatically sends it.
        /// </summary>
        public async Task InjectAndAutoSendAsync(string markdownText, string instructionTabId = null)
        {
            await _control.InjectTextAndSendAsync(markdownText, instructionTabId);
        }

        private int GetKeyCode(Key key)
        {
            if (key == Key.Home) return 0x24;
            if (key == Key.End) return 0x23;
            if (key == Key.Left) return 0x25;
            if (key == Key.Right) return 0x27;
            return 0;
        }

        /// <summary>
        /// Releases the tool window content.
        /// </summary>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _control?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
