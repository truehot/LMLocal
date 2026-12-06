using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;

namespace LMLocal.Infrastructure.Security
{
    /// <summary>
    /// File lock next to settings.json that serializes API key writes between Visual Studio instances, because FileLockManager only works inside one process.
    /// </summary>
    internal sealed class ApiKeyFileLock
    {
        private const string LockFileName = "api-keys.lock";
        private const int RetryDelayMs = 50;
        private static readonly TimeSpan DefaultWaitTimeout = TimeSpan.FromSeconds(5);

        private readonly string _lockFilePath;
        private readonly TimeSpan _waitTimeout;

        public ApiKeyFileLock(string lockFilePath, TimeSpan? waitTimeout = null)
        {
            if (string.IsNullOrWhiteSpace(lockFilePath)) throw new ArgumentNullException(nameof(lockFilePath));
            _lockFilePath = lockFilePath;
            _waitTimeout = waitTimeout ?? DefaultWaitTimeout;
        }

        /// <summary>Folder that holds settings.json and the other configuration files.</summary>
        public static string ResolveSettingsFolder(ISettingsManager settingsManager)
        {
            if (settingsManager == null) throw new ArgumentNullException(nameof(settingsManager));

            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                string.IsNullOrWhiteSpace(settingsManager.LocalAppDataFolder) ? "LMLocalChat" : settingsManager.LocalAppDataFolder);
        }

        /// <summary>Path of settings.json described by the settings manager.</summary>
        public static string ResolveSettingsFilePath(ISettingsManager settingsManager)
        {
            string fileName = string.IsNullOrWhiteSpace(settingsManager?.LocalAppSettingFileName)
                ? "settings.json"
                : settingsManager.LocalAppSettingFileName;

            return Path.Combine(ResolveSettingsFolder(settingsManager), fileName);
        }

        /// <summary>Lock file in the folder of the given settings file.</summary>
        public static ApiKeyFileLock ForSettingsFile(string settingsFilePath)
        {
            if (string.IsNullOrWhiteSpace(settingsFilePath)) throw new ArgumentNullException(nameof(settingsFilePath));

            return new ApiKeyFileLock(Path.Combine(Path.GetDirectoryName(settingsFilePath) ?? string.Empty, LockFileName));
        }

        /// <summary>Lock file in the settings folder of the given settings manager.</summary>
        public static ApiKeyFileLock ForSettings(ISettingsManager settingsManager)
        {
            return ForSettingsFile(ResolveSettingsFilePath(settingsManager));
        }

        /// <summary>Opens the lock file exclusively, retrying for a few seconds; an IOException means another process keeps it and nothing may be written.</summary>
        public async Task<FileStream> AcquireAsync(CancellationToken cancellationToken = default)
        {
            var deadline = DateTime.UtcNow + _waitTimeout;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    string folder = Path.GetDirectoryName(_lockFilePath);
                    if (!string.IsNullOrEmpty(folder))
                        Directory.CreateDirectory(folder);

                    return new FileStream(_lockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException) when (DateTime.UtcNow < deadline)
                {
                }

                await Task.Delay(RetryDelayMs, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
