namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common
{
    /// <summary>Texts of tool responses that depend on the open workspace.</summary>
    internal static class WorkspaceMessages
    {
        /// <summary>Response of a tool that needs an open workspace when nothing is open.</summary>
        public const string NothingOpen = "Nothing is open in Visual Studio: open a solution or a folder.";

        /// <summary>Error of a call whose workspace was replaced while it was running: the data read now belongs to another workspace.</summary>
        public const string ChangedDuringCall = "The open workspace changed during the call. Call the tool again.";
    }
}
