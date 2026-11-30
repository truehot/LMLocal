using System;
using System.ComponentModel.DataAnnotations;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Persistence;

namespace LMLocal.Infrastructure.Settings
{
    internal class SettingsManager : ISettingsManager, IDisposable
    {
        private readonly string _filePath;
        private readonly IFileSystem _fileSystem;
        private AppSettings _cachedSettings;
        private readonly object _lock = new object();
        private bool _isLoaded;
        private readonly SemaphoreSlim _saveSemaphore = new SemaphoreSlim(1, 1);
        private bool _disposed;

        // Default configuration constants
        private const string DefaultApplicationName = "LMLocalChat";
        private const string DefaultSettingsFileName = "settings.json";
        private const string DefaultLocalAppDataFolder = "LMLocalChat";
        private const string DefaultLocalAppSettingFileName = "settings.json";
        private const string DefaultLocalAppInstructionsFileName = "instructions.json";
        private const string DefaultLocalSnapshotsFileName = "manifest.json";
        private const string DefaultLocalAppMcpFileName = "mcp.json";
        private const string DefaultWebViewUserDataFolder = "WebViewData";
        private const string DefaultChatHistoryFolder = "ChatHistory";
        private const string DefaultSnapshotFolder = "Snapshots";
        private const string DefaultChatHistoryLabel = "log";
        private const string DefaultHtmlResourcePath = "Resources/app.html";
        private const string DefaultVirtualHostName = "app.local";
        private const string DefaultSystemPrompt = "You are an expert Senior Software Engineer and Architect. You are integrated as a plugin into Visual Studio. Calls in a single response execute sequentially in the order written. Always batch every call with known arguments into a single response — multiple reads/searches, bottom-up edits to the same file from one read, and edits followed by the build that checks them. Wait for a new turn only when a call needs the output of an earlier one.";
        private const string DefaultAssistantPlacehoder = "The previous response was interrupted.";
        private const string DefaultUserAgent = "LMLocalChat/1.0";
        private const int DefaultBatchIntervalMs = 100;
        private const int DefaultWindowSeconds = 5;
        private const int DefaultRequestTimeoutSeconds = 105;

        private const string ToolCallsDisplayFlat = "flat";
        private const string ToolCallsDisplayExpanded = "expanded";
        private const string ToolCallsDisplayCollapsed = "collapsed";

        public event Action<AppSettings> SettingsChanged;

        public SettingsManager()
            : this(
                  Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    DefaultLocalAppDataFolder,
                    DefaultLocalAppSettingFileName
                  ),
                  null
              )
        {
        }

        public SettingsManager(string filePath)
            : this(filePath, null)
        {
        }

        public SettingsManager(string filePath, IFileSystem fileSystem)
        {
            _fileSystem = fileSystem ?? new DefaultFileSystem();
            _fileSystem.ValidateFilePath(filePath);
            _fileSystem.EnsureDirectoryExistsForFile(filePath);
            _filePath = filePath;
        }

        /// <summary>
        /// Gets the current application settings.
        /// </summary>
        public AppSettings Current
        {
            get
            {
                ThrowIfDisposed();
                if (!_isLoaded)
                    throw new InvalidOperationException("Settings not loaded. Call LoadAsync first.");
                return _cachedSettings;
            }
        }

        /// <summary>
        /// Default configuration values (implementing default constants).
        /// </summary>
        public string ApplicationName => DefaultApplicationName;
        public string SettingsFileName => DefaultSettingsFileName;
        public string LocalAppDataFolder => DefaultLocalAppDataFolder;
        public string LocalAppSettingFileName => DefaultLocalAppSettingFileName;
        public string LocalSnapshotsFileName => DefaultLocalSnapshotsFileName;
        public string LocalAppInstructionsFileName => DefaultLocalAppInstructionsFileName;
        public string LocalAppMcpFileName => DefaultLocalAppMcpFileName;
        public string WebViewUserDataFolder => DefaultWebViewUserDataFolder;
        public string ChatHistoryFolder => DefaultChatHistoryFolder;
        public string SnapshotFolder => DefaultSnapshotFolder;
        public string ChatHistoryFileLabel => DefaultChatHistoryLabel;
        public string HtmlResourcePath => DefaultHtmlResourcePath;
        public string VirtualHostName => DefaultVirtualHostName;
        public string SystemPrompt => DefaultSystemPrompt;
        public string AssistantPlaceholder => DefaultAssistantPlacehoder;
        public string UserAgent => DefaultUserAgent;
        public int BatchIntervalMs => DefaultBatchIntervalMs;
        public int WindowSeconds => DefaultWindowSeconds;
        public int RequestTimeoutSeconds => DefaultRequestTimeoutSeconds;

