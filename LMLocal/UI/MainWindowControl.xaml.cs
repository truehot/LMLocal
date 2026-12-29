using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.WebView.Initialization;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Threading;
using Microsoft.Web.WebView2.Core;
using Newtonsoft.Json;

namespace LMLocal
{
    /// <summary>
    /// Interaction logic for MainWindowControl.
    /// </summary>
    public partial class MainWindowControl : UserControl, IDisposable
    {
        private bool _disposed;
        private bool _skipInputFocus;
        private readonly IWebViewInitializer _initializer;
        private readonly AsyncLazy<CoreWebView2> _webViewLazy;
        private readonly CancellationTokenSource _initCts = new CancellationTokenSource();
        private readonly IDebuggerContextService _debuggerContextService;

        internal MainWindowControl(IWebViewInitializer initializer, IDebuggerContextService debuggerContextService)
        {
            this.InitializeComponent();
            _initializer = initializer ?? throw new ArgumentNullException(nameof(initializer));
            _debuggerContextService = debuggerContextService ?? throw new ArgumentNullException(nameof(debuggerContextService));

            chatBrowser.GotFocus += OnGotFocus;

            _webViewLazy = new AsyncLazy<CoreWebView2>(
                () => _initializer.InitializeAsync(chatBrowser, _initCts.Token),
                ThreadHelper.JoinableTaskFactory);

            _debuggerContextService.StopChanged += OnDebugStopChanged;
        }

        private void OnControlLoaded(object sender, RoutedEventArgs e)
        {
            _ = OnControlLoadedAsync();
        }

        private async Task OnControlLoadedAsync()
        {
            try
            {
                await _webViewLazy.GetValueAsync(_initCts.Token);

                await PushDebugStopAsync();
            }
            catch (OperationCanceledException)
            {
                InternalLogger.Info("Dispose was called before the page finished loading.");
            }
            catch (ObjectDisposedException ex)
            {
                InternalLogger.Info($"WebView2 control was disposed before the page finished loading: {ex.Message}");
            }
            catch (Exception ex)
            {
                InternalLogger.Error("WebView2 initialization failed.", ex);
            }
        }

        /// <summary>
        /// Moves keyboard focus back into the chat page, keeping the caret in the field that had it before the focus left the page.
        /// </summary>
        public void FocusChat()
        {
            _skipInputFocus = true;
            if (!chatBrowser.Focus())
                _skipInputFocus = false;
        }

        /// <summary>
        /// Returns <c>true</c> when a routed event came from the chat page, whose browser process keeps the key for itself.
        /// </summary>
        public bool IsChatPageSource(object originalSource)
        {
            var node = originalSource as DependencyObject;
            while (node != null)
            {
                if (ReferenceEquals(node, chatBrowser))
                    return true;

                node = node is Visual || node is Visual3D
                    ? VisualTreeHelper.GetParent(node)
                    : LogicalTreeHelper.GetParent(node);
            }

            return false;
        }

        /// <summary>
        /// Moves the caret into the main input field when the user gives the focus to the chat,
        /// unless the focus returns from a command started in the chat: then the page keeps the caret where it was.
        /// </summary>
        private void OnGotFocus(object sender, RoutedEventArgs e)
        {
            if (_skipInputFocus)
            {
                _skipInputFocus = false;
                return;
            }

            if (chatBrowser?.CoreWebView2 != null && _webViewLazy.IsValueFactoryCompleted)
            {
                _ = chatBrowser.CoreWebView2.ExecuteScriptAsync("window.lmApi?.focusInput();");
            }
        }

        public void SendKeyToWebView(int keyCode, bool shift, bool ctrl)
        {
            if (chatBrowser?.CoreWebView2 == null)
                return;

            string keyName = GetKeyName(keyCode);
            if (keyName == null)
                return;

            string script = $"window.lmApi?.moveCaret('{keyName}', {(shift ? "true" : "false")}, {(ctrl ? "true" : "false")});";
            _ = chatBrowser.CoreWebView2.ExecuteScriptAsync(script);
        }

        private string GetKeyName(int keyCode)
        {
            if (keyCode == 0x24) return "Home";
            if (keyCode == 0x23) return "End";
            if (keyCode == 0x25) return "ArrowLeft";
            if (keyCode == 0x27) return "ArrowRight";
            return null;
        }

