namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Parameters
{
    /// <summary>Outcome of reading one tool parameter: whether it was read and, when it was not, why.</summary>
    internal enum ParameterStatus
    {
        /// <summary>The dictionary, the name, the key or the value after unwrapping is absent.</summary>
        Missing,

        /// <summary>The value cannot be read as the requested type, including a value that overflows <see cref="System.Int32"/>.</summary>
        InvalidType,

        /// <summary>An <see cref="System.Int32"/> value outside the range the caller accepts; the parsed number stays in the out argument of <c>ReadInt</c>.</summary>
        OutOfRange,

        /// <summary>The value was read and satisfies the caller's bounds, when any were given.</summary>
        Valid
    }
}
