using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace LMLocal.Tests.Unit.Infrastructure
{
    /// <summary>Denies listing a folder for the current user until disposed, so reading it fails the way an access-denied folder does.</summary>
    internal sealed class UnreadableFolder : IDisposable
    {
        private readonly DirectoryInfo _info;
        private readonly FileSystemAccessRule _denyRule;

        internal UnreadableFolder(string path)
        {
            _info = new DirectoryInfo(path);
            _denyRule = new FileSystemAccessRule(
                WindowsIdentity.GetCurrent().User, FileSystemRights.ListDirectory, AccessControlType.Deny);

            DirectorySecurity security = _info.GetAccessControl();
            security.AddAccessRule(_denyRule);
            _info.SetAccessControl(security);
        }

        public void Dispose()
        {
            DirectorySecurity security = _info.GetAccessControl();
            security.RemoveAccessRuleSpecific(_denyRule);
            _info.SetAccessControl(security);
        }
    }
}
