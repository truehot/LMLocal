using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing
{
    /// <summary>
    /// Normalizes the model's filter for a Python run: name fragments separated by <c>|</c>, with the operators of the
    /// pytest -k expression and every character that has a meaning on the command line removed.
    /// </summary>
    internal static class PythonTestArgumentsBuilder
    {
        /// <summary>
        /// Characters a test name may keep. Everything else (quotes, parentheses, <c>and</c>/<c>or</c> syntax, wildcards)
        /// separates terms, so a model's expression can never become a different command.
        /// </summary>
        private const string AllowedFilterChars = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789._-";

        /// <summary>Separates the names of a normalized filter; never part of a name because the sanitizer drops it.</summary>
        public const char FilterTermSeparator = '|';

        /// <summary>
        /// Words that are operators of the pytest -k expression: they cannot be a name term without breaking the expression.
        /// </summary>
        private static readonly string[] KeywordOperators = { "and", "or", "not" };

        /// <summary>
        /// Names of a filter, joined by <see cref="FilterTermSeparator"/>; null when nothing usable is left.
        /// </summary>
        public static string NormalizeFilter(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;

            var terms = new List<string>();
            var current = new StringBuilder();

            foreach (char c in value)
            {
                if (AllowedFilterChars.IndexOf(c) >= 0)
                {
                    current.Append(c);
                    continue;
                }

                AddTerm(current, terms);
            }

            AddTerm(current, terms);
            return terms.Count == 0 ? null : string.Join(FilterTermSeparator.ToString(), terms);
        }

        /// <summary>
        /// A normalized filter as the model wrote it (names separated by spaces), or null when there is none.
        /// </summary>
        public static string DescribeFilter(string normalizedFilter)
        {
            IReadOnlyList<string> terms = SplitFilterTerms(normalizedFilter);
            if (terms.Count == 0)
                return null;

            return string.Join(" ", terms);
        }

        /// <summary>
        /// Terms of a normalized filter.
        /// </summary>
        public static IReadOnlyList<string> SplitFilterTerms(string normalizedFilter)
        {
            if (string.IsNullOrEmpty(normalizedFilter))
                return new string[0];

            var terms = new List<string>();
            foreach (string term in normalizedFilter.Split(new[] { FilterTermSeparator }, StringSplitOptions.RemoveEmptyEntries))
            {
                if (term.Length > 0)
                    terms.Add(term);
            }

            return terms;
        }

        /// <summary>
        /// Arguments of <c>python -m pytest</c>: verbose short tracebacks, a JUnit report for exact statistics, no
        /// .pytest_cache in the working copy, the optional configuration file, the keyword expression and the target.
        /// </summary>
        public static List<string> BuildPytestArguments(string normalizedFilter, string configurationFile, string target, string junitXmlPath)
        {
            var arguments = new List<string> { "-m", "pytest", "-v", "--tb=short", "--no-header" };

            // Without this every run creates a .pytest_cache folder in the solution.
            arguments.Add("-p");
            arguments.Add("no:cacheprovider");

            arguments.Add("-o");
            arguments.Add("junit_family=xunit2");

            if (!string.IsNullOrEmpty(junitXmlPath))
                arguments.Add("--junitxml=" + junitXmlPath);

            if (!string.IsNullOrEmpty(configurationFile))
            {
                arguments.Add("-c");
                arguments.Add(configurationFile);
            }

            string keywordExpression = BuildKeywordExpression(normalizedFilter);
            if (keywordExpression != null)
            {
                arguments.Add("-k");
                arguments.Add(keywordExpression);
            }

            if (!string.IsNullOrEmpty(target))
                arguments.Add(target);

            return arguments;
        }

        /// <summary>Arguments of <c>python -m unittest</c> for a single test file so discovery never recurses into subfolders.</summary>
        public static List<string> BuildUnittestFileArguments(string normalizedFilter, string targetFile)
        {
            var arguments = new List<string> { "-m", "unittest", "-v" };

            foreach (string term in SplitFilterTerms(normalizedFilter))
            {
                arguments.Add("-k");
                arguments.Add(term);
            }

            if (targetFile.StartsWith("-", StringComparison.Ordinal))
                arguments.Add("--");

            arguments.Add(targetFile);
            return arguments;
        }

        /// <summary>Arguments of <c>python -m unittest discover</c>: optional <c>-t</c> for package subdirs and one <c>-k</c> per term.</summary>
        public static List<string> BuildUnittestArguments(string normalizedFilter, string discoveryPattern, string startDirectory, string topLevelDirectory = null)
        {
            var arguments = new List<string> { "-m", "unittest", "discover", "-v" };

            arguments.Add("-s");
            arguments.Add(string.IsNullOrEmpty(startDirectory) ? "." : startDirectory);

            if (!string.IsNullOrEmpty(topLevelDirectory))
            {
                arguments.Add("-t");
                arguments.Add(topLevelDirectory);
            }

            if (!string.IsNullOrEmpty(discoveryPattern))
            {
                arguments.Add("-p");
                arguments.Add(discoveryPattern);
            }

            foreach (string term in SplitFilterTerms(normalizedFilter))
            {
                arguments.Add("-k");
                arguments.Add(term);
            }

            return arguments;
        }

        /// <summary>
        /// Description of the pytest report path; the caller deletes the file after parsing it.
        /// </summary>
        public static string CreateJunitXmlPath()
        {
            return Path.Combine(Path.GetTempPath(), "lmlocal_pytest_" + Guid.NewGuid().ToString("N") + ".xml");
        }

        private static string BuildKeywordExpression(string normalizedFilter)
        {
            IReadOnlyList<string> terms = SplitFilterTerms(normalizedFilter);
            return terms.Count == 0 ? null : string.Join(" or ", terms);
        }

        private static void AddTerm(StringBuilder current, List<string> terms)
        {
            if (current.Length == 0)
                return;

            string term = current.ToString().TrimStart('-');
            current.Clear();

            if (term.Length == 0 || IsKeywordOperator(term) || terms.Contains(term))
                return;

            terms.Add(term);
        }

        private static bool IsKeywordOperator(string term)
        {
            foreach (string keywordOperator in KeywordOperators)
            {
                if (string.Equals(term, keywordOperator, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }
    }
}
