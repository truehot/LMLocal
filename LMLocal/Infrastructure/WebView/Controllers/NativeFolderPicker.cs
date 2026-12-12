using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using Microsoft.VisualStudio.Shell;

namespace LMLocal.Infrastructure.WebView.Controllers
{
    /// <summary>Asks the user for a folder on this computer; null when the dialog is cancelled.</summary>
    internal interface IFolderPicker
    {
        Task<string> PickFolderAsync(string currentPath);
    }

    /// <summary>The Windows Explorer folder picker, opened over the Visual Studio window; a machine where the COM dialog cannot be created falls back to the Windows Forms one, so the Browse button never fails without saying why.</summary>
    internal sealed class NativeFolderPicker : IFolderPicker
    {
        private const uint FosPickFolders = 0x00000020;
        private const uint FosForceFileSystem = 0x00000040;
        private const uint FosPathMustExist = 0x00000800;
        private const uint SigdnFileSystemPath = 0x80058000;

        private readonly IVsDependencies _vsDependencies;

        public NativeFolderPicker(IVsDependencies vsDependencies = null)
        {
            _vsDependencies = vsDependencies;
        }

        public async Task<string> PickFolderAsync(string currentPath)
        {
            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            string initialFolder = ResolveInitialFolder(currentPath);
            IntPtr owner = Process.GetCurrentProcess().MainWindowHandle;

            try
            {
                return ShowShellDialog(initialFolder, owner);
            }
            catch (Exception ex) when (ex is COMException || ex is InvalidCastException || ex is DllNotFoundException || ex is EntryPointNotFoundException)
            {
                InternalLogger.Warn("The Explorer folder dialog is unavailable, using the Windows Forms one: " + ex.Message);
                return ShowWindowsFormsDialog(initialFolder);
            }
        }

        /// <summary>The current path when it exists, else its nearest existing parent, else the solution or the local application data folder.</summary>
        private string ResolveInitialFolder(string currentPath)
        {
            string path = (currentPath ?? string.Empty).Trim().Trim('"');

            if (path.Length > 0)
            {
                if (Directory.Exists(path))
                    return path;

                if (!Path.IsPathRooted(path) && _vsDependencies != null && _vsDependencies.IsSolutionOpen &&
                    Directory.Exists(Path.Combine(_vsDependencies.GetSolutionDirectory(), path)))
                {
                    return Path.Combine(_vsDependencies.GetSolutionDirectory(), path);
                }

                for (string parent = SafeGetDirectoryName(path); parent != null; parent = SafeGetDirectoryName(parent))
                {
                    if (Directory.Exists(parent))
                        return parent;
                }
            }

            if (_vsDependencies != null && _vsDependencies.IsSolutionOpen)
                return _vsDependencies.GetSolutionDirectory();

            return System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
        }

        private static string SafeGetDirectoryName(string path)
        {
            try
            {
                return Path.GetDirectoryName(path);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return null;
            }
        }

        private static string ShowShellDialog(string initialFolder, IntPtr owner)
        {
            var dialog = (IFileOpenDialog)new FileOpenDialog();

            try
            {
                dialog.SetOptions(FosPickFolders | FosForceFileSystem | FosPathMustExist);
                dialog.SetTitle("Select the saved scripts folder");

                if (!string.IsNullOrEmpty(initialFolder) && Directory.Exists(initialFolder))
                {
                    IShellItem start = SHCreateItemFromParsingName(initialFolder, IntPtr.Zero, typeof(IShellItem).GUID);
                    if (start != null)
                    {
                        dialog.SetFolder(start);
                        Marshal.ReleaseComObject(start);
                    }
                }

                if (dialog.Show(owner) != 0)
                    return null;

                IShellItem result;
                if (dialog.GetResult(out result) != 0 || result == null)
                    return null;

                try
                {
                    return result.GetDisplayName(SigdnFileSystemPath, out string path) == 0 ? path : null;
                }
                finally
                {
                    Marshal.ReleaseComObject(result);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(dialog);
            }
        }

        private static string ShowWindowsFormsDialog(string initialFolder)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog())
            {
                dialog.Description = "Select the saved scripts folder";
                dialog.ShowNewFolderButton = true;

                if (!string.IsNullOrEmpty(initialFolder) && Directory.Exists(initialFolder))
                    dialog.SelectedPath = initialFolder;

                return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK ? dialog.SelectedPath : null;
            }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
        private static extern IShellItem SHCreateItemFromParsingName(
            [MarshalAs(UnmanagedType.LPWStr)] string path,
            IntPtr bindContext,
            [MarshalAs(UnmanagedType.LPStruct)] Guid interfaceId);

        /// <summary>The folder dialog of the shell; only the members the picker calls are declared, in vtable order.</summary>
        [ComImport]
        [Guid("d57c7288-d4ad-4768-be02-9d969532d960")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IFileOpenDialog
        {
            [PreserveSig]
            int Show(IntPtr parent);

            void SetFileTypes(uint count, IntPtr filterSpec);

            void SetFileTypeIndex(uint index);

            void GetFileTypeIndex(out uint index);

            void Advise(IntPtr events, out uint cookie);

            void Unadvise(uint cookie);

            void SetOptions(uint options);

            void GetOptions(out uint options);

            void SetDefaultFolder(IShellItem folder);

            void SetFolder(IShellItem folder);

            void GetFolder(out IShellItem folder);

            void GetCurrentSelection(out IShellItem selection);

            void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string name);

            void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string name);

            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);

            void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string label);

            void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string label);

            [PreserveSig]
            int GetResult(out IShellItem item);
        }

        [ComImport]
        [Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItem
        {
            [PreserveSig]
            int BindToHandler(IntPtr bindContext, ref Guid handlerId, ref Guid interfaceId, out IntPtr result);

            [PreserveSig]
            int GetParent(out IShellItem parent);

            [PreserveSig]
            int GetDisplayName(uint nameType, [MarshalAs(UnmanagedType.LPWStr)] out string name);

            [PreserveSig]
            int GetAttributes(uint mask, out uint attributes);

            [PreserveSig]
            int Compare(IShellItem item, uint hint, out int order);
        }

        [ComImport]
        [Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        private class FileOpenDialog
        {
        }
    }
}
