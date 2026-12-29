namespace LMLocal.Core.Models
{
    /// <summary>
    /// Accepted values of <see cref="AppSettings.ChangesPanelMode"/>.
    /// </summary>
    public static class ChangesPanelModes
    {
        /// <summary>The panel is shown in the chat whenever there are changed files.</summary>
        public const string Panel = "panel";

        /// <summary>A button under the last answer opens the panel; nothing is shown until it is clicked.</summary>
        public const string Button = "button";

        /// <summary>Nothing is shown in the chat; the panel opens from the menu.</summary>
        public const string Hidden = "hidden";

        /// <summary>Every known value.</summary>
        public static readonly string[] Known = { Panel, Button, Hidden };

        /// <summary>Returns a known value; unknown or empty becomes <see cref="Panel"/>.</summary>
        public static string Normalize(string value)
        {
            string mode = value?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(mode))
                return Panel;

            foreach (var known in Known)
            {
                if (string.Equals(mode, known, System.StringComparison.Ordinal))
                    return known;
            }

            return Panel;
        }
    }
}