        public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            if (settings == null) throw new ArgumentNullException(nameof(settings));

            EnsureValidSettings(settings);

            if (!TryValidateSettings(settings, out var _errors))
            {
                var msg = "Settings validation failed: " + string.Join("; ", _errors);
                InternalLogger.Error(msg);
                throw new ValidationException(msg);
            }

            await _saveSemaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
            string tempPath = null;
            try
            {
                string json = settings.ToJsonIndented();
                tempPath = _filePath + ".tmp";
                byte[] data = Encoding.UTF8.GetBytes(json);

                await _fileSystem.WriteAllBytesAsync(tempPath, data, cancellationToken).ConfigureAwait(false);

                bool replaced = false;
                if (_fileSystem.FileExists(_filePath))
                {
                    try
                    {
                        _fileSystem.Replace(tempPath, _filePath);
                        replaced = true;
                    }
                    catch (Exception ex)
                    {
                        InternalLogger.Error("Replace failed, will attempt backup-and-move.", ex);
                    }
                }

                if (!replaced)
                {
                    string backupPath = _filePath + ".bak";
                    bool hasBackup = false;
                    try
                    {
                        if (_fileSystem.FileExists(_filePath))
                        {
                            _fileSystem.Move(_filePath, backupPath);
                            hasBackup = true;
                        }

                        _fileSystem.Move(tempPath, _filePath);

                        if (hasBackup)
                        {
                            try { _fileSystem.Delete(backupPath); }
                            catch (Exception ex) { InternalLogger.Error("Failed to delete backup file.", ex); }
                        }
                    }
                    catch (Exception ex)
                    {
                        InternalLogger.Error("Fallback backup-and-move failed while saving settings.", ex);

                        try
                        {
                            if (_fileSystem.FileExists(backupPath) && !_fileSystem.FileExists(_filePath))
                            {
                                _fileSystem.Move(backupPath, _filePath);
                            }
                        }
                        catch (Exception ex2)
                        {
                            InternalLogger.Error("Failed to restore backup after failed save.", ex2);
                        }

                        throw;
                    }
                }

                AppSettings previous;
                lock (_lock)
                {
                    previous = _cachedSettings;
                    _cachedSettings = settings;
                    _isLoaded = true;
                }

                if (!Equals(previous, settings))
                {
                    SettingsChanged?.Invoke(settings);
                }

                InternalLogger.Debug("Settings saved successfully.");
            }
            finally
            {
                try { if (!string.IsNullOrEmpty(tempPath) && _fileSystem.FileExists(tempPath)) _fileSystem.Delete(tempPath); } catch { }
                _saveSemaphore.Release();
            }
        }

        /// <summary>
        /// Updates only the AI Tools settings (EnableAiTools / EnableAiWriteTools).
        /// Mode values: "none" (tools disabled), "readonly" (read access), "readwrite" (full access).
        /// Any unrecognized mode is treated as "none".
        /// </summary>
        public async Task SetAiToolsModeAsync(string mode, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            if (string.IsNullOrWhiteSpace(mode))
                throw new ArgumentException("Mode cannot be null or empty.", nameof(mode));

            var current = _cachedSettings ?? await LoadAsync(cancellationToken).ConfigureAwait(false);

            var updated = current.ToJson().FromJson<AppSettings>();

            switch (mode.ToLowerInvariant())
            {
                case "readwrite":
                    updated.EnableAiTools = true;
                    updated.EnableAiWriteTools = true;
                    break;
                case "readonly":
                    updated.EnableAiTools = true;
                    updated.EnableAiWriteTools = false;
                    break;
                default:
                    updated.EnableAiTools = false;
                    updated.EnableAiWriteTools = false;
                    break;
            }

            await SaveAsync(updated, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Updates only the Sub Agents setting (EnableSubAgents).
        /// </summary>
        public async Task SetSubAgentsEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            var current = _cachedSettings ?? await LoadAsync(cancellationToken).ConfigureAwait(false);

            var updated = current.ToJson().FromJson<AppSettings>();
            updated.EnableSubAgents = enabled;

            await SaveAsync(updated, cancellationToken).ConfigureAwait(false);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _saveSemaphore?.Dispose(); } catch { }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(SettingsManager));
        }


        public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
        {
            ThrowIfDisposed();

            try
            {
                var (previous, loaded) = await ReadAndUpdateCacheAsync(cancellationToken).ConfigureAwait(false);

                if (!Equals(previous, loaded))
                {
                    SettingsChanged?.Invoke(loaded);
                }

                return loaded;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("Failed to read settings file during LoadAsync; falling back to defaults.", ex);
                lock (_lock)
                {
                    _cachedSettings = new AppSettings();
                    _isLoaded = true;
                }
                SettingsChanged?.Invoke(_cachedSettings);
                return _cachedSettings;
            }
        }

        private async Task<(AppSettings previous, AppSettings loaded)> ReadAndUpdateCacheAsync(CancellationToken cancellationToken)
        {
            AppSettings previous = null;
            AppSettings loaded;

            var snapshot = _cachedSettings;

            if (!_fileSystem.FileExists(_filePath))
            {
                loaded = new AppSettings();
            }
            else
            {
                try
                {
                    var content = await _fileSystem.ReadAllTextAsync(_filePath, cancellationToken).ConfigureAwait(false);
                    loaded = DeserializeAndValidate(content);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    InternalLogger.Error("Failed to read or deserialize settings file; falling back to defaults.", ex);
                    loaded = new AppSettings();
                }
            }

            lock (_lock)
            {
                previous = _cachedSettings;

                if (!ReferenceEquals(previous, snapshot))
                {
                    loaded = previous;
                }
                else
                {
                    _cachedSettings = loaded;
                    _isLoaded = true;
                }
            }

            return (previous, loaded);
        }

        private AppSettings DeserializeAndValidate(string content)
        {
            if (string.IsNullOrEmpty(content)) return new AppSettings();

            try
            {
                var loaded = content.FromJson<AppSettings>();
                if (loaded == null) return new AppSettings();

                EnsureValidSettings(loaded);

                if (!TryValidateSettings(loaded, out var _errors))
                {
                    InternalLogger.Error("Settings validation failed during load; falling back to defaults: " + string.Join("; ", _errors));
                    return new AppSettings();
                }

                return loaded;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("Failed to deserialize settings content; falling back to defaults.", ex);
                return new AppSettings();
            }
        }

        /// <summary>
        /// Normalizes the values a settings file (or the webview payload) may carry in an unusable form.
        /// </summary>
        private static void EnsureValidSettings(AppSettings settings)
        {
            if (settings == null) return;

            if (!Enum.IsDefined(typeof(AppTheme), settings.Theme))
            {
                settings.Theme = AppTheme.Dark;
            }

            settings.ToolCallsDisplay = NormalizeToolCallsDisplay(settings.ToolCallsDisplay, settings.CollapseToolCalls);
            settings.ProjectInstructions = ProjectInstructionsMode.Normalize(settings.ProjectInstructions);
            settings.ReviewMode = ReviewModes.Normalize(settings.ReviewMode);

            settings.CollapseToolCalls = !string.Equals(settings.ToolCallsDisplay, ToolCallsDisplayFlat, StringComparison.Ordinal);
        }

        /// <summary>
        /// Returns one of the known display modes.
        /// </summary>
        private static string NormalizeToolCallsDisplay(string value, bool collapseToolCalls)
        {
            string mode = value?.Trim().ToLowerInvariant();

            if (string.Equals(mode, ToolCallsDisplayFlat, StringComparison.Ordinal) ||
                string.Equals(mode, ToolCallsDisplayExpanded, StringComparison.Ordinal) ||
                string.Equals(mode, ToolCallsDisplayCollapsed, StringComparison.Ordinal))
            {
                return mode;
            }

            return collapseToolCalls ? ToolCallsDisplayExpanded : ToolCallsDisplayFlat;
        }

        private bool TryValidateSettings(AppSettings settings, out System.Collections.Generic.List<string> errors)
        {
            errors = new System.Collections.Generic.List<string>();
            if (settings == null)
            {
                errors.Add("Settings instance is null.");
                return false;
            }

            var context = new ValidationContext(settings);
            var results = new System.Collections.Generic.List<ValidationResult>();
            bool valid = Validator.TryValidateObject(settings, context, results, validateAllProperties: true);

            foreach (var r in results)
            {
                if (!string.IsNullOrEmpty(r.ErrorMessage)) errors.Add(r.ErrorMessage);
            }

            return valid && errors.Count == 0;
        }
    }
}
