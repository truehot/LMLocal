using System;
using System.Diagnostics;
using System.Windows.Input;
using LMLocal.Core.Common;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace LMLocal.Infrastructure.VisualStudio
{
    /// <summary>
    /// Runs the Visual Studio command bound to a key that was pressed inside the WebView2 page.
    /// </summary>
    internal sealed class VsShortcutForwarder
    {
        private const uint WmKeyDown = 0x0100;
        private const uint WmSysKeyDown = 0x0104;

        /// <summary>How long the second key of a two-step shortcut is expected after the first one.</summary>
        private static readonly TimeSpan ChordTimeout = TimeSpan.FromSeconds(3);

        private readonly Stopwatch _sinceChordStart = new Stopwatch();

        /// <summary>
        /// Queues the global command bound to the key. Returns <c>false</c> when the browser may handle the key itself.
        /// Two-step shortcuts run nothing: their second key alone can be bound to a different command.
        /// </summary>
        public bool TryForward(Key key, ModifierKeys modifiers)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                if (!(Package.GetGlobalService(typeof(SVsFilterKeys)) is IVsFilterKeys2 filterKeys)
                    || !(Package.GetGlobalService(typeof(SVsUIShell)) is IVsUIShell uiShell))
                {
                    InternalLogger.Warn("VsShortcutForwarder: the Visual Studio key services are not available.");
                    return false;
                }

                var message = new[] { CreateKeyDownMessage(key, modifiers) };
                uint flags = (uint)(__VSTRANSACCELEXFLAGS.VSTAEXF_NoFireCommand | __VSTRANSACCELEXFLAGS.VSTAEXF_UseGlobalKBScope);

                int hr = filterKeys.TranslateAcceleratorEx(
                    message, flags, 0, new Guid[0],
                    out Guid commandGroup, out uint commandId, out int translated, out int startsChord);

                bool isSecondChordKey = _sinceChordStart.IsRunning && _sinceChordStart.Elapsed < ChordTimeout;
                _sinceChordStart.Reset();

                if (isSecondChordKey)
                    return true;

                if (startsChord != 0)
                {
                    _sinceChordStart.Start();
                    return true;
                }

                if (hr != VSConstants.S_OK || translated == 0)
                    return false;

                // The browser process is blocked until the key handler returns, so the command must run later.
                object argument = null;
                return ErrorHandler.Succeeded(uiShell.PostExecCommand(ref commandGroup, commandId, 0, ref argument));
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("VsShortcutForwarder: cannot forward the key to Visual Studio", ex);
                return false;
            }
        }

        private static MSG CreateKeyDownMessage(Key key, ModifierKeys modifiers)
        {
            bool isSystemKey = key == Key.F10 || (modifiers & (ModifierKeys.Alt | ModifierKeys.Control)) == ModifierKeys.Alt;

            return new MSG
            {
                message = isSystemKey ? WmSysKeyDown : WmKeyDown,
                wParam = new IntPtr(KeyInterop.VirtualKeyFromKey(key)),
                lParam = new IntPtr(1)
            };
        }
    }
}
