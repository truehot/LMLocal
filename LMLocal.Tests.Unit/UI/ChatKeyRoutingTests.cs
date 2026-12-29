using System.Windows.Input;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.UI
{
    [TestFixture]
    public class ChatKeyRoutingTests
    {
        private const ModifierKeys CtrlShift = ModifierKeys.Control | ModifierKeys.Shift;
        private const ModifierKeys CtrlAlt = ModifierKeys.Control | ModifierKeys.Alt;

        [TestCase(Key.K, ModifierKeys.Control)]
        [TestCase(Key.OemPipe, ModifierKeys.Control)]
        [TestCase(Key.K, ModifierKeys.Alt)]
        [TestCase(Key.F5, ModifierKeys.None)]
        [TestCase(Key.F5, ModifierKeys.Shift)]
        [TestCase(Key.F7, ModifierKeys.None)]
        [TestCase(Key.F10, ModifierKeys.None)]
        [TestCase(Key.F3, ModifierKeys.Control)]
        [TestCase(Key.B, CtrlShift)]
        [TestCase(Key.F, CtrlShift)]
        [TestCase(Key.A, CtrlShift)]
        [TestCase(Key.S, ModifierKeys.Control)]
        [TestCase(Key.R, ModifierKeys.Control)]
        [TestCase(Key.Tab, ModifierKeys.Control)]
        [TestCase(Key.Escape, ModifierKeys.Shift)]
        [TestCase(Key.Enter, ModifierKeys.Alt)]
        [TestCase(Key.E, CtrlAlt)]
        public void BelongsToChat_VisualStudioShortcut_ReturnsFalse(Key key, ModifierKeys modifiers)
        {
            Assert.That(ChatKeyRouting.BelongsToChat(key, modifiers, isRightAltDown: false), Is.False);
        }

        [TestCase(Key.F, ModifierKeys.Control)]
        [TestCase(Key.F3, ModifierKeys.None)]
        [TestCase(Key.F3, ModifierKeys.Shift)]
        [TestCase(Key.P, ModifierKeys.Control)]
        [TestCase(Key.OemPlus, ModifierKeys.Control)]
        [TestCase(Key.OemPlus, CtrlShift)]
        [TestCase(Key.OemMinus, ModifierKeys.Control)]
        [TestCase(Key.Add, ModifierKeys.Control)]
        [TestCase(Key.Subtract, ModifierKeys.Control)]
        [TestCase(Key.D0, ModifierKeys.Control)]
        public void BelongsToChat_FindPrintAndZoom_ReturnsTrue(Key key, ModifierKeys modifiers)
        {
            Assert.That(ChatKeyRouting.BelongsToChat(key, modifiers, isRightAltDown: false), Is.True);
        }

        [TestCase(Key.C, ModifierKeys.Control)]
        [TestCase(Key.X, ModifierKeys.Control)]
        [TestCase(Key.V, ModifierKeys.Control)]
        [TestCase(Key.V, CtrlShift)]
        [TestCase(Key.A, ModifierKeys.Control)]
        [TestCase(Key.Z, ModifierKeys.Control)]
        [TestCase(Key.Z, CtrlShift)]
        [TestCase(Key.Y, ModifierKeys.Control)]
        [TestCase(Key.Back, ModifierKeys.Control)]
        [TestCase(Key.Delete, ModifierKeys.Control)]
        [TestCase(Key.Insert, ModifierKeys.Shift)]
        [TestCase(Key.Enter, ModifierKeys.None)]
        [TestCase(Key.Enter, ModifierKeys.Shift)]
        [TestCase(Key.Enter, ModifierKeys.Control)]
        [TestCase(Key.Escape, ModifierKeys.None)]
        [TestCase(Key.Tab, ModifierKeys.None)]
        [TestCase(Key.Delete, ModifierKeys.None)]
        [TestCase(Key.PageDown, ModifierKeys.None)]
        [TestCase(Key.PrintScreen, ModifierKeys.None)]
        [TestCase(Key.LeftCtrl, ModifierKeys.Control)]
        public void BelongsToChat_TypingAndEditing_ReturnsTrue(Key key, ModifierKeys modifiers)
        {
            Assert.That(ChatKeyRouting.BelongsToChat(key, modifiers, isRightAltDown: false), Is.True);
        }

        [Test]
        public void BelongsToChat_AltGrCharacter_ReturnsTrue()
        {
            Assert.That(ChatKeyRouting.BelongsToChat(Key.E, CtrlAlt, isRightAltDown: true), Is.True);
        }

        [TestCase(Key.F7, ModifierKeys.None, true)]
        [TestCase(Key.F7, ModifierKeys.Control, false)]
        [TestCase(Key.F5, ModifierKeys.None, false)]
        public void IsUnwantedBrowserKey_OnlyPlainF7(Key key, ModifierKeys modifiers, bool expected)
        {
            Assert.That(ChatKeyRouting.IsUnwantedBrowserKey(key, modifiers), Is.EqualTo(expected));
        }
    }
}
