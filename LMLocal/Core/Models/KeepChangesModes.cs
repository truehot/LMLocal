namespace LMLocal.Core.Models
{
    /// <summary>
    /// Accepted values of <see cref="AppSettings.KeepChangesMode"/>.
    /// </summary>
    public static class KeepChangesModes
    {
        /// <summary>Everything not accepted yet can be discarded, however old.</summary>
        public const string Accepted = "accepted";

        /// <summary>Only the changes of the last request can be discarded; a new request that changes a file accepts the earlier ones.</summary>
        public const string LastRequest = "last-request";

        /// <summary>Every known value.</summary>
        public static readonly string[] Known = { Accepted, LastRequest };

        /// <summary>Returns a known value; unknown or empty becomes <see cref="Accepted"/>.</summary>
        public static string Normalize(string value)
        {
            string mode = value?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(mode))
                return Accepted;

            foreach (var known in Known)
            {
                if (string.Equals(mode, known, System.StringComparison.Ordinal))
                    return known;
            }

            return Accepted;
        }
    }
}
