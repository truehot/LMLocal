using System.Windows.Input;

namespace LMLocal
{
    /// <summary>
    /// Decides which key presses stay in the chat page and which may run a Visual Studio command.
    /// </summary>
    internal static class ChatKeyRouting
    {
        /// <summary>
        /// Returns <c>true</c> when the chat page must keep the key: typing, text editing, find, print and zoom.
        /// </summary>
        public static bool BelongsToChat(Key key, ModifierKeys modifiers, bool isRightAltDown)
        {
            bool shift = (modifiers & ModifierKeys.Shift) != 0;
            bool ctrl = (modifiers & ModifierKeys.Control) != 0;
            bool alt = (modifiers & ModifierKeys.Alt) != 0;

            if (IsModifierKey(key) || (modifiers & ModifierKeys.Windows) != 0)
                return true;

            if (IsAltGr(ctrl, alt, isRightAltDown))
                return true;

            if (alt)
                return false;

            if (IsFunctionKey(key))
                return key == Key.F3 && !ctrl;

            if (!ctrl)
                return !(key == Key.Escape && shift);

            return IsEditingKey(key) || IsZoomKey(key) || IsChatCtrlShortcut(key, shift);
        }

        /// <summary>
        /// Returns <c>true</c> for keys whose browser action is useless in the chat even when Visual Studio has no command for them.
        /// </summary>
        public static bool IsUnwantedBrowserKey(Key key, ModifierKeys modifiers)
            => key == Key.F7 && modifiers == ModifierKeys.None;

        /// <summary>
        /// AltGr types characters and is reported as Ctrl + right Alt.
        /// </summary>
        private static bool IsAltGr(bool ctrl, bool alt, bool isRightAltDown)
            => ctrl && alt && isRightAltDown;

        private static bool IsFunctionKey(Key key)
            => key >= Key.F1 && key <= Key.F24;

        private static bool IsModifierKey(Key key)
        {
            switch (key)
            {
                case Key.LeftShift:
                case Key.RightShift:
                case Key.LeftCtrl:
                case Key.RightCtrl:
                case Key.LeftAlt:
                case Key.RightAlt:
                case Key.LWin:
                case Key.RWin:
                    return true;
                default:
                    return false;
            }
        }

        private static bool IsEditingKey(Key key)
        {
            switch (key)
            {
                case Key.Enter:
                case Key.Back:
                case Key.Delete:
                case Key.Insert:
                case Key.Home:
                case Key.End:
                case Key.Left:
                case Key.Right:
                case Key.Up:
                case Key.Down:
                case Key.PageUp:
                case Key.PageDown:
                    return true;
                default:
                    return false;
            }
        }

        private static bool IsZoomKey(Key key)
        {
            switch (key)
            {
                case Key.OemPlus:
                case Key.OemMinus:
                case Key.Add:
                case Key.Subtract:
                case Key.D0:
                case Key.NumPad0:
                    return true;
                default:
                    return false;
            }
        }

        private static bool IsChatCtrlShortcut(Key key, bool shift)
        {
            switch (key)
            {
                case Key.V:
                case Key.Z:
                    return true;
                case Key.A:
                case Key.C:
                case Key.X:
                case Key.Y:
                case Key.F:
                case Key.P:
                    return !shift;
                default:
                    return false;
            }
        }
    }
}
