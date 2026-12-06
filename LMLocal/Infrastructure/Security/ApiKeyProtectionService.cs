using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;

namespace LMLocal.Infrastructure.Security
{
    /// <summary>
    /// Switches the API key storage mode and reports the files that do not match it.
    /// </summary>
    internal interface IApiKeyProtectionService
    {
        /// <summary>Encrypts or decrypts the keys of every configuration file; when one of them fails, all files return to the previous mode.</summary>
        Task<ApiKeyProtectionResult> SetModeAsync(bool protect, CancellationToken cancellationToken = default);

        /// <summary>Mode stored on disk and the files that do not match it.</summary>
        Task<ApiKeyProtectionStatus> GetStatusAsync(CancellationToken cancellationToken = default);
    }

    internal sealed class ApiKeyProtectionService : IApiKeyProtectionService
    {
        private const string LockBusyMessage = "Another Visual Studio instance is changing the API key settings. Try again.";
        private const string NotChangedMessage = "API key storage was not changed: ";

        private readonly ApiKeyFileLock _fileLock;
        private readonly IApiKeyFile _settingsFile;
        private readonly IReadOnlyList<IApiKeyFile> _files;

        public ApiKeyProtectionService(ApiKeyFileLock fileLock, IApiKeyFile settingsFile, params IApiKeyFile[] otherFiles)
        {
            _fileLock = fileLock ?? throw new ArgumentNullException(nameof(fileLock));
            _settingsFile = settingsFile ?? throw new ArgumentNullException(nameof(settingsFile));

            var files = new List<IApiKeyFile> { settingsFile };
            if (otherFiles != null)
                files.AddRange(otherFiles.Where(file => file != null));

            _files = files;
        }

        public async Task<ApiKeyProtectionResult> SetModeAsync(bool protect, CancellationToken cancellationToken = default)
        {
            FileStream keyLock;
            try
            {
                keyLock = await _fileLock.AcquireAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                InternalLogger.Error("The API key lock is held by another process.", ex);
                return new ApiKeyProtectionResult
                {
                    Success = false,
                    Error = LockBusyMessage,
                    Status = await GetStatusAsync(cancellationToken).ConfigureAwait(false)
                };
            }

            using (keyLock)
            {
                ApiKeyProtectionStatus before = await GetStatusAsync(cancellationToken).ConfigureAwait(false);
                string problem = FindUnusableFile(before);
                if (problem != null)
                    return new ApiKeyProtectionResult { Success = false, Error = NotChangedMessage + problem, Status = before };

                var converted = new List<IApiKeyFile>();
                foreach (IApiKeyFile file in _files)
                {
                    problem = await TryRewriteAsync(file, protect).ConfigureAwait(false);
                    if (problem != null)
                        break;

                    converted.Add(file);
                }

                ApiKeyProtectionStatus status = await GetStatusAsync(CancellationToken.None).ConfigureAwait(false);
                problem = problem ?? FindProblem(status);
                if (problem == null)
                    return new ApiKeyProtectionResult { Success = true, Status = status };

                string rollbackProblem = await RollBackAsync(converted, before.Protected).ConfigureAwait(false);

                return new ApiKeyProtectionResult
                {
                    Success = false,
                    Error = rollbackProblem == null
                        ? NotChangedMessage + problem
                        : problem + " The previous mode was not fully restored: " + rollbackProblem,
                    Status = await GetStatusAsync(CancellationToken.None).ConfigureAwait(false)
                };
            }
        }

        public async Task<ApiKeyProtectionStatus> GetStatusAsync(CancellationToken cancellationToken = default)
        {
            var status = new ApiKeyProtectionStatus();

            bool protect;
            try
            {
                string raw = await _settingsFile.ReadRawAsync(cancellationToken).ConfigureAwait(false);
                if (raw == null)
                {
                    protect = false;
                }
                else
                {
                    bool? mode = ApiKeyProtection.ReadModeFromJson(raw);
                    protect = mode ?? true;
                }
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                InternalLogger.Error("Failed to read the API key protection mode.", ex);
                status.Error = FileName(_settingsFile) + " cannot be read.";
                return status;
            }

            status.Protected = protect;

            foreach (IApiKeyFile file in _files)
            {
                var fileStatus = new ApiKeyProtectionFileStatus { FileName = FileName(file) };

                try
                {
                    string raw = await file.ReadRawAsync(cancellationToken).ConfigureAwait(false);
                    if (!string.IsNullOrWhiteSpace(raw))
                    {
                        if (ApiKeyProtection.TryAnalyze(raw, protect, out int mismatchedKeys, out int unreadableKeys))
                        {
                            fileStatus.MismatchedKeys = mismatchedKeys;
                            fileStatus.UnreadableKeys = unreadableKeys;
                        }
                        else
                        {
                            fileStatus.InvalidJson = true;
                        }
                    }
                }
                catch (Exception ex) when (!(ex is OperationCanceledException))
                {
                    InternalLogger.Error("Failed to read " + file.FilePath, ex);
                    fileStatus.Readable = false;
                }

                status.Files.Add(fileStatus);
            }

            return status;
        }

        /// <summary>Returns the converted files to the previous mode, or stops when settings.json keeps the new one; null when all of them were restored.</summary>
        private static async Task<string> RollBackAsync(IReadOnlyList<IApiKeyFile> converted, bool previousMode)
        {
            string problem = null;
            for (int i = 0; i < converted.Count; i++)
            {
                string fileProblem = await TryRewriteAsync(converted[i], previousMode).ConfigureAwait(false);
                problem = problem ?? fileProblem;

                if (i == 0 && fileProblem != null)
                    break;
            }

            return problem;
        }

        private static async Task<string> TryRewriteAsync(IApiKeyFile file, bool protect)
        {
            try
            {
                bool written = await file.RewriteKeysAsync(protect, CancellationToken.None).ConfigureAwait(false);
                return written ? null : FileName(file) + " cannot be updated.";
            }
            catch (Exception ex)
            {
                InternalLogger.Error("Failed to rewrite the API keys of " + file.FilePath, ex);
                return FileName(file) + ": " + ex.Message;
            }
        }

        /// <summary>First file that cannot be read or parsed, so its keys cannot be converted.</summary>
        private static string FindUnusableFile(ApiKeyProtectionStatus status)
        {
            if (status.Error != null)
                return status.Error;

            foreach (ApiKeyProtectionFileStatus file in status.Files)
            {
                if (!file.Readable)
                    return file.FileName + " cannot be read.";

                if (file.InvalidJson)
                    return file.FileName + " is not valid JSON.";
            }

            return null;
        }

        /// <summary>First problem that leaves keys in the other mode; keys that cannot be decrypted here are reported separately.</summary>
        private static string FindProblem(ApiKeyProtectionStatus status)
        {
            string problem = FindUnusableFile(status);
            if (problem != null)
                return problem;

            foreach (ApiKeyProtectionFileStatus file in status.Files)
            {
                if (file.MismatchedKeys > 0)
                    return file.FileName + ": " + file.MismatchedKeys + " key(s) were not converted.";
            }

            return null;
        }

        private static string FileName(IApiKeyFile file)
        {
            return string.IsNullOrEmpty(file.FilePath) ? string.Empty : Path.GetFileName(file.FilePath);
        }
    }
}
