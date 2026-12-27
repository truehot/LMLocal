using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;

namespace LMLocal.Infrastructure.Tooling.Scripts
{
    /// <summary>
    /// The checks before the card of every tool that has one: the first check that knows the tool answers for it, and a tool none of them knows needs no check.
    /// </summary>
    internal sealed class CompositeToolPreflight : IToolPreflight
    {
        private readonly IReadOnlyList<IToolPreflight> _checks;

        public CompositeToolPreflight(params IToolPreflight[] checks)
        {
            if (checks == null || checks.Length == 0)
                throw new ArgumentException("At least one preflight check is required.", nameof(checks));

            foreach (IToolPreflight check in checks)
            {
                if (check == null)
                    throw new ArgumentException("A preflight check cannot be null.", nameof(checks));
            }

            _checks = checks;
        }

        public async Task<ToolPreflightResult> CheckAsync(string toolName, string argumentsJson, CancellationToken cancellationToken)
        {
            foreach (IToolPreflight check in _checks)
            {
                ToolPreflightResult result = await check.CheckAsync(toolName, argumentsJson, cancellationToken).ConfigureAwait(false);
                if (result != null)
                    return result;
            }

            return null;
        }
    }
}
