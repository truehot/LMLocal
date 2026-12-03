namespace LMLocal.Application.Tool
{
    /// <summary>
    /// Answer of the user to an approval card.
    /// </summary>
    internal enum ToolApprovalDecision
    {
        /// <summary>Allow this call only.</summary>
        Once,

        /// <summary>Allow every call of this tool in the current chat session.</summary>
        Session,

        /// <summary>Allow the tool from now on; the permission is stored in the configuration.</summary>
        Always,

        /// <summary>Do not run the call.</summary>
        Deny
    }
}
