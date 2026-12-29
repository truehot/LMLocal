using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;

namespace LMLocal.Infrastructure.VisualStudio
{
    /// <summary>
    /// Provides methods to open files in the Visual Studio editor.
    /// </summary>
    public static class FileViewer
    {
        private static readonly Dictionary<string, IVsWindowFrame> _openFiles = new Dictionary<string, IVsWindowFrame>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Opens a file in the Visual Studio editor. If the file is already open, activates the existing window.
        /// </summary>

        public static async Task OpenFileAsync(string filePath)
        {
            if (string.IsNullOrEmpty(filePath))
                return;

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            if (_openFiles.TryGetValue(filePath, out var existingFrame) && IsFrameAlive(existingFrame))
            {
                int hrs = existingFrame.Show();
                if (ErrorHandler.Succeeded(hrs))
                    return;

                _openFiles.Remove(filePath);
            }

            var openDoc = (IVsUIShellOpenDocument)Package.GetGlobalService(typeof(SVsUIShellOpenDocument)) ?? throw new InvalidOperationException("IVsUIShellOpenDocument not available");

            Guid logicalView = Guid.Empty;
            int hr = openDoc.OpenDocumentViaProject(
                filePath,
                ref logicalView,
                out _,
                out _,
                out _,
                out IVsWindowFrame frame);

            if (hr == 0 && frame != null)
            {
                frame.Show();
                _openFiles[filePath] = frame;
            }
        }

        /// <summary>
        /// Checks whether the given IVsWindowFrame is still valid (the window is still open).
        /// </summary>
        private static bool IsFrameAlive(IVsWindowFrame frame)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                frame.GetProperty((int)__VSFPROPID.VSFPROPID_Caption, out _);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }
}
