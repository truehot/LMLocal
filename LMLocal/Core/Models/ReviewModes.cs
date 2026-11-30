using System;

namespace LMLocal.Core.Models
{
    /// <summary>
    /// Accepted values of <see cref="AppSettings.ReviewMode"/>.
    /// </summary>
    public static class ReviewModes
    {
        /// <summary>A compare tab per file, as Review All always did.</summary>
        public const string Separate = "separate";

        /// <summary>One window with every changed file in full.</summary>
        public const string Combined = "combined";

        /// <summary>One window with the changed lines and their context only.</summary>
        public const string CombinedChanges = "combined-changes";

        /// <summary>Every known value.</summary>
        public static readonly string[] Known = { Separate, Combined, CombinedChanges };

        /// <summary>Returns a known value; unknown or empty becomes <see cref="Separate"/>.</summary>
        public static string Normalize(string value)
        {
            string mode = value?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(mode))
                return Separate;

            foreach (var known in Known)
            {
                if (string.Equals(mode, known, StringComparison.Ordinal))
                    return known;
            }

            return Separate;
        }
    }
}
