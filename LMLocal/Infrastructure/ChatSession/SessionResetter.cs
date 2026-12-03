using System;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Infrastructure.SubAgents;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Implementations;

namespace LMLocal.Infrastructure.ChatSession
{
    /// <summary>Resets the todo list and the search cache and reloads the SubAgents configuration, in that order.</summary>
    internal sealed class SessionResetter : ISessionResetter
    {
        private readonly ITodoTool _todoTool;
        private readonly ISearchResultCache _searchCache;
        private readonly ISubAgentsConfigManager _subAgentsConfigManager;

        public SessionResetter(
            ITodoTool todoTool,
            ISearchResultCache searchCache,
            ISubAgentsConfigManager subAgentsConfigManager)
        {
            _todoTool = todoTool ?? throw new ArgumentNullException(nameof(todoTool));
            _searchCache = searchCache ?? throw new ArgumentNullException(nameof(searchCache));
            _subAgentsConfigManager = subAgentsConfigManager ?? throw new ArgumentNullException(nameof(subAgentsConfigManager));
        }

        public async Task ResetForNewSessionAsync(CancellationToken cancellationToken)
        {
            _todoTool.Reset();
            _searchCache.Clear();
            await _subAgentsConfigManager.RefreshAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
