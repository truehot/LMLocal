using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Core.Common;
using Microsoft.Win32.SafeHandles;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting
{
    /// <summary>A Win32 handle closed by <c>CloseHandle</c>; safe-handle marshaling keeps it open while a wait on it runs.</summary>
    internal sealed class SafeKernelHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeKernelHandle(IntPtr handle)
            : base(ownsHandle: true)
        {
            SetHandle(handle);
        }

        protected override bool ReleaseHandle() => SandboxHost.NativeMethods.CloseHandle(handle);
    }

    /// <summary>One sandbox pipe, connected before the process starts: the parent's overlapped stream and the child's synchronous inherited handle.</summary>
    internal sealed class SandboxPipe : IDisposable
    {
        private const int PipeBufferSize = 64 * 1024;

        private readonly SafeKernelHandle _child;
        private OverlappedPipeStream _stream;

        private SandboxPipe(SafeKernelHandle child, OverlappedPipeStream stream)
        {
            _child = child;
            _stream = stream;
        }

        /// <summary>The handle the script host inherits; valid until <see cref="CloseChildCopy"/>.</summary>
        public IntPtr ChildHandle => _child.DangerousGetHandle();

        /// <summary>Creates the pipe; <paramref name="parentReads"/> selects the direction: true for stdout and stderr, false for stdin.</summary>
        public static SandboxPipe Create(bool parentReads)
        {
            string name = @"\\.\pipe\lmlocal-script-" + Guid.NewGuid().ToString("N");
            uint openMode = (parentReads ? SandboxHost.NativeMethods.PIPE_ACCESS_INBOUND : SandboxHost.NativeMethods.PIPE_ACCESS_OUTBOUND) |
                            SandboxHost.NativeMethods.FILE_FLAG_FIRST_PIPE_INSTANCE |
                            SandboxHost.NativeMethods.FILE_FLAG_OVERLAPPED;
            uint pipeMode = SandboxHost.NativeMethods.PIPE_TYPE_BYTE | SandboxHost.NativeMethods.PIPE_READMODE_BYTE | SandboxHost.NativeMethods.PIPE_WAIT;

            IntPtr server = SandboxHost.NativeMethods.CreateNamedPipe(name, openMode, pipeMode, 1, PipeBufferSize, PipeBufferSize, 0, IntPtr.Zero);
            if (server == SandboxHost.InvalidHandleValue)
            {
                int error = Marshal.GetLastWin32Error();
                throw new SandboxException("The script host pipe could not be created: " + new Win32Exception(error).Message, SandboxHost.HResultFromWin32(error));
            }

            var serverHandle = new SafeKernelHandle(server);
            SafeKernelHandle child = null;
            try
            {
                var security = new SandboxHost.NativeMethods.SECURITY_ATTRIBUTES
                {
                    nLength = Marshal.SizeOf(typeof(SandboxHost.NativeMethods.SECURITY_ATTRIBUTES)),
                    bInheritHandle = true
                };
                IntPtr client = SandboxHost.NativeMethods.CreateFile(name,
                    parentReads ? SandboxHost.NativeMethods.GENERIC_WRITE : SandboxHost.NativeMethods.GENERIC_READ,
                    0, ref security, SandboxHost.NativeMethods.OPEN_EXISTING, 0, IntPtr.Zero);
                if (client == SandboxHost.InvalidHandleValue)
                {
                    int error = Marshal.GetLastWin32Error();
                    throw new SandboxException("The script host pipe could not be connected: " + new Win32Exception(error).Message, SandboxHost.HResultFromWin32(error));
                }

                child = new SafeKernelHandle(client);
                Connect(serverHandle);
                var stream = new OverlappedPipeStream(serverHandle, canRead: parentReads, canWrite: !parentReads);
                serverHandle = null;
                return new SandboxPipe(child, stream);
            }
            catch
            {
                child?.Dispose();
                throw;
            }
            finally
            {
                serverHandle?.Dispose();
            }
        }

        /// <summary>Closes the parent's copy of the child handle after CreateProcess inherited it, so the pipe ends when the script host exits.</summary>
        public void CloseChildCopy() => _child.Dispose();

        /// <summary>Hands the server stream to the process; this pipe then only owns the child handle.</summary>
        public OverlappedPipeStream DetachStream()
        {
            OverlappedPipeStream stream = _stream;
            _stream = null;
            return stream;
        }

        public void Dispose()
        {
            _child.Dispose();
            OverlappedPipeStream stream = _stream;
            _stream = null;
            stream?.Dispose();
        }

        /// <summary>Connects the server end after the client opened the pipe; a client that connected first reports ERROR_PIPE_CONNECTED, which is success.</summary>
        private static void Connect(SafeKernelHandle server)
        {
            using (var completed = new ManualResetEvent(false))
            {
                IntPtr overlapped = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(NativeOverlapped)));
                try
                {
                    var native = new NativeOverlapped { EventHandle = completed.SafeWaitHandle.DangerousGetHandle() };
                    Marshal.StructureToPtr(native, overlapped, false);

                    if (SandboxHost.NativeMethods.ConnectNamedPipe(server, overlapped))
                        return;

                    int error = Marshal.GetLastWin32Error();
                    if (error == SandboxHost.NativeMethods.ERROR_PIPE_CONNECTED)
                        return;
                    if (error != SandboxHost.NativeMethods.ERROR_IO_PENDING)
                        throw new SandboxException("The script host pipe could not be connected: " + new Win32Exception(error).Message, SandboxHost.HResultFromWin32(error));

                    completed.WaitOne();
                    if (!SandboxHost.NativeMethods.GetOverlappedResult(server, overlapped, out _, false))
                    {
                        error = Marshal.GetLastWin32Error();
                        if (error != SandboxHost.NativeMethods.ERROR_PIPE_CONNECTED)
                            throw new SandboxException("The script host pipe could not be connected: " + new Win32Exception(error).Message, SandboxHost.HResultFromWin32(error));
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(overlapped);
                }
            }
        }
    }

    /// <summary>A pipe stream over an overlapped handle: CancelIoEx ends any pending read or write, and the handle closes only after they complete.</summary>
    internal sealed class OverlappedPipeStream : Stream
    {
        private const int ErrorHandleEof = 38;
        private const int ErrorBrokenPipe = 109;
        private const int ErrorOperationAborted = 995;

        /// <summary>Time Dispose waits for the cancelled operations before it leaves closing the handle to the last of them.</summary>
        private const int DisposeWaitMs = 5000;

        private readonly SafeKernelHandle _handle;
        private readonly bool _canRead;
        private readonly bool _canWrite;
        private readonly object _sync = new object();
        private readonly ManualResetEventSlim _idle = new ManualResetEventSlim(true);
        private int _active;
        private bool _stopped;
        private bool _disposed;

        public OverlappedPipeStream(SafeKernelHandle handle, bool canRead, bool canWrite)
        {
            _handle = handle ?? throw new ArgumentNullException(nameof(handle));
            _canRead = canRead;
            _canWrite = canWrite;
        }

        public override bool CanRead => _canRead;

        public override bool CanWrite => _canWrite;

        public override bool CanSeek => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        /// <summary>Cancels the reads and writes in progress, so a read waiting on an open writer or a write waiting on a full pipe ends.</summary>
        public void CancelPendingOperations()
        {
            try
            {
                if (!_handle.IsClosed)
                    SandboxHost.NativeMethods.CancelIoEx(_handle, IntPtr.Zero);
            }
            catch (ObjectDisposedException)
            {
            }
        }

        /// <summary>Refuses every later read or write for good and cancels those in progress, so no exchange with a stopped host can start and block.</summary>
        public void Stop()
        {
            lock (_sync)
            {
                _stopped = true;
                CancelPendingOperations();
            }
        }

        public override void Flush()
        {
        }

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override int Read(byte[] buffer, int offset, int count)
        {
            Validate(buffer, offset, count, _canRead);
            return count == 0 ? 0 : Begin(buffer, offset, count, isRead: true).WaitForResult();
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Validate(buffer, offset, count, _canRead);
            return BeginAsync(buffer, offset, count, isRead: true, cancellationToken);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Validate(buffer, offset, count, _canWrite);
            if (count > 0)
                Begin(buffer, offset, count, isRead: false).WaitForResult();
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Validate(buffer, offset, count, _canWrite);
            return BeginAsync(buffer, offset, count, isRead: false, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                bool first;
                lock (_sync)
                {
                    first = !_disposed;
                    _disposed = true;
                }

                if (first)
                {
                    CancelPendingOperations();
                    if (!_idle.Wait(DisposeWaitMs))
                        InternalLogger.Warn("A script host pipe operation did not end after it was cancelled; the pipe is closed when it completes.");
                    CloseWhenIdle();
                }
            }

            base.Dispose(disposing);
        }

        private static void Validate(byte[] buffer, int offset, int count, bool allowed)
        {
            if (buffer == null)
                throw new ArgumentNullException(nameof(buffer));
            if (offset < 0 || count < 0 || count > buffer.Length - offset)
                throw new ArgumentOutOfRangeException(nameof(count));
            if (!allowed)
                throw new NotSupportedException();
        }

        private Task<int> BeginAsync(byte[] buffer, int offset, int count, bool isRead, CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
                return Task.FromCanceled<int>(cancellationToken);
            if (count == 0)
                return Task.FromResult(0);

            IoOperation operation;
            try
            {
                operation = Begin(buffer, offset, count, isRead);
            }
            catch (ObjectDisposedException ex)
            {
                return Task.FromException<int>(ex);
            }
            catch (OperationCanceledException)
            {
                var stopped = new TaskCompletionSource<int>();
                stopped.SetCanceled();
                return stopped.Task;
            }

            return operation.WaitAsync(cancellationToken);
        }

        /// <summary>Issues the read or write; the stream counts it as active until it completes, so Dispose waits for it.</summary>
        private IoOperation Begin(byte[] buffer, int offset, int count, bool isRead)
        {
            var operation = new IoOperation(this, buffer, offset, count, isRead);
            lock (_sync)
            {
                if (_disposed)
                    throw new ObjectDisposedException(GetType().Name);
                if (_stopped)
                    throw new OperationCanceledException("The script host pipe was stopped.");

                _active++;
                _idle.Reset();
                try
                {
                    operation.Begin();
                }
                catch
                {
                    operation.Release();
                    FinishOperation();
                    throw;
                }
            }

            return operation;
        }

        private void FinishOperation()
        {
            bool close;
            lock (_sync)
            {
                _active--;
                if (_active == 0)
                    _idle.Set();
                close = _active == 0 && _disposed;
            }

            if (close)
                _handle.Dispose();
        }

        /// <summary>Closes the handle once no operation uses it; an operation still running after Dispose closes it when it completes.</summary>
        private void CloseWhenIdle()
        {
            bool idle;
            lock (_sync)
                idle = _active == 0;

            if (idle)
                _handle.Dispose();
        }

        /// <summary>One overlapped read or write; the pinned buffer, the OVERLAPPED, the event and the thread-pool wait live until it completes.</summary>
        private sealed class IoOperation
        {
            private static readonly int OverlappedSize = Marshal.SizeOf(typeof(NativeOverlapped));

            private readonly OverlappedPipeStream _owner;
            private readonly byte[] _buffer;
            private readonly int _offset;
            private readonly int _count;
            private readonly bool _isRead;
            private readonly object _gate = new object();
            private GCHandle _pin;
            private ManualResetEvent _event;
            private IntPtr _overlapped;
            private RegisteredWaitHandle _wait;
            private CancellationTokenRegistration _registration;
            private TaskCompletionSource<int> _completion;
            private CancellationToken _token;
            private bool _pending;
            private bool _completed;
            private int _resultBytes;
            private int _error;

            public IoOperation(OverlappedPipeStream owner, byte[] buffer, int offset, int count, bool isRead)
            {
                _owner = owner;
                _buffer = buffer;
                _offset = offset;
                _count = count;
                _isRead = isRead;
            }

            /// <summary>Issues the operation; it either completes at once or stays pending until its event is set.</summary>
            public void Begin()
            {
                _event = new ManualResetEvent(false);
                _overlapped = Marshal.AllocHGlobal(OverlappedSize);
                var native = new NativeOverlapped { EventHandle = _event.SafeWaitHandle.DangerousGetHandle() };
                Marshal.StructureToPtr(native, _overlapped, false);
                _pin = GCHandle.Alloc(_buffer, GCHandleType.Pinned);
                IntPtr data = Marshal.UnsafeAddrOfPinnedArrayElement(_buffer, _offset);

                bool ok = _isRead
                    ? SandboxHost.NativeMethods.ReadFile(_owner._handle, data, (uint)_count, IntPtr.Zero, _overlapped)
                    : SandboxHost.NativeMethods.WriteFile(_owner._handle, data, (uint)_count, IntPtr.Zero, _overlapped);
                int error = ok ? 0 : Marshal.GetLastWin32Error();
                if (error == SandboxHost.NativeMethods.ERROR_IO_PENDING)
                {
                    _pending = true;
                    return;
                }

                if (ok)
                    Collect();
                else
                    _error = error;
            }

            /// <summary>Blocks until the operation completes; returns the bytes transferred, 0 at the end of the stream.</summary>
            public int WaitForResult()
            {
                if (_pending)
                {
                    _event.WaitOne();
                    Collect();
                }

                Finish();
                Exception failure = CreateFailure();
                if (failure != null)
                    throw failure;

                return _resultBytes;
            }

            /// <summary>Completes the task from a thread-pool wait on the event, so no thread blocks; a cancelled token cancels the I/O.</summary>
            public Task<int> WaitAsync(CancellationToken token)
            {
                _token = token;
                var completion = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                _completion = completion;
                if (!_pending)
                {
                    Finish();
                    return completion.Task;
                }

                if (token.CanBeCanceled)
                {
                    CancellationTokenRegistration registration = token.Register(state => ((IoOperation)state).Cancel(), this, useSynchronizationContext: false);
                    lock (_gate)
                        _registration = registration;
                }

                RegisteredWaitHandle wait = ThreadPool.RegisterWaitForSingleObject(_event, (state, timedOut) => ((IoOperation)state).OnSignaled(), this, Timeout.Infinite, executeOnlyOnce: true);
                bool completed;
                lock (_gate)
                {
                    completed = _completed;
                    if (!completed)
                        _wait = wait;
                }

                if (completed)
                    wait.Unregister(null);

                return completion.Task;
            }

            public void Release()
            {
                if (_pin.IsAllocated)
                    _pin.Free();
                if (_overlapped != IntPtr.Zero)
                {
                    Marshal.FreeHGlobal(_overlapped);
                    _overlapped = IntPtr.Zero;
                }
                if (_event != null)
                {
                    _event.Dispose();
                    _event = null;
                }
            }

            private void Cancel()
            {
                lock (_gate)
                {
                    if (_completed || _overlapped == IntPtr.Zero)
                        return;

                    SandboxHost.NativeMethods.CancelIoEx(_owner._handle, _overlapped);
                }
            }

            private void OnSignaled()
            {
                Collect();
                Finish();
            }

            /// <summary>Takes the byte count or the error from the OVERLAPPED, the documented source even for an operation that completed at once.</summary>
            private void Collect()
            {
                lock (_gate)
                {
                    if (_completed)
                        return;

                    if (SandboxHost.NativeMethods.GetOverlappedResult(_owner._handle, _overlapped, out uint bytes, false))
                    {
                        _resultBytes = (int)bytes;
                        _error = 0;
                    }
                    else
                    {
                        _error = Marshal.GetLastWin32Error();
                    }
                }
            }

            /// <summary>Releases the wait, the token registration and the native memory exactly once, then completes the task.</summary>
            private void Finish()
            {
                RegisteredWaitHandle wait;
                CancellationTokenRegistration registration;
                lock (_gate)
                {
                    if (_completed)
                        return;

                    _completed = true;
                    wait = _wait;
                    _wait = null;
                    registration = _registration;
                    _registration = default;
                }

                wait?.Unregister(null);
                registration.Dispose();
                Release();

                if (_isRead && (_error == ErrorBrokenPipe || _error == ErrorHandleEof))
                {
                    _error = 0;
                    _resultBytes = 0;
                }

                if (_completion != null)
                    Complete();
                _owner.FinishOperation();
            }

            private void Complete()
            {
                Exception failure = CreateFailure();
                if (failure == null)
                    _completion.TrySetResult(_resultBytes);
                else if (failure is OperationCanceledException)
                    _completion.TrySetCanceled(_token.IsCancellationRequested ? _token : CancellationToken.None);
                else
                    _completion.TrySetException(failure);
            }

            /// <summary>The exception of a failed operation; null on success and at the end of the stream.</summary>
            private Exception CreateFailure()
            {
                if (_error == 0)
                    return null;
                if (_error == ErrorOperationAborted)
                    return new OperationCanceledException(_token.IsCancellationRequested ? _token : CancellationToken.None);

                return new IOException(new Win32Exception(_error).Message, SandboxHost.HResultFromWin32(_error));
            }
        }
    }
}
