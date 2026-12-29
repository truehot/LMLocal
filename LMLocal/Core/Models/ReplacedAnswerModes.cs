namespace LMLocal.Core.Models
{
    /// <summary>
    /// Accepted values of <see cref="AppSettings.ReplacedAnswerMode"/>.
    /// </summary>
    public static class ReplacedAnswerModes
    {
        /// <summary>The files stay as the replaced answer left them.</summary>
        public const string Keep = "keep";

        /// <summary>The files go back to their state before the replaced answer.</summary>
        public const string Discard = "discard";

        /// <summary>Every known value.</summary>
        public static readonly string[] Known = { Keep, Discard };

        /// <summary>Returns a known value; unknown or empty becomes <see cref="Keep"/>.</summary>
        public static string Normalize(string value)
        {
            string mode = value?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(mode))
                return Keep;

            foreach (var known in Known)
            {
                if (string.Equals(mode, known, System.StringComparison.Ordinal))
                    return known;
            }

            return Keep;
        }
    }
}