        /// <summary>
        /// Injects markdown text into the chat input (userInput textarea) via JavaScript.
        /// </summary>
        public async Task InjectTextIntoInputAsync(string markdownText)
        {
            CoreWebView2 core;
            try
            {
                core = await _webViewLazy.GetValueAsync(_initCts.Token);
            }
            catch (OperationCanceledException)
            {
                InternalLogger.Info("InjectTextIntoInputAsync skipped: the window is closing/disposed.");
                return;
            }
            catch (ObjectDisposedException)
            {
                InternalLogger.Info("InjectTextIntoInputAsync skipped: the window is closing/disposed.");
                return;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("InjectTextIntoInputAsync skipped: WebView2 is not available (initialization failed)", ex);
                return;
            }

            string escaped = JsonConvert.SerializeObject(markdownText);
            string script = $"window.lmApi.setInputText({escaped});";
            await core.ExecuteScriptAsync(script);
        }

        /// <summary>
        /// Injects markdown text into the chat input and automatically clicks Send.
        /// </summary>
        public async Task InjectTextAndSendAsync(string markdownText, string instructionTabId = null)
        {
            CoreWebView2 core;
            try
            {
                core = await _webViewLazy.GetValueAsync(_initCts.Token);
            }
            catch (OperationCanceledException)
            {
                InternalLogger.Info("InjectTextAndSendAsync skipped: the window is closing/disposed.");
                return;
            }
            catch (ObjectDisposedException)
            {
                InternalLogger.Info("InjectTextAndSendAsync skipped: the window is closing/disposed.");
                return;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("InjectTextAndSendAsync skipped: WebView2 is not available (initialization failed)", ex);
                return;
            }

            string escaped = JsonConvert.SerializeObject(markdownText);
            string escapedTabId = instructionTabId != null ? JsonConvert.SerializeObject(instructionTabId) : "null";

            string script = $"window.lmApi.injectAndSend({escaped}, {escapedTabId});";
            await core.ExecuteScriptAsync(script);
        }

        /// <summary>
        /// The service raises this on the UI thread for every stop that deserves the banner.
        /// </summary>
        private void OnDebugStopChanged()
        {
            _ = PushDebugStopAsync();
        }

        /// <summary>
        /// Sends the current debugger stop (or null when there is none) to the page, which shows or hides
        /// the "Explain" banner.
        /// </summary>
        private async Task PushDebugStopAsync()
        {
            if (_disposed)
                return;

            CoreWebView2 core;
            try
            {
                core = await _webViewLazy.GetValueAsync(_initCts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("PushDebugStopAsync skipped: WebView2 is not available (initialization failed)", ex);
                return;
            }

            string payload = "null";
            DebugStopInfo info = _debuggerContextService.Current;
            if (info != null)
            {
                payload = JsonConvert.SerializeObject(new
                {
                    kind = info.Kind.ToString(),
                    reason = info.Reason.ToString(),
                    file = info.File,
                    line = info.Line
                });
            }

            try
            {
                string result = await core.ExecuteScriptAsync($"window.lmApi?.setDebugStop({payload});");
                if (result == "null")
                    InternalLogger.Warn("The page has no window.lmApi yet; the debugger stop was not shown.");
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("Cannot push the debugger stop to the page", ex);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            this.Loaded -= OnControlLoaded;
            chatBrowser.GotFocus -= OnGotFocus;
            _debuggerContextService.StopChanged -= OnDebugStopChanged;

            try { _initCts?.Cancel(); }
            catch (ObjectDisposedException ex)
            {
                InternalLogger.Info($"WebView2 init token already disposed during window dispose: {ex.Message}");
            }

            _initCts?.Dispose();

            if (chatBrowser == null)
            {
                GC.SuppressFinalize(this);
                return;
            }

            if (_webViewLazy.IsValueFactoryCompleted)
            {
                DisposeWebView();
            }
            else
            {
                InternalLogger.Info("WebView2 initialization not completed; control will be disposed after it settles.");
                _ = DisposeWebViewAfterInitSettlesAsync();
            }

            GC.SuppressFinalize(this);
        }

        private void DisposeWebView()
        {
            if (chatBrowser == null)
                return;

            try
            {
                chatBrowser.Dispose();
            }
            catch (Exception ex)
            {
                InternalLogger.Error("Failed to dispose WebView2 control.", ex);
            }
        }

        private async Task DisposeWebViewAfterInitSettlesAsync()
        {
            try
            {
                await _webViewLazy.GetValueAsync(CancellationToken.None);
            }
            catch (OperationCanceledException)
            {
                InternalLogger.Info("WebView2 init settled with cancellation; disposing control.");
            }
            catch (Exception ex)
            {
                InternalLogger.Info($"WebView2 init settled with an error while disposing; disposing control anyway: {ex.Message}");
            }

            try
            {
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                DisposeWebView();
            }
            catch (Exception ex)
            {
                InternalLogger.Error("Failed to dispose WebView2 control.", ex);
            }
        }
    }
}
