using System.Threading;
using System.Threading.Tasks;

namespace LMLocal.Infrastructure.Security
{
    /// <summary>
    /// A configuration file whose API key values can be encrypted or decrypted in place.
    /// </summary>
    internal interface IApiKeyFile
    {
        /// <summary>Path of the file on disk.</summary>
        string FilePath { get; }

        /// <summary>Raw text of the file, or null when the file does not exist.</summary>
        Task<string> ReadRawAsync(CancellationToken cancellationToken = default);

        /// <summary>Rewrites the API key values in the requested mode; an unparsable file is left untouched and reported as false.</summary>
        Task<bool> RewriteKeysAsync(bool protect, CancellationToken cancellationToken = default);
    }
}
