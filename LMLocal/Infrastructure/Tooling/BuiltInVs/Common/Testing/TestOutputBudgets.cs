namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Testing
{
    /// <summary>
    /// Output budgets shared by the .NET and the Python test runs, so both tools answer with the same limits.
    /// </summary>
    internal static class TestOutputBudgets
    {
        /// <summary>Limit of the short response: the pass line or the failure details.</summary>
        public const int SummaryMaxChars = 6000;

        /// <summary>Detailed output is given for a run of at most this many tests.</summary>
        public const int FullOutputMaxTests = 100;

        /// <summary>Hard limit of the whole detailed <c>test_run_output</c>.</summary>
        public const int FullOutputMaxChars = 20000;

        /// <summary>Part of the detailed limit kept for statistics, headers, notes and the exit code.</summary>
        public const int FullOutputReservedChars = 1000;

        /// <summary>Most of stderr a limited detailed output keeps, taken from its end.</summary>
        public const int FullOutputStderrMaxChars = 3000;
    }
}
