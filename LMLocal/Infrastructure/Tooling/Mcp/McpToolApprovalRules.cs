using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Application.Tool;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Tooling.Mcp.Abstractions;

namespace LMLocal.Infrastructure.Tooling.Mcp
{
    /// <summary>
    /// Approval rules of the MCP tools. The configuration file is read on every call, so a permission stored by a card (or
    /// edited by hand) applies to the next call without reconnecting the servers.
    /// </summary>
    internal sealed class McpToolApprovalRules : IToolApprovalRules
    {
        /// <summary>Permission value that lets a tool run without a card.</summary>
        internal const string AllowPermission = "allow";

        private readonly IMcpToolManager _toolManager;
        private readonly IMcpConfigManager _configManager;

        public McpToolApprovalRules(IMcpToolManager toolManager, IMcpConfigManager configManager)
        {
            _toolManager = toolManager ?? throw new ArgumentNullException(nameof(toolManager));
            _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
        }

        public async Task<ToolApprovalRequirement> GetRequirementAsync(string toolName, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(toolName) || !_toolManager.ToolExists(toolName))
                return ToolApprovalRequirement.NotRequired();

            McpDynamicTool tool;
            try
            {
                tool = _toolManager.GetTool(toolName);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn($"McpToolApprovalRules: cannot resolve the MCP tool '{toolName}'", ex);
                return ToolApprovalRequirement.NotRequired();
            }

            var requirement = new ToolApprovalRequirement
            {
                Required = true,
                ServerName = tool.GetServerId(),
                ToolName = tool.ServerToolName,
                Journal = ToolApprovalJournals.Mcp
            };

            McpConfigFile config = await _configManager.GetAsync(cancellationToken).ConfigureAwait(false);

            requirement.Mode = config?.McpApprovalMode ?? ToolApprovalModes.Ask;
            requirement.AllowedByConfig = IsAllowedByConfig(config, requirement.ServerName, requirement.ToolName);

            return requirement;
        }

        public Task SetAlwaysAllowAsync(ToolApprovalRequirement requirement, CancellationToken cancellationToken = default)
        {
            return _configManager.SetToolPermissionAsync(requirement.ServerName, requirement.ToolName, AllowPermission, cancellationToken);
        }

        /// <summary>
        /// True when the server block of the configuration carries the "allow" permission for this tool. The tool name is
        /// matched as the server publishes it, because the permission keys are literal.
        /// </summary>
        private static bool IsAllowedByConfig(McpConfigFile config, string serverName, string toolName)
        {
            if (config == null || string.IsNullOrEmpty(serverName) || string.IsNullOrEmpty(toolName))
                return false;

            try
            {
                McpServerConfig server = FindServer(config.GetServersConfig()?.Servers, serverName);

                if (server?.Permissions == null || !server.Permissions.TryGetValue(toolName, out string permission))
                    return false;

                return string.Equals(permission, AllowPermission, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("McpToolApprovalRules: cannot read the tool permissions of the MCP configuration", ex);
                return false;
            }
        }

        private static McpServerConfig FindServer(Dictionary<string, McpServerConfig> servers, string serverName)
        {
            if (servers == null)
                return null;

            if (servers.TryGetValue(serverName, out McpServerConfig server))
                return server;

            foreach (var entry in servers)
            {
                if (string.Equals(entry.Key, serverName, StringComparison.OrdinalIgnoreCase))
                    return entry.Value;
            }

            return null;
        }
    }
}
