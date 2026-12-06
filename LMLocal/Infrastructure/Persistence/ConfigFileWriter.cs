using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using Newtonsoft.Json.Linq;

namespace LMLocal.Infrastructure.Persistence
{
    /// <summary>
    /// Replaces a configuration file through a temporary file, so an interrupted write leaves the previous file intact.
    /// </summary>
    internal static class ConfigFileWriter
    {
        private const string TempSuffix = ".tmp";
        private const string BackupSuffix = ".bak";
        private const string BrokenSuffix = ".broken";

        /// <summary>
        /// Writes the JSON text through a temporary file and keeps the previous file as &lt;name&gt;.broken when <paramref name="parsePrevious"/> throws on it.
        /// </summary>
        public static async Task WriteAllTextAsync(
            IFileSystem fileSystem,
            string filePath,
            string json,
            CancellationToken cancellationToken = default,
            Action<string> parsePrevious = null)
        {
            if (fileSystem == null) throw new ArgumentNullException(nameof(fileSystem));
            if (string.IsNullOrEmpty(filePath)) throw new ArgumentNullException(nameof(filePath));
            if (json == null) throw new ArgumentNullException(nameof(json));

            fileSystem.EnsureDirectoryExistsForFile(filePath);

            string tempPath = filePath + TempSuffix;
            string backupPath = filePath + BackupSuffix;
            byte[] data = Encoding.UTF8.GetBytes(json);

            try
            {
                await fileSystem.WriteAllBytesAsync(tempPath, data, cancellationToken).ConfigureAwait(false);

                if (!fileSystem.FileExists(filePath))
                {
                    fileSystem.Move(tempPath, filePath);
                    return;
                }

                await PreserveUnparsableCopyAsync(fileSystem, filePath, parsePrevious, cancellationToken).ConfigureAwait(false);

                try
                {
                    fileSystem.Replace(tempPath, filePath);
                    return;
                }
                catch (Exception ex)
                {
                    InternalLogger.Error("Replace failed while writing a configuration file; falling back to backup and move.", ex);
                }

                bool hasBackup = false;
                try
                {
                    fileSystem.Move(filePath, backupPath);
                    hasBackup = true;

                    fileSystem.Move(tempPath, filePath);

                    if (hasBackup)
                    {
                        try { fileSystem.Delete(backupPath); }
                        catch (Exception ex) { InternalLogger.Error("Failed to delete the configuration backup file.", ex); }
                    }
                }
                catch (Exception ex)
                {
                    InternalLogger.Error("Backup and move failed while writing a configuration file.", ex);

                    try
                    {
                        if (fileSystem.FileExists(backupPath) && !fileSystem.FileExists(filePath))
                        {
                            fileSystem.Move(backupPath, filePath);
                        }
                    }
                    catch (Exception restoreEx)
                    {
                        InternalLogger.Error("Failed to restore the previous configuration file.", restoreEx);
                    }

                    throw;
                }
            }
            finally
            {
                try
                {
                    if (fileSystem.FileExists(tempPath)) fileSystem.Delete(tempPath);
                }
                catch (Exception ex)
                {
                    InternalLogger.Warn("Failed to delete the temporary configuration file: " + ex.Message);
                }
            }
        }

        /// <summary>
        /// Keeps the previous file as &lt;name&gt;.broken when it cannot be parsed, so a typo does not destroy the settings on the next save.
        /// </summary>
        private static async Task PreserveUnparsableCopyAsync(IFileSystem fileSystem, string filePath, Action<string> parsePrevious, CancellationToken cancellationToken)
        {
            string content;
            try
            {
                content = await fileSystem.ReadAllTextAsync(filePath, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                InternalLogger.Warn("Could not read the previous configuration file before replacing it: " + ex.Message);
                return;
            }

            if (string.IsNullOrWhiteSpace(content) || CanParse(content, parsePrevious))
                return;

            try
            {
                await fileSystem.WriteAllBytesAsync(filePath + BrokenSuffix, Encoding.UTF8.GetBytes(content), cancellationToken).ConfigureAwait(false);
                InternalLogger.Warn("The previous configuration file cannot be parsed; a copy is kept in " + filePath + BrokenSuffix);
            }
            catch (Exception ex)
            {
                InternalLogger.Error("Failed to keep a copy of the unparsable configuration file.", ex);
            }
        }

        /// <summary>
        /// True when the text parses; without a parser only the JSON syntax is checked.
        /// </summary>
        private static bool CanParse(string content, Action<string> parse)
        {
            try
            {
                if (parse != null)
                    parse(content);
                else
                    JToken.Parse(content);

                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
