using EnvDTE;
using EnvDTE80;
using LMLocal.Core.Common;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using System;
using System.Threading.Tasks;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common
{
    /// <summary>
    /// Provides read-only access to VS solution information.
    /// </summary>
    internal interface IVsDependencies
    {
        bool IsSolutionOpen { get; }

        event Action SolutionOpened;

        /// <summary>
        /// Raised once the solution is really closed, so a close cancelled in OnQueryCloseSolution never raises it.
        /// </summary>
        event Action SolutionClosed;

        /// <summary>
        /// Gets the cached solution directory.
        /// </summary>
        string GetSolutionDirectory();

        /// <summary>
        /// Gets the cached solution file.
        /// </summary>
        string GetSolutionFile();

        /// <summary>
        /// Gets the Visual Studio installation and hive of this window, read once on the UI thread at initialization; empty when the shell did not provide it.
        /// </summary>
        string GetVsKey();

        /// <summary>
        /// Raised after a solution was opened (true) or closed (false), once the change can no longer be cancelled.
        /// </summary>
        event Action<bool> SolutionChanged;

        /// <summary>
        /// Gets the cached IVsSolution instance.
        /// </summary>
        IVsSolution GetSolution();

        /// <summary>
        /// Gets the cached DTE2 instance (EnvDTE automation model).
        /// Must be called on UI thread.
        /// </summary>
        DTE2 GetDTE();


        /// <summary>
        /// Initializes solution information on UI thread.
        /// </summary>
        Task InitializeAsync();

    }

    internal class VsDependencies : IVsDependencies, IVsSolutionEvents
    {
        private string _solutionDirectory;
        private string _solutionFile;
        private string _vsKey;
        private IVsSolution _solution;
        private bool _initialized;
        private uint _solutionEventsCookie;
        private readonly ISearchResultCache _searchCache;
        private DTE2 _dte;


        public event Action SolutionOpened;
        public event Action SolutionClosed;
        public event Action<bool> SolutionChanged;

        public VsDependencies(ISearchResultCache searchCache)
        {
            _searchCache = searchCache ?? throw new ArgumentNullException(nameof(searchCache));
        }

        public bool IsSolutionOpen
        {
            get
            {
                return !string.IsNullOrEmpty(_solutionDirectory) && _solution != null;
            }
        }

        public string GetSolutionDirectory()
        {
            return _solutionDirectory;
        }

        public string GetSolutionFile()
        {
            return _solutionFile;
        }

        public string GetVsKey()
        {
            return _vsKey ?? string.Empty;
        }

        public IVsSolution GetSolution()
        {
            return _solution;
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
                    if (_solution.GetSolutionInfo(out string solutionDirectory, out string solutionFile, out _) == VSConstants.S_OK)
                    {
                        _solutionDirectory = solutionDirectory?.TrimEnd('\\');
                        _solutionFile = solutionFile;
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

        public void Uninitialize()
        {
            Microsoft.VisualStudio.Shell.ThreadHelper.ThrowIfNotOnUIThread();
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

            if (_solution != null)
            {
                if (_solution.GetSolutionInfo(out string solutionDirectory, out string solutionFile, out _) == VSConstants.S_OK)
                {
                    _solutionDirectory = solutionDirectory?.TrimEnd('\\');
                    _solutionFile = solutionFile;
                }
            }
            _dte = null;
            _searchCache.Clear();
            SolutionOpened?.Invoke();
            SolutionChanged?.Invoke(true);
            return VSConstants.S_OK;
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

        public int OnAfterCloseSolution(object pUnkReserved)
        {
            ThreadHelper.ThrowIfNotOnUIThread();

            _solution = null;
            _solutionDirectory = null;
            _solutionFile = null;
            _dte = null;
            _searchCache.Clear();

            SolutionClosed?.Invoke();
            SolutionChanged?.Invoke(false);
            return VSConstants.S_OK;
        }

    }
}
