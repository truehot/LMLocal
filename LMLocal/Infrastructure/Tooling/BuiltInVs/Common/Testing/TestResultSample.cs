namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing
{
    /// <summary>
    /// Test results sampled from a run log: the lines to show and how many results they cover.
    /// </summary>
    internal sealed class TestResultSample
    {
        public static readonly TestResultSample Empty = new TestResultSample(string.Empty, 0, 0);

        public TestResultSample(string text, int shownResults, int recognizedResults)
        {
            Text = text;
            ShownResults = shownResults;
            RecognizedResults = recognizedResults;
        }

        /// <summary>
        /// Result lines joined by newlines, failed tests first; empty when the log has no recognizable result line.
        /// </summary>
        public string Text { get; }

        /// <summary>
        /// Number of result lines in <see cref="Text"/>.
        /// </summary>
        public int ShownResults { get; }

        /// <summary>
        /// Number of results in the whole log, shown or not; a test reported both by VSTest and by an xUnit marker counts once.
        /// </summary>
        public int RecognizedResults { get; }
    }
}
