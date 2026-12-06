namespace LMLocal.Infrastructure.WebView
{
    /// <summary>
    /// Message sent to the frontend when a solution was opened or closed, so the page starts a new conversation for it.
    /// </summary>
    internal class WebView2SolutionChangedMessage : WebView2ScriptMessage
    {
        public WebView2SolutionChangedMessage()
        {
            Type = WebView2MessageType.SolutionChanged;
        }

        /// <summary>True when a solution was opened, false when the previous one was closed.</summary>
        public bool Opened { get; set; }
    }
}
