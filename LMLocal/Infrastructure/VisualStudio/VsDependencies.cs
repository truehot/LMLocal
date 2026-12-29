using EnvDTE;
using EnvDTE80;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using System;
using System.Threading.Tasks;

namespace LMLocal.Infrastructure.VisualStudio
{
    /// <summary>
    /// Access to the Visual Studio objects a tool needs. What is open belongs to <see cref="IWorkspaceContext"/>.
    /// </summary>
    internal interface IVsDependencies
    {
        /// <summary>
        /// Gets the IVsSolution instance of this window; null unless a solution is open.
        /// </summary>
        IVsSolution GetSolution();

        /// <summary>
        /// Gets the DTE2 instance (EnvDTE automation model).
        /// Must be called on UI thread.
        /// </summary>
        DTE2 GetDTE();

        /// <summary>
        /// Gets the Visual Studio installation and hive of this window, read once on the UI thread at initialization; empty when the shell did not provide it.
        /// </summary>
        string GetVsKey();
    }

    /// <summary>
    /// The single VS event source and the single owner of the open workspace snapshot.
    /// </summary>
    internal class VsDependencies : IVsDependencies, IWorkspaceContext, IVsSolutionEvents, IVsSolutionEvents7, IDisposable
    {
        private volatile WorkspaceInfo _current = WorkspaceInfo.None;
        private string _vsKey;
        private IVsSolution _solution;
        private bool _initialized;
        private bool _disposed;
        private uint _solutionEventsCookie;
        private readonly ISearchResultCache _searchCache;
        private DTE2 _dte;

        public event Action<WorkspaceInfo> Changed;

        public VsDependencies(ISearchResultCache searchCache)
        {
            _searchCache = searchCache ?? throw new ArgumentNullException(nameof(searchCache));
        }

        /// <summary>What is open right now; every transition replaces the whole snapshot, so root and file always match.</summary>
        public WorkspaceInfo Current => _current;

        public string GetVsKey()
        {
            return _vsKey ?? string.Empty;
        }

        public IVsSolution GetSolution()
        {
            return _current.Kind == WorkspaceKind.Solution ? _solution : null;
        }

