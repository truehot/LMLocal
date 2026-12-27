using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Input;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Infrastructure.DependencyInjection;
using LMLocal.Infrastructure.VisualStudio;
using LMLocal.Infrastructure.WebView.Initialization;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.Shell;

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
        }

        /// <summary>
        /// Injects markdown text into the chat input field. Used by the "Ask LM Local" context menu command.
        /// </summary>
        public async Task InjectPromptAsync(string markdownText)
        {
            await _control.InjectTextIntoInputAsync(markdownText);
        }

        private void OnControlPreviewKeyDown(object sender, KeyEventArgs e)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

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

            e.Handled = _shortcutForwarder.TryForward(e.Key, modifiers)
                || ChatKeyRouting.IsUnwantedBrowserKey(e.Key, modifiers);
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
