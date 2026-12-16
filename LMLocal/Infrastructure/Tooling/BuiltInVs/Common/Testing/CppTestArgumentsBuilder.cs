using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing
{
    /// <summary>Turns the model's filter into sanitized arguments of the C++ test runners.</summary>
    internal static class CppTestArgumentsBuilder
    {
        /// <summary>Punctuation a filter term may keep besides letters and digits; any other character separates terms.</summary>
        private const string AllowedFilterPunctuation = "._:-/";

        /// <summary>Platform names VSTest accepts.</summary>
        private static readonly string[] VsTestPlatforms = { "x86", "x64", "ARM64" };

        /// <summary>Sanitized filter terms joined by spaces; null when nothing usable is left.</summary>
        public static string NormalizeFilter(string value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return null;

            var terms = new List<string>();
            var current = new StringBuilder();
            foreach (char c in value)
            {
                if (char.IsLetterOrDigit(c) || AllowedFilterPunctuation.IndexOf(c) >= 0)
                {
                    current.Append(c);
                    continue;
                }

                AddTerm(current, terms);
            }

            AddTerm(current, terms);
            return terms.Count == 0 ? null : string.Join(" ", terms);
        }

        /// <summary>A normalized filter, or null when there is none.</summary>
        public static string DescribeFilter(string normalizedFilter)
        {
            return string.IsNullOrEmpty(normalizedFilter) ? null : normalizedFilter;
        }

        /// <summary>Why the filter cannot be given to the runner of <paramref name="kind"/>; null when it can.</summary>
        public static string ValidateFilter(CppTestFrameworkKind kind, string normalizedFilter)
        {
            if (kind != CppTestFrameworkKind.GoogleTest)
                return null;

            foreach (string term in SplitFilterTerms(normalizedFilter))
            {
                if (term.IndexOf('-') >= 0)
                    return $"Filter term '{term}' contains '-', which GoogleTest reads as the start of negative patterns; no tests were run. " +
                           "Use a part of the test name without '-'.";
            }

            return null;
        }

        public static IReadOnlyList<string> SplitFilterTerms(string normalizedFilter)
        {
            if (string.IsNullOrEmpty(normalizedFilter))
                return new string[0];

            return normalizedFilter.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        }

        /// <summary>Temporary JUnit report path; the caller deletes the file.</summary>
        public static string CreateJunitXmlPath()
        {
            return Path.Combine(Path.GetTempPath(), "lmlocal_cpptest_" + Guid.NewGuid().ToString("N") + ".xml");
        }

        /// <summary>VSTest name of the project platform: <c>Win32</c> becomes <c>x86</c>, an unknown name is dropped.</summary>
        public static string ResolveVsTestPlatform(string projectPlatform)
        {
            if (string.IsNullOrWhiteSpace(projectPlatform))
                return null;

            string name = projectPlatform.Trim();
            if (string.Equals(name, "Win32", StringComparison.OrdinalIgnoreCase))
                return "x86";

            foreach (string supported in VsTestPlatforms)
            {
                if (string.Equals(name, supported, StringComparison.OrdinalIgnoreCase))
                    return supported;
            }

            return null;
        }

        /// <summary>Arguments of <c>vstest.console.exe</c> for a Native Unit Test <c>.dll</c>.</summary>
        public static List<string> BuildVsTestArguments(string binaryPath, string projectPlatform, string normalizedFilter)
        {
            var arguments = new List<string> { binaryPath };

            string platform = ResolveVsTestPlatform(projectPlatform);
            if (platform != null)
                arguments.Add("--Platform:" + platform);

            arguments.Add("--logger:console;verbosity=normal");

            string filter = BuildVsTestFilter(normalizedFilter);
            if (filter != null)
                arguments.Add("--TestCaseFilter:" + filter);

            return arguments;
        }

        /// <summary>VSTest filter expression of a normalized filter: one <c>FullyQualifiedName~</c> condition per term, OR-ed.</summary>
        internal static string BuildVsTestFilter(string normalizedFilter)
        {
            IReadOnlyList<string> terms = SplitFilterTerms(normalizedFilter);
            if (terms.Count == 0)
                return null;

            var conditions = new List<string>(terms.Count);
            foreach (string term in terms)
                conditions.Add("FullyQualifiedName~" + term);

            return string.Join("|", conditions);
        }

        /// <summary>Arguments of a GoogleTest binary: a JUnit report, no colours and a <c>*Foo*:*Suite.Test*</c> filter.</summary>
        public static List<string> BuildGoogleTestArguments(string normalizedFilter, string junitXmlPath)
        {
            var arguments = new List<string> { "--gtest_color=no" };
            if (!string.IsNullOrEmpty(junitXmlPath))
                arguments.Insert(0, "--gtest_output=xml:" + junitXmlPath);

            string filter = JoinWildcardTerms(normalizedFilter, ":", term => RemoveColons(term.Replace("::", ".")));
            if (filter != null)
                arguments.Add("--gtest_filter=" + filter);

            return arguments;
        }

        /// <summary>Arguments of a Catch2 v2 or v3 binary; no colour flag, because v2 and v3 name it differently.</summary>
        public static List<string> BuildCatch2Arguments(string normalizedFilter, string junitXmlPath)
        {
            var arguments = new List<string> { "-r", "junit" };
            if (!string.IsNullOrEmpty(junitXmlPath))
            {
                arguments.Add("-o");
                arguments.Add(junitXmlPath);
            }

            string filter = JoinWildcardTerms(normalizedFilter, ",");
            if (filter != null)
                arguments.Add(filter);

            return arguments;
        }

        /// <summary>Arguments of a doctest binary: a JUnit report to a file and the <c>--test-case</c> filter.</summary>
        public static List<string> BuildDoctestArguments(string normalizedFilter, string junitXmlPath)
        {
            var arguments = new List<string> { "--reporters=junit", "--no-colors" };
            if (!string.IsNullOrEmpty(junitXmlPath))
                arguments.Add("--out=" + junitXmlPath);

            string filter = JoinWildcardTerms(normalizedFilter, ",");
            if (filter != null)
                arguments.Add("--test-case=" + filter);

            return arguments;
        }

        /// <summary>Arguments of a Boost.Test binary: a JUnit log to a file and a <c>--run_test</c> filter of <c>Suite/Test</c> paths.</summary>
        public static List<string> BuildBoostTestArguments(string normalizedFilter, string junitXmlPath)
        {
            var arguments = new List<string> { "--log_format=JUNIT", "--log_level=test_suite", "--color_output=no" };
            if (!string.IsNullOrEmpty(junitXmlPath))
                arguments.Add("--log_sink=" + junitXmlPath);

            string filter = JoinWildcardTerms(normalizedFilter, ":", term => RemoveColons(term.Replace("::", "/")));
            if (filter != null)
                arguments.Add("--run_test=" + filter);

            return arguments;
        }

        /// <summary>Wildcard terms joined by <paramref name="separator"/>; null when there are none.</summary>
        private static string JoinWildcardTerms(string normalizedFilter, string separator, Func<string, string> adaptTerm = null)
        {
            var patterns = new List<string>();
            foreach (string term in SplitFilterTerms(normalizedFilter))
            {
                string adapted = adaptTerm == null ? term : adaptTerm(term);
                if (!string.IsNullOrEmpty(adapted) && !patterns.Contains("*" + adapted + "*"))
                    patterns.Add("*" + adapted + "*");
            }

            return patterns.Count == 0 ? null : string.Join(separator, patterns);
        }

        /// <summary>Drops the colons GoogleTest and Boost.Test read as "or" inside one term.</summary>
        private static string RemoveColons(string term)
        {
            return term.Replace(":", string.Empty);
        }

        private static void AddTerm(StringBuilder current, List<string> terms)
        {
            if (current.Length == 0)
                return;

            string term = current.ToString();
            current.Clear();
            if (HasLetterOrDigit(term) && !terms.Contains(term))
                terms.Add(term);
        }

        /// <summary>True when a term names something; a term of punctuation alone would widen the selection to every test.</summary>
        private static bool HasLetterOrDigit(string term)
        {
            foreach (char c in term)
            {
                if (char.IsLetterOrDigit(c))
                    return true;
            }

            return false;
        }
    }
}
