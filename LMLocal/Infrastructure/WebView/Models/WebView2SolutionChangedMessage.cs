namespace LMLocal.Infrastructure.WebView
{
    /// <summary>
    /// Message sent to the frontend when a solution was opened or closed: closing keeps the chat, opening keeps or replaces it.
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
