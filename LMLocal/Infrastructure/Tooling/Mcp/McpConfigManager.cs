using System;
using System.Collections.Generic;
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
                    return new McpConfigFile { McpApprovalMode = ToolApprovalModes.Ask };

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
                    return new McpConfigFile { McpApprovalMode = ToolApprovalModes.Ask };
                }
            }
            catch (Exception ex)
            {
                InternalLogger.Error("Error reading MCP config file", ex);
                return new McpConfigFile { McpApprovalMode = ToolApprovalModes.Ask };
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
                // With MCP off no server is connected, so a bad list must not stop the user from switching it off.
                var serversConfig = config.EnableMcp ? config.GetServersConfig() : null;
                if (serversConfig?.Servers != null)
                {
                    IReadOnlyList<string> conflicts = serversConfig.FindConflictingServerNames();
                    if (conflicts.Count > 0)
                    {
                        throw new InvalidOperationException(
                            $"Server name '{conflicts[0]}' differs from another one only in letter case. Rename one of them."
                        );
                    }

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

            await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await ConfigFileWriter.WriteAllTextAsync(_fileSystem, _filePath, json, cancellationToken, content => content.FromJson<McpConfigFile>()).ConfigureAwait(false);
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

                await ConfigFileWriter.WriteAllTextAsync(_fileSystem, _filePath, config.ToJson(), cancellationToken).ConfigureAwait(false);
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
                return ToolApprovalModes.Ask;
            }

            JProperty property = root.Property("McpApprovalMode", StringComparison.OrdinalIgnoreCase);

            if (property == null || property.Value == null || property.Value.Type == JTokenType.Null)
                return ToolApprovalModes.Allow;

            return ToolApprovalModes.Normalize(mode);
        }

        /// <summary>
        /// The server list with one tool permission set, or null when the server is not in it. Every other value of the list
        /// is kept as it was, so the write touches one key of one server; the key is matched with case, because a server may
        /// have tools that differ only in case. Of servers that differ only in case, Property takes the exact name first.
        /// The formatting of the list is preserved.
        /// </summary>
        private static string WithToolPermission(string serversJson, string serverName, string toolName, string permission)
        {
            JObject servers = ParseServerList(serversJson);

            JObject serverMap = (servers.Property("mcpServers", StringComparison.OrdinalIgnoreCase)?.Value as JObject)
                ?? (servers.Property("servers", StringComparison.OrdinalIgnoreCase)?.Value as JObject);

            if (!(serverMap?.Property(serverName, StringComparison.OrdinalIgnoreCase)?.Value is JObject server))
                return null;

            if (!(server.Property("permissions", StringComparison.OrdinalIgnoreCase)?.Value is JObject permissions))
            {
                permissions = new JObject();
                server["permissions"] = permissions;
            }

            permissions[toolName] = permission;

            Formatting formatting = serversJson.IndexOf('\n') >= 0 ? Formatting.Indented : Formatting.None;

            return servers.ToString(formatting);
        }

        /// <summary>Reads the list like JObject.Parse, comments included, except that a string shaped like a date stays the same string.</summary>
        private static JObject ParseServerList(string serversJson)
        {
            using (var reader = new JsonTextReader(new StringReader(serversJson)) { DateParseHandling = DateParseHandling.None })
            {
                JObject servers = JObject.Load(reader);

                while (reader.Read())
                {
                }

                return servers;
            }
        }
    }
}
