namespace LMLocal.Core.Models
{
    /// <summary>Outcome of reading the stack: an unavailable stack is not an empty one, and a partly read stack is not a full one.</summary>
    public enum DebugStackAvailability
    {
        /// <summary>The stack was not read: only the cheap part of the stop exists.</summary>
        NotCollected = 0,

        /// <summary>The frames were read to the end and nothing is known to be missing.</summary>
        Available,

        /// <summary>The enumeration succeeded and returned no frames.</summary>
        Empty,

        /// <summary>The stack could not be read at all; no frame is available.</summary>
        Unavailable,

        /// <summary>Some frames were read; reading stopped at a limit, on the budget or on an error.</summary>
        Partial
    }
}
