using System.Threading.Tasks;

namespace LMLocal.Application.Abstractions.Ports
{
    /// <summary>
    /// Port for the combined review window: every pending change in one VS tab.
    /// </summary>
    public interface IReviewWindowService
    {
        /// <summary>
        /// Finds (or creates) the review window, shows it and rebuilds it from the pending changes.
        /// </summary>
        /// <param name="changesOnly">True to collapse unchanged lines, false to show the files in full.</param>
        /// <param name="relativePath">One changed file to show without the files panel; null for all pending changes.</param>
        Task ShowAsync(bool changesOnly, string relativePath);
    }
}
