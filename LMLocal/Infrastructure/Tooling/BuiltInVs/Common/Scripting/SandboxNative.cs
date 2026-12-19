using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using LMLocal.Core.Common;
using Microsoft.Win32.SafeHandles;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting
{
    /// <summary>A Win32 step of the sandbox failed; <see cref="Exception.HResult"/> carries the code shown in the Scripts dialog.</summary>
    internal sealed class SandboxException : Exception
    {
        public SandboxException(string message, int hresult)
            : base(message)
        {
            HResult = hresult;
        }
    }

    /// <summary>How one wait for the script host process ended.</summary>
    internal enum SandboxWaitResult
    {
        Exited,
        TimedOut,
        Failed,
        Interrupted
    }

    /// <summary>One script host process inside the AppContainer and its Job Object; disposing it kills the process.</summary>
    internal interface ISandboxProcess : IDisposable
    {
        Stream StandardInput { get; }

        Stream StandardOutput { get; }

        Stream StandardError { get; }

        /// <summary>Kills the process through its Job Object.</summary>
        void Kill();

        /// <summary>Stops stdin and stdout for good and cancels the pending stderr read, so no exchange with a stopped host starts or stays blocked.</summary>
        void StopIo();

        /// <summary>Waits until the process exits, the time limit passes or <paramref name="interrupt"/> is set, whichever comes first.</summary>
        SandboxWaitResult WaitForExit(int milliseconds, WaitHandle interrupt = null);

        /// <summary>Exit code once the process has exited; null while it runs.</summary>
        uint? ExitCode { get; }
    }

    /// <summary>The Windows side of the sandbox, separated so the sandbox logic can be tested without AppContainers.</summary>
    internal interface ISandboxHost
    {
        /// <summary>Creates the AppContainer profile or finds the existing one; returns the container SID.</summary>
        string EnsureProfile(string profileName);

        void DeleteProfile(string profileName);

        /// <summary>The container's own folder (<c>...\Packages\&lt;name&gt;\AC</c>); its <c>Temp</c> is the script's TEMP.</summary>
        string GetContainerFolder(string sid);

        /// <summary>Gives the container read and execute on a folder unless the ACE is already there.</summary>
        void EnsureReadAndExecute(string folder, string sid);

        /// <summary>Starts the executable suspended in the AppContainer, puts it into a new Job Object and resumes it; a cancelled token leaves nothing behind.</summary>
        ISandboxProcess Start(string executablePath, string arguments, string sid, long memoryLimitBytes, CancellationToken cancellationToken);
    }

    /// <summary>
    /// AppContainer without capabilities + Job Object (kill on close, one process, memory limit), with only the three pipe
    /// handles inherited and a minimal environment block.
    /// </summary>
    internal sealed class SandboxHost : ISandboxHost
    {
        private const uint Infinite = 0xFFFFFFFF;

        /// <summary>The value CreateNamedPipe and CreateFile return on failure.</summary>
        internal static readonly IntPtr InvalidHandleValue = new IntPtr(-1);

        /// <summary>HRESULT of a Win32 error code, as <c>Marshal.GetHRForLastWin32Error</c> gives it.</summary>
        internal static int HResultFromWin32(int error) => unchecked((int)(0x80070000u | (uint)error));

        /// <summary>The wait argument of WaitForSingleObject: any negative value is Timeout.Infinite, not an instant check.</summary>
        internal static uint ToWaitMilliseconds(int milliseconds)
        {
            return milliseconds < 0 ? Infinite : (uint)milliseconds;
        }

        /// <summary>Maps the result of a wait on the process and, second, the interrupt handle to a process wait outcome.</summary>
        internal static SandboxWaitResult ToWaitResult(uint waitResult)
        {
            switch (waitResult)
            {
                case NativeMethods.WAIT_OBJECT_0:
                    return SandboxWaitResult.Exited;
                case NativeMethods.WAIT_OBJECT_0 + 1:
                    return SandboxWaitResult.Interrupted;
                case NativeMethods.WAIT_TIMEOUT:
                    return SandboxWaitResult.TimedOut;
                default:
                    return SandboxWaitResult.Failed;
            }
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
            int hr = NativeMethods.CreateAppContainerProfile(profileName, profileName, "LMLocal script sandbox", IntPtr.Zero, 0, out IntPtr sid);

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
            int hr = NativeMethods.GetAppContainerFolderPath(sid, out IntPtr path);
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

        public ISandboxProcess Start(string executablePath, string arguments, string sid, long memoryLimitBytes, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();

            SandboxPipe stdin = null;
            SandboxPipe stdout = null;
            SandboxPipe stderr = null;
            SafeKernelHandle job = null;
            SafeKernelHandle processHandle = null;
            bool processCreated = false;
            bool processInJob = false;
            IntPtr attributeList = IntPtr.Zero;
            IntPtr capabilities = IntPtr.Zero;
            IntPtr handleList = IntPtr.Zero;
            IntPtr environment = IntPtr.Zero;
            GCHandle sidHandle = default;
            var info = default(NativeMethods.PROCESS_INFORMATION);

            try
            {
                stdin = SandboxPipe.Create(parentReads: false);
                stdout = SandboxPipe.Create(parentReads: true);
                stderr = SandboxPipe.Create(parentReads: true);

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
                    stdin.ChildHandle,
                    stdout.ChildHandle,
                    stderr.ChildHandle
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

                cancellationToken.ThrowIfCancellationRequested();

                bool created = NativeMethods.CreateProcess(null, commandLine, IntPtr.Zero, IntPtr.Zero, true, flags, environment,
                    Path.GetDirectoryName(executablePath), ref startup, out info);
                int createError = created ? 0 : Marshal.GetLastWin32Error();

                stdin.CloseChildCopy();
                stdout.CloseChildCopy();
                stderr.CloseChildCopy();

                if (!created)
                    throw new SandboxException("The script host could not be started: " + new Win32Exception(createError).Message, HResultFromWin32(createError));

                processCreated = true;
                processHandle = new SafeKernelHandle(info.hProcess);
                info.hProcess = IntPtr.Zero;

                if (!NativeMethods.AssignProcessToJobObject(job, processHandle))
                {
                    int error = Marshal.GetLastWin32Error();
                    throw new SandboxException("The script host could not be put into its Job Object.", HResultFromWin32(error));
                }

                processInJob = true;

                cancellationToken.ThrowIfCancellationRequested();

                if (NativeMethods.ResumeThread(info.hThread) == NativeMethods.RESUME_FAILED)
                {
                    int error = Marshal.GetLastWin32Error();
                    throw new SandboxException("The script host could not be resumed.", HResultFromWin32(error));
                }

                var process = new SandboxProcess(job, processHandle, stdin.DetachStream(), stdout.DetachStream(), stderr.DetachStream());
                job = null;
                processHandle = null;
                stdin = null;
                stdout = null;
                stderr = null;
                return process;
            }
            finally
            {
                if (info.hThread != IntPtr.Zero)
                    NativeMethods.CloseHandle(info.hThread);
                if (processHandle != null)
                {
                    if (processCreated)
                    {
                        if (processInJob && job != null)
                            NativeMethods.TerminateJobObject(job, 1);
                        else
                            NativeMethods.TerminateProcess(processHandle, 1);
                    }

                    processHandle.Dispose();
                }

                job?.Dispose();
                stdin?.Dispose();
                stdout?.Dispose();
                stderr?.Dispose();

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

        /// <summary>Creates the Job Object with its limits; the caller owns the returned handle and a failed setup closes it.</summary>
        private static SafeKernelHandle CreateJob(long memoryLimitBytes)
        {
            IntPtr raw = NativeMethods.CreateJobObject(IntPtr.Zero, null);
            if (raw == IntPtr.Zero)
            {
                int error = Marshal.GetLastWin32Error();
                throw new SandboxException("The Job Object could not be created.", HResultFromWin32(error));
            }

            var job = new SafeKernelHandle(raw);
            try
            {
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
                        int error = Marshal.GetLastWin32Error();
                        throw new SandboxException("The Job Object limits could not be set.", HResultFromWin32(error));
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }

                return job;
            }
            catch
            {
                job.Dispose();
                throw;
            }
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
            private readonly SafeKernelHandle _job;
            private readonly OverlappedPipeStream _stdin;
            private readonly OverlappedPipeStream _stdout;
            private readonly OverlappedPipeStream _stderr;
            private SafeKernelHandle _process;
            private int _disposed;

            internal SandboxProcess(SafeKernelHandle job, SafeKernelHandle process, OverlappedPipeStream stdin, OverlappedPipeStream stdout, OverlappedPipeStream stderr)
            {
                _job = job;
                _process = process;
                _stdin = stdin;
                _stdout = stdout;
                _stderr = stderr;
            }

            public Stream StandardInput => _stdin;

            public Stream StandardOutput => _stdout;

            public Stream StandardError => _stderr;

            public uint? ExitCode
            {
                get
                {
                    SafeKernelHandle process = Volatile.Read(ref _process);
                    if (process == null || process.IsClosed || process.IsInvalid)
                        return null;

                    try
                    {
                        if (!NativeMethods.GetExitCodeProcess(process, out uint code) || code == NativeMethods.STILL_ACTIVE)
                            return null;

                        return code;
                    }
                    catch (ObjectDisposedException)
                    {
                        return null;
                    }
                }
            }

            public void Kill()
            {
                SafeKernelHandle job = _job;
                if (job == null || job.IsClosed || job.IsInvalid)
                    return;

                try
                {
                    if (NativeMethods.TerminateJobObject(job, 1))
                        return;
                }
                catch (ObjectDisposedException)
                {
                    return;
                }

                int error = Marshal.GetLastWin32Error();
                if (HasExited())
                    return;

                InternalLogger.Warn("The script host could not be terminated: " + new Win32Exception(error).Message +
                                    " (0x" + error.ToString("X8", CultureInfo.InvariantCulture) + ").");
            }

            public void StopIo()
            {
                _stdin.Stop();
                _stdout.Stop();
                _stderr.CancelPendingOperations();
            }

            public SandboxWaitResult WaitForExit(int milliseconds, WaitHandle interrupt = null)
            {
                SafeKernelHandle process = Volatile.Read(ref _process);
                if (process == null || process.IsClosed || process.IsInvalid)
                    return SandboxWaitResult.Exited;

                SafeWaitHandle signal = null;
                bool processAdded = false;
                bool signalAdded = false;
                uint wait;
                int error;
                try
                {
                    if (interrupt == null)
                    {
                        wait = NativeMethods.WaitForSingleObject(process, ToWaitMilliseconds(milliseconds));
                        error = wait == NativeMethods.WAIT_FAILED ? Marshal.GetLastWin32Error() : 0;
                    }
                    else
                    {
                        signal = interrupt.SafeWaitHandle;
                        signal.DangerousAddRef(ref signalAdded);
                        process.DangerousAddRef(ref processAdded);
                        IntPtr[] handles = { process.DangerousGetHandle(), signal.DangerousGetHandle() };
                        wait = NativeMethods.WaitForMultipleObjects((uint)handles.Length, handles, false, ToWaitMilliseconds(milliseconds));
                        error = wait == NativeMethods.WAIT_FAILED ? Marshal.GetLastWin32Error() : 0;
                    }
                }
                catch (ObjectDisposedException)
                {
                    return interrupt != null && !signalAdded ? SandboxWaitResult.Interrupted : SandboxWaitResult.Exited;
                }
                finally
                {
                    if (processAdded)
                        process.DangerousRelease();
                    if (signalAdded)
                        signal.DangerousRelease();
                }

                if (wait == NativeMethods.WAIT_FAILED)
                {
                    InternalLogger.Warn("Waiting for the script host failed: " + new Win32Exception(error).Message +
                                        " (0x" + error.ToString("X8", CultureInfo.InvariantCulture) + ").");
                }

                return ToWaitResult(wait);
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                    return;

                Kill();
                StopIo();
                DisposeQuietly(_stdin);
                DisposeQuietly(_stdout);
                DisposeQuietly(_stderr);

                SafeKernelHandle process = Interlocked.Exchange(ref _process, null);
                process?.Dispose();
                _job.Dispose();
            }

            private bool HasExited()
            {
                SafeKernelHandle process = Volatile.Read(ref _process);
                if (process == null || process.IsClosed || process.IsInvalid)
                    return true;

                try
                {
                    return NativeMethods.GetExitCodeProcess(process, out uint code) && code != NativeMethods.STILL_ACTIVE;
                }
                catch (ObjectDisposedException)
                {
                    return true;
                }
            }

            private static void DisposeQuietly(Stream stream)
            {
                try
                {
                    stream.Dispose();
                }
                catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
                {
                    InternalLogger.Debug("A script host pipe was already closed: " + ex.Message);
                }
            }
        }

        internal static class NativeMethods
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
            internal const uint WAIT_OBJECT_0 = 0;
            internal const uint WAIT_TIMEOUT = 0x00000102;
            internal const uint WAIT_FAILED = 0xFFFFFFFF;
            internal const uint RESUME_FAILED = 0xFFFFFFFF;
            internal const uint PIPE_ACCESS_INBOUND = 0x00000001;
            internal const uint PIPE_ACCESS_OUTBOUND = 0x00000002;
            internal const uint FILE_FLAG_FIRST_PIPE_INSTANCE = 0x00080000;
            internal const uint FILE_FLAG_OVERLAPPED = 0x40000000;
            internal const uint PIPE_TYPE_BYTE = 0x00000000;
            internal const uint PIPE_READMODE_BYTE = 0x00000000;
            internal const uint PIPE_WAIT = 0x00000000;
            internal const int ERROR_PIPE_CONNECTED = 535;
            internal const int ERROR_IO_PENDING = 997;
            internal const uint GENERIC_READ = 0x80000000;
            internal const uint GENERIC_WRITE = 0x40000000;
            internal const uint OPEN_EXISTING = 3;

            [StructLayout(LayoutKind.Sequential)]
            internal struct SECURITY_ATTRIBUTES
            {
                public int nLength;
                public IntPtr lpSecurityDescriptor;
                [MarshalAs(UnmanagedType.Bool)]
                public bool bInheritHandle;
            }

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
            internal static extern bool SetInformationJobObject(SafeKernelHandle job, int infoClass, IntPtr info, uint length);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool AssignProcessToJobObject(SafeKernelHandle job, SafeKernelHandle process);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool TerminateJobObject(SafeKernelHandle job, uint exitCode);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool TerminateProcess(SafeKernelHandle process, uint exitCode);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern uint ResumeThread(IntPtr thread);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern uint WaitForSingleObject(SafeKernelHandle handle, uint milliseconds);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern uint WaitForMultipleObjects(uint count, IntPtr[] handles, bool waitAll, uint milliseconds);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool GetExitCodeProcess(SafeKernelHandle process, out uint exitCode);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool CloseHandle(IntPtr handle);

            [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            internal static extern IntPtr CreateNamedPipe(string name, uint openMode, uint pipeMode, uint maxInstances, uint outBufferSize, uint inBufferSize, uint defaultTimeout, IntPtr securityAttributes);

            [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            internal static extern IntPtr CreateFile(string name, uint access, uint share, ref SECURITY_ATTRIBUTES security, uint disposition, uint flags, IntPtr template);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool ConnectNamedPipe(SafeKernelHandle pipe, IntPtr overlapped);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool ReadFile(SafeKernelHandle file, IntPtr buffer, uint count, IntPtr read, IntPtr overlapped);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool WriteFile(SafeKernelHandle file, IntPtr buffer, uint count, IntPtr written, IntPtr overlapped);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool GetOverlappedResult(SafeKernelHandle file, IntPtr overlapped, out uint transferred, bool wait);

            [DllImport("kernel32.dll", SetLastError = true)]
            internal static extern bool CancelIoEx(SafeKernelHandle file, IntPtr overlapped);
        }
    }
}
