using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common.Scripting;
using Microsoft.Win32.SafeHandles;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling
{
    /// <summary>Tests of <see cref="SandboxPipe"/> and <see cref="OverlappedPipeStream"/>: data, end of stream and cancelling a blocked exchange.</summary>
    [TestFixture]
    public class SandboxPipeTests
    {
        private const int LimitMs = 3000;

        [Test]
        public async Task ReadAsync_ReturnsWhatTheChildWroteAndEndsAtItsExit()
        {
            using (SandboxPipe pipe = SandboxPipe.Create(parentReads: true))
            {
                var stream = (OverlappedPipeStream)pipe.DetachStream();
                try
                {
                    using (FileStream child = OpenChildEnd(pipe, FileAccess.Write))
                    {
                        byte[] data = Encoding.UTF8.GetBytes("hello\n");
                        child.Write(data, 0, data.Length);
                        child.Flush();
                    }

                    pipe.CloseChildCopy();

                    byte[] buffer = new byte[16];
                    int read = await stream.ReadAsync(buffer, 0, buffer.Length);
                    Assert.That(read, Is.EqualTo(6));
                    Assert.That(Encoding.UTF8.GetString(buffer, 0, read), Is.EqualTo("hello\n"));

                    Task<int> end = stream.ReadAsync(buffer, 0, buffer.Length);
                    Assert.That(Ends(end, LimitMs), Is.True, "closing the child end gives end of stream");
                    Assert.That(end.Result, Is.EqualTo(0));
                }
                finally
                {
                    stream.Dispose();
                }
            }
        }

        [Test]
        public void CancelPendingOperations_EndsAReadWaitingOnAnOpenWriter()
        {
            using (SandboxPipe pipe = SandboxPipe.Create(parentReads: true))
            {
                var stream = (OverlappedPipeStream)pipe.DetachStream();
                try
                {
                    Task<int> read = stream.ReadAsync(new byte[16], 0, 16, CancellationToken.None);
                    Assert.That(read.IsCompleted, Is.False, "no data yet and the child end is still open");

                    stream.CancelPendingOperations();

                    Assert.That(Ends(read, LimitMs), Is.True, "the cancelled read ends promptly");
                    Assert.That(read.IsCanceled, Is.True);
                }
                finally
                {
                    stream.Dispose();
                }
            }
        }

        [Test]
        public void Dispose_WithPendingReadAndOpenWriter_EndsWithinTheLimit()
        {
            using (SandboxPipe pipe = SandboxPipe.Create(parentReads: true))
            {
                var stream = (OverlappedPipeStream)pipe.DetachStream();
                Task<int> read = stream.ReadAsync(new byte[16], 0, 16, CancellationToken.None);
                Assert.That(read.IsCompleted, Is.False);

                var watch = Stopwatch.StartNew();
                stream.Dispose();
                watch.Stop();

                Assert.That(watch.ElapsedMilliseconds, Is.LessThan(LimitMs));
                Assert.That(read.IsCompleted, Is.True, "disposing the stream completes the pending read");
                Assert.That(read.IsCanceled, Is.True);
            }
        }

        [Test]
        public void CancelPendingOperations_EndsAWriteWaitingOnAFullPipe()
        {
            using (SandboxPipe pipe = SandboxPipe.Create(parentReads: false))
            {
                var stream = (OverlappedPipeStream)pipe.DetachStream();
                try
                {
                    byte[] data = new byte[1024 * 1024];
                    Task write = stream.WriteAsync(data, 0, data.Length, CancellationToken.None);
                    Assert.That(write.IsCompleted, Is.False, "the child end never reads, so the pipe buffer stays full");

                    stream.CancelPendingOperations();

                    Assert.That(Ends(write, LimitMs), Is.True, "the cancelled write ends promptly");
                    Assert.That(write.IsCanceled, Is.True);
                }
                finally
                {
                    stream.Dispose();
                }
            }
        }

        [Test]
        public void WriteAsync_ChildEndClosed_Fails()
        {
            using (SandboxPipe pipe = SandboxPipe.Create(parentReads: false))
            {
                var stream = (OverlappedPipeStream)pipe.DetachStream();
                try
                {
                    pipe.CloseChildCopy();
                    Task write = stream.WriteAsync(new byte[16], 0, 16, CancellationToken.None);

                    Assert.That(Ends(write, LimitMs), Is.True);
                    Assert.That(write.IsFaulted, Is.True);
                    Assert.That(write.Exception.GetBaseException(), Is.InstanceOf<IOException>());
                }
                finally
                {
                    stream.Dispose();
                }
            }
        }

        [Test]
        public void Read_Synchronous_ReturnsTheWrittenBytes()
        {
            using (SandboxPipe pipe = SandboxPipe.Create(parentReads: true))
            {
                var stream = (OverlappedPipeStream)pipe.DetachStream();
                try
                {
                    using (FileStream child = OpenChildEnd(pipe, FileAccess.Write))
                    {
                        byte[] data = Encoding.UTF8.GetBytes("abc");
                        child.Write(data, 0, data.Length);
                        child.Flush();
                    }

                    pipe.CloseChildCopy();

                    var buffer = new byte[8];
                    int read = stream.Read(buffer, 0, buffer.Length);

                    Assert.That(read, Is.EqualTo(3));
                    Assert.That(Encoding.UTF8.GetString(buffer, 0, read), Is.EqualTo("abc"));
                    Assert.That(stream.Read(buffer, 0, buffer.Length), Is.EqualTo(0));
                }
                finally
                {
                    stream.Dispose();
                }
            }
        }

        [Test]
        public void CancelPendingOperations_CalledBeforeAnyIo_IsHarmless()
        {
            using (SandboxPipe pipe = SandboxPipe.Create(parentReads: true))
            {
                var stream = (OverlappedPipeStream)pipe.DetachStream();
                stream.CancelPendingOperations();
                stream.CancelPendingOperations();

                byte[] buffer = new byte[4];
                using (FileStream child = OpenChildEnd(pipe, FileAccess.Write))
                {
                    byte[] data = Encoding.UTF8.GetBytes("xy");
                    child.Write(data, 0, data.Length);
                    child.Flush();
                }

                pipe.CloseChildCopy();

                Task<int> read = stream.ReadAsync(buffer, 0, buffer.Length);
                Assert.That(Ends(read, LimitMs), Is.True);
                Assert.That(read.Result, Is.EqualTo(2));
                stream.Dispose();
            }
        }

        [Test]
        public async Task ReadAsync_ManyPendingReads_LeaveNoEventHandles()
        {
            const int Reads = 300;
            using (SandboxPipe pipe = SandboxPipe.Create(parentReads: true))
            {
                var stream = pipe.DetachStream();
                try
                {
                    using (FileStream child = OpenChildEnd(pipe, FileAccess.Write))
                    {
                        var buffer = new byte[1];
                        GC.Collect();
                        GC.WaitForPendingFinalizers();
                        int before = Process.GetCurrentProcess().HandleCount;

                        for (int i = 0; i < Reads; i++)
                        {
                            Task<int> read = stream.ReadAsync(buffer, 0, 1, CancellationToken.None);
                            Assert.That(read.IsCompleted, Is.False, "the read waits for data");
                            child.WriteByte(1);
                            child.Flush();
                            Assert.That(await read, Is.EqualTo(1));
                        }

                        int growth = Process.GetCurrentProcess().HandleCount - before;
                        Assert.That(growth, Is.LessThan(Reads / 4), "each completed read releases its event without waiting for a GC");
                    }
                }
                finally
                {
                    stream.Dispose();
                }
            }
        }

        [Test]
        public void ReadAsync_CancelledToken_CancelsThePendingRead()
        {
            using (SandboxPipe pipe = SandboxPipe.Create(parentReads: true))
            using (var stop = new CancellationTokenSource())
            {
                var stream = pipe.DetachStream();
                try
                {
                    Task<int> read = stream.ReadAsync(new byte[4], 0, 4, stop.Token);
                    Assert.That(read.IsCompleted, Is.False);

                    stop.Cancel();

                    Assert.That(Ends(read, LimitMs), Is.True);
                    Assert.That(read.IsCanceled, Is.True);
                }
                finally
                {
                    stream.Dispose();
                }
            }
        }

        [Test]
        public void Stop_CancelsTheWriteInProgressAndRefusesLaterOnesWhileTheReaderStaysOpen()
        {
            using (SandboxPipe pipe = SandboxPipe.Create(parentReads: false))
            {
                var stream = pipe.DetachStream();
                try
                {
                    byte[] data = new byte[1024 * 1024];
                    Task first = stream.WriteAsync(data, 0, data.Length, CancellationToken.None);
                    Assert.That(first.IsCompleted, Is.False, "the child end never reads, so the pipe buffer stays full");

                    stream.Stop();

                    Assert.That(Ends(first, LimitMs), Is.True);
                    Assert.That(first.IsCanceled, Is.True);

                    Task later = stream.WriteAsync(data, 0, data.Length, CancellationToken.None);
                    Assert.That(later.IsCanceled, Is.True, "a write that starts after Stop never reaches the pipe");
                    Assert.Throws<OperationCanceledException>(() => stream.Write(data, 0, 1));
                }
                finally
                {
                    stream.Dispose();
                }
            }
        }

        [Test]
        public void ReadAndWrite_RangeThatOverflowsInt_IsRejectedBeforeAnyIo()
        {
            using (SandboxPipe reading = SandboxPipe.Create(parentReads: true))
            using (SandboxPipe writing = SandboxPipe.Create(parentReads: false))
            {
                var input = reading.DetachStream();
                var output = writing.DetachStream();
                try
                {
                    var buffer = new byte[16];

                    Assert.Throws<ArgumentOutOfRangeException>(() => input.Read(buffer, 1, int.MaxValue));
                    Assert.Throws<ArgumentOutOfRangeException>(() => { _ = input.ReadAsync(buffer, int.MaxValue, 2, CancellationToken.None); });
                    Assert.Throws<ArgumentOutOfRangeException>(() => output.Write(buffer, 8, int.MaxValue - 4));
                    Assert.Throws<ArgumentOutOfRangeException>(() => { _ = output.WriteAsync(buffer, 17, 0, CancellationToken.None); });
                }
                finally
                {
                    input.Dispose();
                    output.Dispose();
                }
            }
        }

        private static bool Ends(Task task, int milliseconds)
        {
            try
            {
                return task.Wait(milliseconds);
            }
            catch (AggregateException)
            {
                return true;
            }
        }

        [Test]
        public void ReadAsync_AfterDispose_Fails()
        {
            using (SandboxPipe pipe = SandboxPipe.Create(parentReads: true))
            {
                var stream = (OverlappedPipeStream)pipe.DetachStream();
                stream.Dispose();

                Task<int> read = stream.ReadAsync(new byte[4], 0, 4, CancellationToken.None);

                Assert.That(read.IsFaulted, Is.True);
                Assert.That(read.Exception.GetBaseException(), Is.InstanceOf<ObjectDisposedException>());
            }
        }

        private static FileStream OpenChildEnd(SandboxPipe pipe, FileAccess access)
        {
            return new FileStream(new SafeFileHandle(pipe.ChildHandle, ownsHandle: false), access, 4096, isAsync: false);
        }
    }
}