        public DTE2 GetDTE()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_dte == null)
                _dte = ServiceProvider.GlobalProvider.GetService(typeof(DTE)) as DTE2;
            return _dte;
        }

        public async Task InitializeAsync()
        {
            if (_initialized)
                return;

            await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();

            try
            {
                _solution = (IVsSolution)ServiceProvider.GlobalProvider.GetService(typeof(SVsSolution));

                if (_solution != null)
                {
                    if (_solution.GetSolutionInfo(out string solutionDirectory, out string solutionFile, out _) == VSConstants.S_OK
                        && !string.IsNullOrEmpty(solutionDirectory))
                    {
                        // An open folder is reported with the folder itself as the solution file; while the folder is not open yet the directory stays empty, so OnAfterOpenFolder announces it.
                        _current = IsFolderPath(solutionDirectory, solutionFile)
                            ? WorkspaceInfo.Folder(solutionDirectory)
                            : WorkspaceInfo.Solution(SolutionRootResolver.Resolve(solutionDirectory), solutionFile);
                    }

                    _solution.AdviseSolutionEvents(this, out _solutionEventsCookie);
                }
            }
            catch (Exception ex)
            {
                InternalLogger.Error("VsDependencies: Failed to initialize solution information", ex);
                throw new InvalidOperationException("Failed to initialize solution information.", ex);
            }

            var shell = (IVsShell)ServiceProvider.GlobalProvider.GetService(typeof(SVsShell));

            if (shell != null
                && shell.GetProperty((int)__VSSPROPID.VSSPROPID_VirtualRegistryRoot, out object vsKey) == VSConstants.S_OK)
            {
                _vsKey = vsKey as string;
            }

            _initialized = true;
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            // The package disposes the container on the UI thread; another thread leaves the object undisposed, so that call can still unsubscribe.
            if (!ThreadHelper.CheckAccess())
            {
                InternalLogger.Warn("VsDependencies: Dispose called off the UI thread; solution event unsubscription skipped.");
                return;
            }

            ThreadHelper.ThrowIfNotOnUIThread();
            _disposed = true;

            if (_solution != null && _solutionEventsCookie != 0)
            {
                try
                {
                    _solution.UnadviseSolutionEvents(_solutionEventsCookie);
                }
                catch (Exception ex)
                {
                    InternalLogger.Warn("VsDependencies: Failed to unadvise solution events", ex);
                }
                _solutionEventsCookie = 0;
            }
        }

        /// <summary>In Open Folder mode Visual Studio reports the opened folder itself as the solution file.</summary>
        private static bool IsFolderPath(string solutionDirectory, string solutionFile)
        {
            if (string.IsNullOrEmpty(solutionFile))
                return false;

            string directory = solutionDirectory.TrimEnd('\\', '/');
            string file = solutionFile.TrimEnd('\\', '/');
            return string.Equals(directory, file, StringComparison.OrdinalIgnoreCase);
        }

        public int OnAfterOpenProject(IVsHierarchy pHierarchy, int fAdded)
        {
            return VSConstants.S_OK;
        }

        public int OnQueryCloseProject(IVsHierarchy pHierarchy, int fRemoving, ref int pfCancel)
        {
            return VSConstants.S_OK;
        }

        public int OnBeforeCloseProject(IVsHierarchy pHierarchy, int fRemoved)
        {
            return VSConstants.S_OK;
        }

        public int OnAfterLoadProject(IVsHierarchy pStubHierarchy, IVsHierarchy pRealHierarchy)
        {
            return VSConstants.S_OK;
        }

        public int OnQueryUnloadProject(IVsHierarchy pRealHierarchy, ref int pfCancel)
        {
            return VSConstants.S_OK;
        }

        public int OnBeforeUnloadProject(IVsHierarchy pRealHierarchy, IVsHierarchy pStubHierarchy)
        {
            return VSConstants.S_OK;
        }

        public int OnAfterOpenSolution(object pUnkReserved, int fNewSolution)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            _solution = (IVsSolution)ServiceProvider.GlobalProvider.GetService(typeof(SVsSolution));

            var next = WorkspaceInfo.None;
            if (_solution != null
                && _solution.GetSolutionInfo(out string solutionDirectory, out string solutionFile, out _) == VSConstants.S_OK
                && !string.IsNullOrEmpty(solutionDirectory))
            {
                next = WorkspaceInfo.Solution(SolutionRootResolver.Resolve(solutionDirectory), solutionFile);
            }

            _dte = null;
            _current = next;
            _searchCache.Clear();

            if (!next.IsOpen)
            {
                InternalLogger.Warn("VsDependencies: the opened solution has no directory, so it is not announced as open");
                return VSConstants.S_OK;
            }

            Changed?.Invoke(next);
            return VSConstants.S_OK;
        }

        /// <summary>
        /// Opens a folder through "Open Folder"; the folder is announced only when Visual Studio reports it as open, otherwise OnAfterOpenFolder is still to come.
        /// </summary>
        public void OnAfterOpenFolder(string path)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            if (string.IsNullOrEmpty(path))
            {
                InternalLogger.Warn("VsDependencies: the opened folder has no path, so it is not announced as open");
                return;
            }

            Publish(WorkspaceInfo.Folder(path));
        }

        /// <summary>
        /// Nothing to do: OnAfterCloseSolution always carries the close of a folder, and announcing it twice would reset everything twice.
        /// </summary>
        public void OnAfterCloseFolder(string path)
        {
        }

        public void OnQueryCloseFolder(string path, ref int pfCancel)
        {
        }

        public void OnBeforeCloseFolder(string path)
        {
        }

        public void OnAfterLoadAllDeferredProjects()
        {
        }

        /// <summary>
        /// Cancellable query before the close: nothing is reset here, because a listener may still cancel and the solution must then stay fully visible.
        /// </summary>
        public int OnQueryCloseSolution(object pUnkReserved, ref int pfCancel)
        {
            return VSConstants.S_OK;
        }

        public int OnBeforeCloseSolution(object pUnkReserved)
        {
            return VSConstants.S_OK;
        }

        /// <summary>
        /// Closes whatever was open: a solution and a folder both arrive here. The IVsSolution instance stays, because GetSolution() hides it unless a solution is open.
        /// </summary>
        public int OnAfterCloseSolution(object pUnkReserved)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            _dte = null;
            _current = WorkspaceInfo.None;
            _searchCache.Clear();

            Changed?.Invoke(WorkspaceInfo.None);
            return VSConstants.S_OK;
        }

        /// <summary>Replaces the snapshot whole, clears results of the previous workspace and announces the change.</summary>
        private void Publish(WorkspaceInfo next)
        {
            _dte = null;
            _current = next;
            _searchCache.Clear();

            Changed?.Invoke(next);
        }
    }
}
