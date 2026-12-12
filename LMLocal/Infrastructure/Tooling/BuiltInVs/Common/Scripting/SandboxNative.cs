using System;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting
{
    /// <summary>
    /// A Win32 step of the sandbox failed; <see cref="Exception.HResult"/> carries the code shown in the Scripts dialog.
    /// </summary>
    internal sealed class SandboxException : Exception
    {
        public SandboxException(string message, int hresult)
            : base(message)
        {
            HResult = hresult;
        }
    }

    /// <summary>
    /// One script host process inside the AppContainer and its Job Object; disposing it kills the process.
    /// </summary>
    internal interface ISandboxProcess : IDisposable
    {
        Stream StandardInput { get; }

        Stream StandardOutput { get; }

        Stream StandardError { get; }

        /// <summary>Kills the process through its Job Object.</summary>
        void Kill();

        bool WaitForExit(int milliseconds);

        /// <summary>Exit code once the process has exited; null while it runs.</summary>
        uint? ExitCode { get; }
    }

    /// <summary>
    /// The Windows side of the sandbox, separated so the sandbox logic can be tested without AppContainers.
    /// </summary>
    internal interface ISandboxHost
    {
        /// <summary>Creates the AppContainer profile or finds the existing one; returns the container SID.</summary>
        string EnsureProfile(string profileName);

        void DeleteProfile(string profileName);

        /// <summary>The container's own folder (<c>...\Packages\&lt;name&gt;\AC</c>); its <c>Temp</c> is the script's TEMP.</summary>
        string GetContainerFolder(string sid);

        /// <summary>Gives the container read and execute on a folder unless the ACE is already there.</summary>
        void EnsureReadAndExecute(string folder, string sid);

        /// <summary>Starts the executable suspended inside the AppContainer, puts it into a new Job Object and resumes it.</summary>
        ISandboxProcess Start(string executablePath, string arguments, string sid, long memoryLimitBytes);
    }

    /// <summary>
    /// AppContainer without capabilities + Job Object (kill on close, one process, memory limit), with only the three pipe
    /// handles inherited and a minimal environment block.
    /// </summary>
    internal sealed class SandboxHost : ISandboxHost
    {
        private const uint Infinite = 0xFFFFFFFF;

        /// <summary>The wait argument of WaitForSingleObject: any negative value is Timeout.Infinite, not an instant check.</summary>
        internal static uint ToWaitMilliseconds(int milliseconds)
        {
            return milliseconds < 0 ? Infinite : (uint)milliseconds;
        }

        private const int ErrorAlreadyExistsHResult = unchecked((int)0x800700B7);

        /// <summary>
        /// Variables the CLR needs. TEMP, TMP and LOCALAPPDATA must be present: CreateProcess replaces their values with the
        /// container's folders and fails with ERROR_ENVVAR_NOT_FOUND when they are missing.
        /// </summary>
        private static readonly string[] InheritedVariables =
        {
            "SystemRoot", "SystemDrive", "windir", "PROCESSOR_ARCHITECTURE", "NUMBER_OF_PROCESSORS", "TEMP", "TMP", "LOCALAPPDATA"
        };

        public string EnsureProfile(string profileName)
        {
            IntPtr sid;
            int hr = NativeMethods.CreateAppContainerProfile(profileName, profileName, "LMLocal script sandbox", IntPtr.Zero, 0, out sid);

            if (hr == ErrorAlreadyExistsHResult)
                hr = NativeMethods.DeriveAppContainerSidFromAppContainerName(profileName, out sid);

            if (hr != 0)
                throw new SandboxException("The AppContainer profile could not be created.", hr);

            try
            {
                return new SecurityIdentifier(sid).Value;
            }
            finally
            {
                NativeMethods.FreeSid(sid);
            }
        }

        public void DeleteProfile(string profileName)
        {
            int hr = NativeMethods.DeleteAppContainerProfile(profileName);
            if (hr != 0 && hr != unchecked((int)0x80070002))
                throw new SandboxException("The AppContainer profile could not be deleted.", hr);
        }

        public string GetContainerFolder(string sid)
        {
            IntPtr path;
            int hr = NativeMethods.GetAppContainerFolderPath(sid, out path);
            if (hr != 0)
                throw new SandboxException("The AppContainer folder is unknown.", hr);

            try
            {
                return Marshal.PtrToStringUni(path);
            }
            finally
            {
                Marshal.FreeCoTaskMem(path);
            }
        }

        public void EnsureReadAndExecute(string folder, string sid)
        {
            var identity = new SecurityIdentifier(sid);
            DirectorySecurity security = Directory.GetAccessControl(folder);

            bool present = security.GetAccessRules(true, false, typeof(SecurityIdentifier))
                .OfType<FileSystemAccessRule>()
                .Any(rule => rule.IdentityReference.Equals(identity) &&
                             rule.AccessControlType == AccessControlType.Allow &&
                             (rule.FileSystemRights & FileSystemRights.ReadAndExecute) == FileSystemRights.ReadAndExecute &&
                             (rule.InheritanceFlags & (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit)) ==
                             (InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit));

            if (present)
                return;

            security.AddAccessRule(new FileSystemAccessRule(
                identity,
                FileSystemRights.ReadAndExecute,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                PropagationFlags.None,
                AccessControlType.Allow));

            Directory.SetAccessControl(folder, security);
        }

        public ISandboxProcess Start(string executablePath, string arguments, string sid, long memoryLimitBytes)
        {
            var stdin = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
            var stdout = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
            var stderr = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);

            IntPtr job = IntPtr.Zero;
            IntPtr attributeList = IntPtr.Zero;
            IntPtr capabilities = IntPtr.Zero;
            IntPtr handleList = IntPtr.Zero;
            IntPtr environment = IntPtr.Zero;
            GCHandle sidHandle = default(GCHandle);
            var info = default(NativeMethods.PROCESS_INFORMATION);
            bool started = false;

            try
            {
                job = CreateJob(memoryLimitBytes);

                var identity = new SecurityIdentifier(sid);
                var sidBytes = new byte[identity.BinaryLength];
                identity.GetBinaryForm(sidBytes, 0);
                sidHandle = GCHandle.Alloc(sidBytes, GCHandleType.Pinned);

                var securityCapabilities = new NativeMethods.SECURITY_CAPABILITIES { AppContainerSid = sidHandle.AddrOfPinnedObject() };
                capabilities = Marshal.AllocHGlobal(Marshal.SizeOf(securityCapabilities));
                Marshal.StructureToPtr(securityCapabilities, capabilities, false);

                IntPtr[] inherited =
                {
                    stdin.ClientSafePipeHandle.DangerousGetHandle(),
                    stdout.ClientSafePipeHandle.DangerousGetHandle(),
                    stderr.ClientSafePipeHandle.DangerousGetHandle()
                };
                handleList = Marshal.AllocHGlobal(IntPtr.Size * inherited.Length);
                Marshal.Copy(inherited, 0, handleList, inherited.Length);

                attributeList = CreateAttributeList(capabilities, Marshal.SizeOf(securityCapabilities), handleList, IntPtr.Size * inherited.Length);

                var startup = new NativeMethods.STARTUPINFOEX();
                startup.StartupInfo.cb = Marshal.SizeOf(startup);
                startup.StartupInfo.dwFlags = NativeMethods.STARTF_USESTDHANDLES;
                startup.StartupInfo.hStdInput = inherited[0];
                startup.StartupInfo.hStdOutput = inherited[1];
                startup.StartupInfo.hStdError = inherited[2];
                startup.lpAttributeList = attributeList;

                environment = Marshal.StringToHGlobalUni(BuildEnvironmentBlock());

                uint flags = NativeMethods.EXTENDED_STARTUPINFO_PRESENT | NativeMethods.CREATE_NO_WINDOW |
                             NativeMethods.CREATE_SUSPENDED | NativeMethods.CREATE_UNICODE_ENVIRONMENT;

                var commandLine = new StringBuilder("\"" + executablePath + "\"" + (string.IsNullOrEmpty(arguments) ? string.Empty : " " + arguments));

                if (!NativeMethods.CreateProcess(null, commandLine, IntPtr.Zero, IntPtr.Zero, true, flags, environment,
                        Path.GetDirectoryName(executablePath), ref startup, out info))
                {
                    int error = Marshal.GetLastWin32Error();
                    throw new SandboxException("The script host could not be started: " + new Win32Exception(error).Message, Marshal.GetHRForLastWin32Error());
                }

                if (!NativeMethods.AssignProcessToJobObject(job, info.hProcess))
                {
                    int hr = Marshal.GetHRForLastWin32Error();
                    NativeMethods.TerminateProcess(info.hProcess, 1);
                    throw new SandboxException("The script host could not be put into its Job Object.", hr);
                }

                NativeMethods.ResumeThread(info.hThread);

                stdin.DisposeLocalCopyOfClientHandle();
                stdout.DisposeLocalCopyOfClientHandle();
                stderr.DisposeLocalCopyOfClientHandle();

                started = true;
                var process = new SandboxProcess(job, info.hProcess, stdin, stdout, stderr);
                job = IntPtr.Zero;
                info.hProcess = IntPtr.Zero;
                return process;
            }
            finally
            {
                if (info.hThread != IntPtr.Zero)
                    NativeMethods.CloseHandle(info.hThread);
                if (info.hProcess != IntPtr.Zero)
                    NativeMethods.CloseHandle(info.hProcess);
                if (job != IntPtr.Zero)
                    NativeMethods.CloseHandle(job);
                if (attributeList != IntPtr.Zero)
                {
                    NativeMethods.DeleteProcThreadAttributeList(attributeList);
                    Marshal.FreeHGlobal(attributeList);
                }
                if (capabilities != IntPtr.Zero)
                    Marshal.FreeHGlobal(capabilities);
                if (handleList != IntPtr.Zero)
                    Marshal.FreeHGlobal(handleList);
                if (environment != IntPtr.Zero)
                    Marshal.FreeHGlobal(environment);
                if (sidHandle.IsAllocated)
                    sidHandle.Free();

                if (!started)
                {
                    stdin.Dispose();
                    stdout.Dispose();
                    stderr.Dispose();
                }
            }
        }

        /// <summary>Minimal environment: the variables of <see cref="InheritedVariables"/>, nothing of the Visual Studio process.</summary>
        internal static string BuildEnvironmentBlock()
        {
            var block = new StringBuilder();

            foreach (string name in InheritedVariables.OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                string value = Environment.GetEnvironmentVariable(name);
                if (!string.IsNullOrEmpty(value))
                    block.Append(name).Append('=').Append(value).Append('\0');
            }

            block.Append('\0');
            return block.ToString();
        }

        private static IntPtr CreateJob(long memoryLimitBytes)
        {
            IntPtr job = NativeMethods.CreateJobObject(IntPtr.Zero, null);
            if (job == IntPtr.Zero)
                throw new SandboxException("The Job Object could not be created.", Marshal.GetHRForLastWin32Error());

            var limits = new NativeMethods.JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
            limits.BasicLimitInformation.LimitFlags = NativeMethods.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE |
                                                      NativeMethods.JOB_OBJECT_LIMIT_ACTIVE_PROCESS |
                                                      NativeMethods.JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION |
                                                      (memoryLimitBytes > 0 ? NativeMethods.JOB_OBJECT_LIMIT_PROCESS_MEMORY : 0);
            limits.BasicLimitInformation.ActiveProcessLimit = 1;
            limits.ProcessMemoryLimit = memoryLimitBytes > 0 ? new UIntPtr((ulong)memoryLimitBytes) : UIntPtr.Zero;

            int size = Marshal.SizeOf(limits);
            IntPtr buffer = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(limits, buffer, false);
                if (!NativeMethods.SetInformationJobObject(job, NativeMethods.JobObjectExtendedLimitInformation, buffer, (uint)size))
                {
                    int hr = Marshal.GetHRForLastWin32Error();
                    NativeMethods.CloseHandle(job);
                    throw new SandboxException("The Job Object limits could not be set.", hr);
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }

            return job;
        }

        private static IntPtr CreateAttributeList(IntPtr capabilities, int capabilitiesSize, IntPtr handleList, int handleListSize)
        {
            IntPtr size = IntPtr.Zero;
            NativeMethods.InitializeProcThreadAttributeList(IntPtr.Zero, 2, 0, ref size);

            IntPtr list = Marshal.AllocHGlobal(size);
            if (!NativeMethods.InitializeProcThreadAttributeList(list, 2, 0, ref size))
            {
                int hr = Marshal.GetHRForLastWin32Error();
                Marshal.FreeHGlobal(list);
                throw new SandboxException("The process attribute list could not be created.", hr);
            }

            if (!NativeMethods.UpdateProcThreadAttribute(list, 0, (IntPtr)NativeMethods.PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES,
                    capabilities, (IntPtr)capabilitiesSize, IntPtr.Zero, IntPtr.Zero) ||
                !NativeMethods.UpdateProcThreadAttribute(list, 0, (IntPtr)NativeMethods.PROC_THREAD_ATTRIBUTE_HANDLE_LIST,
                    handleList, (IntPtr)handleListSize, IntPtr.Zero, IntPtr.Zero))
            {
                int hr = Marshal.GetHRForLastWin32Error();
                NativeMethods.DeleteProcThreadAttributeList(list);
                Marshal.FreeHGlobal(list);
                throw new SandboxException("The process attributes could not be set.", hr);
            }

            return list;
        }

        private sealed class SandboxProcess : ISandboxProcess
        {
            private readonly object _sync = new object();
            private IntPtr _job;
            private IntPtr _process;

            internal SandboxProcess(IntPtr job, IntPtr process, Stream stdin, Stream stdout, Stream stderr)
            {
                _job = job;
                _process = process;
                StandardInput = stdin;
                StandardOutput = stdout;
                StandardError = stderr;
            }

            public Stream StandardInput { get; }

            public Stream StandardOutput { get; }

            public Stream StandardError { get; }

            public uint? ExitCode
            {
                get
                {
                    lock (_sync)
                    {
                        uint code;
                        if (_process == IntPtr.Zero || !NativeMethods.GetExitCodeProcess(_process, out code) || code == NativeMethods.STILL_ACTIVE)
                            return null;
                        return code;
                    }
                }
            }

            public void Kill()
            {
                lock (_sync)
                {
                    if (_job != IntPtr.Zero)
                        NativeMethods.TerminateJobObject(_job, 1);
                }
            }

            public bool WaitForExit(int milliseconds)
            {
                IntPtr process;
                lock (_sync)
                    process = _process;

                return process == IntPtr.Zero || NativeMethods.WaitForSingleObject(process, ToWaitMilliseconds(milliseconds)) == 0;
            }

            public void Dispose()
            {
                lock (_sync)
                {
                    if (_job != IntPtr.Zero)
                    {
                        NativeMethods.TerminateJobObject(_job, 1);
                        NativeMethods.CloseHandle(_job);
                        _job = IntPtr.Zero;
                    }

                    if (_process != IntPtr.Zero)
                    {
                        NativeMethods.CloseHandle(_process);
                        _process = IntPtr.Zero;
                    }
                }

                StandardInput.Dispose();
                StandardOutput.Dispose();
                StandardError.Dispose();
            }
        }

        private static class NativeMethods
        {
            internal const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
            internal const uint CREATE_NO_WINDOW = 0x08000000;
            internal const uint CREATE_SUSPENDED = 0x00000004;
            internal const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
            internal const int STARTF_USESTDHANDLES = 0x00000100;
            internal const int PROC_THREAD_ATTRIBUTE_HANDLE_LIST = 0x00020002;
            internal const int PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES = 0x00020009;
            internal const int JobObjectExtendedLimitInformation = 9;
            internal const uint JOB_OBJECT_LIMIT_ACTIVE_PROCESS = 0x00000008;
            internal const uint JOB_OBJECT_LIMIT_PROCESS_MEMORY = 0x00000100;
            internal const uint JOB_OBJECT_LIMIT_DIE_ON_UNHANDLED_EXCEPTION = 0x00000400;
            internal const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;
            internal const uint STILL_ACTIVE = 259;

            [StructLayout(LayoutKind.Sequential)]
            internal struct SECURITY_CAPABILITIES
            {
                public IntPtr AppContainerSid;
                public IntPtr Capabilities;
                public uint CapabilityCount;
                public uint Reserved;
            }

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            internal struct STARTUPINFO
            {
                public int cb;
                public string lpReserved;
                public string lpDesktop;
                public string lpTitle;
                public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
                public short wShowWindow, cbReserved2;
                public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
            }

            [StructLayout(LayoutKind.Sequential)]
            internal struct STARTUPINFOEX
            {
                public STARTUPINFO StartupInfo;
                public IntPtr lpAttributeList;
            }

            [StructLayout(LayoutKind.Sequential)]
            internal struct PROCESS_INFORMATION
            {
                public IntPtr hProcess, hThread;
                public int dwProcessId, dwThreadId;
            }

            [StructLayout(LayoutKind.Sequential)]
            internal struct JOBOBJECT_BASIC_LIMIT_INFORMATION
            {
                public long PerProcessUserTimeLimit;
                public long PerJobUserTimeLimit;
                public uint LimitFlags;
                public UIntPtr MinimumWorkingSetSize;
                public UIntPtr MaximumWorkingSetSize;
                public uint ActiveProcessLimit;
                public UIntPtr Affinity;
                public uint PriorityClass;
                public uint SchedulingClass;
            }

            [StructLayout(LayoutKind.Sequential)]
            internal struct IO_COUNTERS
            {
                public ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount;
            }

            [StructLayout(LayoutKind.Sequential)]
            internal struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
            {
                public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
                public IO_COUNTERS IoInfo;
                public UIntPtr ProcessMemoryLimit;
                public UIntPtr JobMemoryLimit;
                public UIntPtr PeakProcessMemoryUsed;
                public UIntPtr PeakJobMemoryUsed;
            }

            [DllImport("userenv.dll", CharSet = CharSet.Unicode)]
            internal static extern int CreateAppContainerProfile(string name, string displayName, string description, IntPtr capabilities, uint capabilityCount, out IntPtr sid);

            [DllImport("userenv.dll", CharSet = CharSet.Unicode)]
            internal static extern int DeriveAppContainerSidFromAppContainerName(string name, out IntPtr sid);

            [DllImport("userenv.dll", CharSet = CharSet.Unicode)]
            internal static extern int DeleteAppContainerProfile(string name);

            [DllImport("userenv.dll", CharSet = CharSet.Unicode)]
            internal static extern int GetAppContainerFolderPath(string sid, out IntPtr path);

            [DllImport("advapi32.dll")]
            internal static extern IntPtr FreeSid(IntPtr sid);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previousValue, IntPtr returnSize);

            [DllImport("kernel32.dll")]
            internal static extern void DeleteProcThreadAttributeList(IntPtr list);

            [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            internal static extern bool CreateProcess(string applicationName, StringBuilder commandLine, IntPtr processAttributes, IntPtr threadAttributes,
                bool inheritHandles, uint creationFlags, IntPtr environment, string currentDirectory, ref STARTUPINFOEX startupInfo, out PROCESS_INFORMATION processInformation);

            [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            internal static extern IntPtr CreateJobObject(IntPtr attributes, string name);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool SetInformationJobObject(IntPtr job, int infoClass, IntPtr info, uint length);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool TerminateJobObject(IntPtr job, uint exitCode);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool TerminateProcess(IntPtr process, uint exitCode);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern uint ResumeThread(IntPtr thread);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool CloseHandle(IntPtr handle);
        }
    }
}
