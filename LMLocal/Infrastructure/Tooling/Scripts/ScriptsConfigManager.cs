using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Persistence;

namespace LMLocal.Infrastructure.Tooling.Scripts
{
    /// <summary>
    /// Access to <c>scripts.json</c>: the enable switch, the approval mode and the limits of a script run.
    /// </summary>
    internal interface IScriptsConfigManager
    {
        /// <summary>Reads the file; a missing or unreadable file yields the defaults, with the scripts switched off.</summary>
        Task<ScriptsConfigFile> GetAsync(CancellationToken cancellationToken = default);

        /// <summary>Checks and writes the whole file.</summary>
        Task UpdateAsync(ScriptsConfigFile config, CancellationToken cancellationToken = default);

        /// <summary>Stores the approval mode of a card's "always allow" without touching the rest of the file.</summary>
        Task SetApprovalModeAsync(string mode, CancellationToken cancellationToken = default);

        /// <summary>Turns the scripts on or off without touching the rest of the file.</summary>
        Task SetEnabledAsync(bool enabled, CancellationToken cancellationToken = default);

        /// <summary>
        /// The last read or written configuration, read synchronously on first use: the tool list and the tool timeout are
        /// asked for without <c>await</c>.
        /// </summary>
        ScriptsConfigFile Current { get; }

        /// <summary><c>%LOCALAPPDATA%\LMLocalChat</c>: the parent of <c>scripts.json</c> and of the scratch folders.</summary>
        string ChatFolder { get; }
    }

    internal sealed class ScriptsConfigManager : IScriptsConfigManager
    {
        private readonly string _filePath;
        private readonly string _chatFolder;
        private readonly IFileSystem _fileSystem;
        private readonly SemaphoreSlim _fileLock = new SemaphoreSlim(1, 1);
        private volatile ScriptsConfigFile _current;

        public ScriptsConfigManager(IFileSystem fileSystem, ISettingsManager settingsManager)
        {
            _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
            if (settingsManager == null)
                throw new ArgumentNullException(nameof(settingsManager));

            _chatFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                settingsManager.LocalAppDataFolder ?? "LMLocalChat");

            string filePath = Path.Combine(_chatFolder, ScriptsConfigFile.FileName);

            _fileSystem.ValidateFilePath(filePath);
            _fileSystem.EnsureDirectoryExistsForFile(filePath);
            _filePath = filePath;
        }

        /// <summary>Path of <c>scripts.json</c>.</summary>
        public string FilePath => _filePath;

        public string ChatFolder => _chatFolder;

        public ScriptsConfigFile Current
        {
            get
            {
                ScriptsConfigFile current = _current;
                if (current != null)
                    return current;

                current = ReadSync();
                _current = current;
                return current;
            }
        }

        public async Task<ScriptsConfigFile> GetAsync(CancellationToken cancellationToken = default)
        {
            await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ScriptsConfigFile config = await ReadAsync(cancellationToken).ConfigureAwait(false);
                _current = config;
                return config;
            }
            finally
            {
                _fileLock.Release();
            }
        }

        public async Task UpdateAsync(ScriptsConfigFile config, CancellationToken cancellationToken = default)
        {
            if (config == null)
                config = ScriptsConfigFile.CreateDefault();

            config.Normalize();

            string problem = config.Validate(_chatFolder);
            if (problem != null)
                throw new InvalidOperationException(problem);

            await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await ConfigFileWriter.WriteAllTextAsync(_fileSystem, _filePath, config.ToJsonIndented(), cancellationToken, content => content.FromJson<ScriptsConfigFile>()).ConfigureAwait(false);
                _current = config;
            }
            finally
            {
                _fileLock.Release();
            }
        }

        public Task SetApprovalModeAsync(string mode, CancellationToken cancellationToken = default)
        {
            return ChangeAsync(config => config.ApprovalMode = ToolApprovalModes.Normalize(mode), cancellationToken);
        }

        public Task SetEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
        {
            return ChangeAsync(config => config.EnableScripts = enabled, cancellationToken);
        }

        /// <summary>
        /// Reads the file, changes one value and writes it back under the same lock, so a save of the dialog that runs at the
        /// same time cannot overwrite the value with the snapshot it read before.
        /// </summary>
        private async Task ChangeAsync(Action<ScriptsConfigFile> change, CancellationToken cancellationToken)
        {
            await _fileLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                ScriptsConfigFile config = await ReadAsync(cancellationToken).ConfigureAwait(false);
                change(config);

                await ConfigFileWriter.WriteAllTextAsync(_fileSystem, _filePath, config.ToJsonIndented(), cancellationToken, content => content.FromJson<ScriptsConfigFile>()).ConfigureAwait(false);
                _current = config;
            }
            finally
            {
                _fileLock.Release();
            }
        }

        private async Task<ScriptsConfigFile> ReadAsync(CancellationToken cancellationToken)
        {
            if (!_fileSystem.FileExists(_filePath))
                return ScriptsConfigFile.CreateDefault();

            try
            {
                return Parse(await _fileSystem.ReadAllTextAsync(_filePath, cancellationToken).ConfigureAwait(false));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("Failed to read scripts.json; the scripts stay off.", ex);
                return ScriptsConfigFile.CreateDefault();
            }
        }

        private ScriptsConfigFile ReadSync()
        {
            if (!_fileSystem.FileExists(_filePath))
                return ScriptsConfigFile.CreateDefault();

            try
            {
                return Parse(_fileSystem.ReadAllText(_filePath));
            }
            catch (Exception ex)
            {
                InternalLogger.Error("Failed to read scripts.json; the scripts stay off.", ex);
                return ScriptsConfigFile.CreateDefault();
            }
        }

        /// <summary>The file as written, without the folders a hand edit could have pointed at the keys of <c>LMLocalChat</c>.</summary>
        private ScriptsConfigFile Parse(string content)
        {
            if (string.IsNullOrWhiteSpace(content))
                return ScriptsConfigFile.CreateDefault();

            ScriptsConfigFile config = content.FromJson<ScriptsConfigFile>();
            if (config == null)
                return ScriptsConfigFile.CreateDefault();

            config.Normalize();

            foreach (string problem in config.RemoveUnsafe(_chatFolder))
                InternalLogger.Warn("scripts.json: ignored, " + problem);

            return config;
        }
    }
}
