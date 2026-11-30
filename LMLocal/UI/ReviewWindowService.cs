using System;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using Microsoft.VisualStudio.Shell;

namespace LMLocal
{
    /// <summary>
    /// UI-layer implementation of <see cref="IReviewWindowService"/>.
    /// </summary>
    internal sealed class ReviewWindowService : IReviewWindowService
    {
        private static readonly object _syncLock = new object();
        private static IReviewWindowService _instance;

        private readonly AsyncPackage _package;

        private ReviewWindowService(AsyncPackage package)
        {
            _package = package ?? throw new ArgumentNullException(nameof(package));
        }

        /// <summary>
        /// The current instance.
        /// </summary>
        public static IReviewWindowService Instance =>
            _instance ?? throw new InvalidOperationException(
                "ReviewWindowService is not initialized. Call ReviewWindowService.Initialize(package) during package initialization.");

        /// <summary>
        /// Creates the singleton instance.
        /// </summary>
        public static void Initialize(AsyncPackage package)
        {
            if (package == null) throw new ArgumentNullException(nameof(package));

            lock (_syncLock)
            {
                if (_instance == null)
                    _instance = new ReviewWindowService(package);
            }
        }

        /// <summary>
        /// Drops the singleton instance. Called on package disposal.
        /// </summary>
        public static void Reset()
        {
            lock (_syncLock)
            {
                _instance = null;
            }
        }

        /// <inheritdoc />
        public async Task ShowAsync(bool changesOnly, string relativePath)
        {
            await _package.JoinableTaskFactory.SwitchToMainThreadAsync(_package.DisposalToken);
            var pane = await _package.ShowToolWindowAsync(typeof(ReviewWindow), 0, true, _package.DisposalToken);
            if (pane is ReviewWindow window)
                window.Open(changesOnly, relativePath);
        }
    }
}
