using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Persistence;
using LMLocal.Application.Abstractions.Ports;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;


namespace LMLocal.Infrastructure.Tooling.Mcp
{
    /// <summary>
    /// Manager for MCP (Model Context Protocol) configurations stored in a local JSON file.
    /// </summary>
    internal interface IMcpConfigManager
    {
        Task<McpConfigFile> GetAsync(CancellationToken cancellationToken = default);
        Task UpdateAsync(McpConfigFile config, CancellationToken cancellationToken = default);
        Task SetToolPermissionAsync(string serverName, string toolName, string permission, CancellationToken cancellationToken = default);
    }

    internal class McpConfigManager : IMcpConfigManager
    {
        private readonly string _filePath;
        private readonly IFileSystem _fileSystem;
        private readonly ISettingsManager _settingsManager;
        private readonly SemaphoreSlim _fileLock = new SemaphoreSlim(1, 1);

        public McpConfigManager(IFileSystem fileSystem, ISettingsManager settingsManager)
        {
            _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));

            var filePath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    _settingsManager?.LocalAppDataFolder,
                    _settingsManager?.LocalAppMcpFileName
                );

            _fileSystem.ValidateFilePath(filePath);
            _fileSystem.EnsureDirectoryExistsForFile(filePath);
            _filePath = filePath;
        }

        public async Task<McpConfigFile> GetAsync(CancellationToken cancellationToken = default)
        {
            await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                // A new installation starts by asking: the dialog shows "Ask every time" from the first open.
                if (!_fileSystem.FileExists(_filePath))
                    return new McpConfigFile { McpApprovalMode = McpApprovalModes.Ask };

                var fileContent = await _fileSystem.ReadAllTextAsync(_filePath, cancellationToken).ConfigureAwait(false);

                try
                {
                    var configFile = fileContent.FromJson<McpConfigFile>() ?? new McpConfigFile();
                    configFile.McpApprovalMode = ResolveApprovalMode(fileContent, configFile.McpApprovalMode);
                    return configFile;
                }
                catch (Exception ex)
                {
                    InternalLogger.Error("Error parsing MCP config", ex);
                    return new McpConfigFile { McpApprovalMode = McpApprovalModes.Ask };
                }
            }
            catch (Exception ex)
            {
                InternalLogger.Error("Error reading MCP config file", ex);
                return new McpConfigFile { McpApprovalMode = McpApprovalModes.Ask };
            }
            finally
            {
                _fileLock.Release();
            }
        }

        public async Task UpdateAsync(McpConfigFile config, CancellationToken cancellationToken = default)
        {
            if (config == null)
                config = new McpConfigFile();

            try
            {
                var serversConfig = config.GetServersConfig();
                if (serversConfig?.Servers != null)
                {
                    foreach (var kvp in serversConfig.Servers)
                    {
                        var validationError = kvp.Value.Validate();
                        if (!string.IsNullOrEmpty(validationError))
                        {
                            throw new InvalidOperationException(
                                $"Invalid server configuration for '{kvp.Key}': {validationError}"
                            );
                        }
                    }
                }
            }
            catch (Exception ex) when (!(ex is InvalidOperationException))
            {
                throw new InvalidOperationException($"Failed to validate MCP configuration: {ex.Message}", ex);
            }

            var json = config.ToJson();
            byte[] data = Encoding.UTF8.GetBytes(json);

            await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await _fileSystem.WriteAllBytesAsync(_filePath, data, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _fileLock.Release();
            }
        }

        /// <summary>
        /// Changes one tool permission of one server. The file is read, the single key is changed and the file is written
        /// back under the same lock, so a Save of the dialog running at the same time cannot overwrite the value with the
        /// snapshot it read before. Nothing is written when the file or the server is gone.
        /// </summary>
        public async Task SetToolPermissionAsync(
            string serverName,
            string toolName,
            string permission,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(serverName) || string.IsNullOrWhiteSpace(toolName))
                return;

            await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (!_fileSystem.FileExists(_filePath))
                    return;

                string fileContent = await _fileSystem.ReadAllTextAsync(_filePath, cancellationToken).ConfigureAwait(false);
                McpConfigFile config = fileContent.FromJson<McpConfigFile>();

                if (config == null || string.IsNullOrWhiteSpace(config.McpServersJson))
                    return;

                string serversJson = WithToolPermission(config.McpServersJson, serverName, toolName, permission);

                if (serversJson == null)
                    return;

                config.McpServersJson = serversJson;
                config.McpApprovalMode = ResolveApprovalMode(fileContent, config.McpApprovalMode);

                byte[] data = Encoding.UTF8.GetBytes(config.ToJson());

                await _fileSystem.WriteAllBytesAsync(_filePath, data, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _fileLock.Release();
            }
        }

        /// <summary>
        /// Mode of a configuration file that exists. A file without the value predates the setting, when every tool ran
        /// without a card, so it keeps that behaviour; an unreadable or unknown value falls back to asking.
        /// </summary>
        private static string ResolveApprovalMode(string fileContent, string mode)
        {
            JObject root;

            try
            {
                root = JObject.Parse(fileContent);
            }
            catch (JsonException)
            {
                return McpApprovalModes.Ask;
            }

            JProperty property = root.Property("McpApprovalMode", StringComparison.OrdinalIgnoreCase);

            if (property == null || property.Value == null || property.Value.Type == JTokenType.Null)
                return McpApprovalModes.Allow;

            return McpApprovalModes.Normalize(mode);
        }

        /// <summary>
        /// The server list with one tool permission set, or null when the server is not in it. Every other value of the list
        /// is kept as it was, so the write touches one key of one server. The formatting of the list is preserved.
        /// </summary>
        private static string WithToolPermission(string serversJson, string serverName, string toolName, string permission)
        {
            JObject servers = JObject.Parse(serversJson);

            JObject serverMap = (servers.Property("mcpServers", StringComparison.OrdinalIgnoreCase)?.Value as JObject)
                ?? (servers.Property("servers", StringComparison.OrdinalIgnoreCase)?.Value as JObject);

            JObject server = serverMap?.Property(serverName, StringComparison.OrdinalIgnoreCase)?.Value as JObject;

            if (server == null)
                return null;

            JObject permissions = server.Property("permissions", StringComparison.OrdinalIgnoreCase)?.Value as JObject;

            if (permissions == null)
            {
                permissions = new JObject();
                server["permissions"] = permissions;
            }

            JProperty existing = permissions.Property(toolName, StringComparison.OrdinalIgnoreCase);

            if (existing != null)
                existing.Value = permission;
            else
                permissions[toolName] = permission;

            Formatting formatting = serversJson.IndexOf('\n') >= 0 ? Formatting.Indented : Formatting.None;

            return servers.ToString(formatting);
        }
    }
}
