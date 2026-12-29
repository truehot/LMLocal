using System;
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

        /// <summary>What happened to a key that was pressed inside the WebView2 page.</summary>
        public enum ForwardResult
        {
            /// <summary>The browser may handle the key itself.</summary>
            NotForwarded,

            /// <summary>Visual Studio took the key, so the browser must not see it.</summary>
            Handled,

            /// <summary>The key started a two-step shortcut and Visual Studio waits for its second key.</summary>
            ChordStarted
        }

        /// <summary>
        /// Forwards the key to the Visual Studio command bound to it. A key that starts a two-step shortcut runs no command:
        /// Visual Studio is left waiting for the second key, and the command, if any, runs on that key.
        /// </summary>
        public ForwardResult TryForward(Key key, ModifierKeys modifiers)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                if (!(Package.GetGlobalService(typeof(SVsFilterKeys)) is IVsFilterKeys2 filterKeys)
                    || !(Package.GetGlobalService(typeof(SVsUIShell)) is IVsUIShell uiShell))
                {
                    InternalLogger.Warn("VsShortcutForwarder: the Visual Studio key services are not available.");
                    return ForwardResult.NotForwarded;
                }

                var message = new[] { CreateKeyDownMessage(key, modifiers) };
                int hr = Translate(filterKeys, message, noFireCommand: true,
                    out Guid commandGroup, out uint commandId, out int translated, out int startsChord);

                if (startsChord != 0)
                    return StartChord(filterKeys, message);

                if (hr != VSConstants.S_OK || translated == 0)
                    return ForwardResult.NotForwarded;

                // The browser process is blocked until the key handler returns, so the command must run later.
                object argument = null;
                return ErrorHandler.Succeeded(uiShell.PostExecCommand(ref commandGroup, commandId, 0, ref argument))
                    ? ForwardResult.Handled
                    : ForwardResult.NotForwarded;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("VsShortcutForwarder: cannot forward the key to Visual Studio", ex);
                return ForwardResult.NotForwarded;
            }
        }

        /// <summary>
        /// Returns <c>true</c> while Visual Studio waits for the second key of a two-step shortcut.
        /// Visual Studio translates Escape without firing a command: a pending shortcut has no command for Escape,
        /// and the question itself leaves the pending shortcut intact.
        /// </summary>
        public bool IsChordPending()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                return Package.GetGlobalService(typeof(SVsFilterKeys)) is IVsFilterKeys2 filterKeys
                    && IsChordPending(filterKeys);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("VsShortcutForwarder: cannot ask Visual Studio about a pending two-step shortcut", ex);
                return false;
            }
        }

        /// <summary>
        /// Cancels the pending two-step shortcut by passing Escape to Visual Studio for real.
        /// Without a pending shortcut nothing is sent, because Escape would then run its own command and move the focus to the editor.
        /// </summary>
        public void CancelChord()
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            try
            {
                if (!(Package.GetGlobalService(typeof(SVsFilterKeys)) is IVsFilterKeys2 filterKeys) || !IsChordPending(filterKeys))
                    return;

                var message = new[] { CreateKeyDownMessage(Key.Escape, ModifierKeys.None) };
                Translate(filterKeys, message, noFireCommand: false, out Guid _, out uint _, out int _, out int _);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("VsShortcutForwarder: cannot cancel the pending two-step shortcut", ex);
            }
        }

        /// <summary>
        /// Makes Visual Studio remember the first key of a two-step shortcut by translating the key again without the no-fire flag;
        /// no command is posted, so nothing runs. A shortcut is not started when Visual Studio already reports a pending shortcut
        /// before the first key: Escape then has no command of its own, the waiting could never be cancelled and the focus would never return,
        /// so the key is swallowed instead.
        /// </summary>
        private ForwardResult StartChord(IVsFilterKeys2 filterKeys, MSG[] message)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (IsChordPending(filterKeys))
                return ForwardResult.Handled;

            Translate(filterKeys, message, noFireCommand: false, out Guid _, out uint _, out int _, out int startsChord);
            return startsChord != 0 ? ForwardResult.ChordStarted : ForwardResult.Handled;
        }

        private static bool IsChordPending(IVsFilterKeys2 filterKeys)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            var message = new[] { CreateKeyDownMessage(Key.Escape, ModifierKeys.None) };
            int hr = Translate(filterKeys, message, noFireCommand: true, out Guid _, out uint _, out int translated, out int _);
            return ErrorHandler.Succeeded(hr) && translated == 0;
        }

        private static int Translate(IVsFilterKeys2 filterKeys, MSG[] message, bool noFireCommand,
            out Guid commandGroup, out uint commandId, out int translated, out int startsChord)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            uint flags = (uint)__VSTRANSACCELEXFLAGS.VSTAEXF_UseGlobalKBScope;
            if (noFireCommand)
                flags |= (uint)__VSTRANSACCELEXFLAGS.VSTAEXF_NoFireCommand;

            return filterKeys.TranslateAcceleratorEx(message, flags, 0, new Guid[0],
                out commandGroup, out commandId, out translated, out startsChord);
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
