namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Search.Knowledge
{
    /// <summary>
    /// A query prepared once per search: its tokens, the significant words of the fallback and their stems, so that scoring one file after another does not tokenize or stem the same text again.
    /// </summary>
    internal sealed class KnowledgeQuery
    {
        private static readonly string[] NoTerms = new string[0];

        /// <summary>
        /// The query exactly as the caller passed it; phrase matches are searched for this text.
        /// </summary>
        public string Text { get; }

        /// <summary>
        /// Unique query tokens.
        /// </summary>
        public string[] Tokens { get; }

        /// <summary>
        /// Tokens that count in the fallback: without stop words, single letters, bare numbers and file extensions written after a dot.
        /// </summary>
        public string[] SignificantTerms { get; }

        /// <summary>
        /// Words the fallback searches: the significant terms when the query has several tokens and at least two of them, otherwise none.
        /// </summary>
        public string[] PartialTerms { get; }

        /// <summary>
        /// Stems of <see cref="PartialTerms"/>, aligned by index.
        /// </summary>
        public string[] PartialStems { get; }

        public KnowledgeQuery(string query)
        {
            Text = query ?? string.Empty;
            Tokens = KnowledgeScorer.TokenizeQuery(query);
            SignificantTerms = Tokens.Length == 0
                ? NoTerms
                : KnowledgePartialMatcher.GetSignificantTerms(Text, Tokens);

            bool hasFallback = Tokens.Length > 1 && SignificantTerms.Length > 1;
            PartialTerms = hasFallback ? SignificantTerms : NoTerms;
            PartialStems = KnowledgePartialMatcher.BuildStems(PartialTerms);
        }
    }
}
