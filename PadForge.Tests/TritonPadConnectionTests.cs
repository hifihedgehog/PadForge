using System;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using PadForge.Common.Input;
using Xunit;

namespace PadForge.Tests;

/// <summary>
/// The write ring and the report reader of a 2026 Steam Controller's stream
/// (<see cref="TritonPcmWriteRing"/>, <see cref="TritonReportReader"/>) over a
/// named pipe that stands for the pad. The pipe keeps nothing, so a report is
/// on its way until the pad's end reads it, as one is that waits for its turn
/// on the wire.
/// </summary>
public sealed class TritonPadConnectionTests : IDisposable
{
    private const int Length = 64;

    private readonly Pad _pad = new();

    public void Dispose() => _pad.Dispose();

    /// <summary>One connection: the handle PadForge writes to and reads from,
    /// and the pad's end of it.</summary>
    private sealed class Pad : IDisposable
    {
        private readonly NamedPipeServerStream _end;

        public Pad()
        {
            string name = "padforge-pad-" + Guid.NewGuid().ToString("N");
            _end = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0);
            // A handle of its own and no .NET stream, whose thread pool would
            // take the ring's writes for its own.
            Device = CreateFileW(@"\\.\pipe\" + name, 0xC0000000, 0, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
            Assert.NotEqual(new IntPtr(-1), Device);
            _end.WaitForConnection();
        }

        public IntPtr Device { get; }

        /// <summary>The next report that arrives.</summary>
        public byte[] Take()
        {
            var report = new byte[Length];
            using var limit = new CancellationTokenSource(10_000);
            for (int got = 0; got < Length;)
            {
                int read = _end.ReadAsync(report.AsMemory(got), limit.Token).AsTask().GetAwaiter().GetResult();
                Assert.True(read > 0, "the connection ended");
                got += read;
            }
            return report;
        }

        public void Say(params byte[] report)
        {
            using var limit = new CancellationTokenSource(10_000);
            _end.WriteAsync(report, limit.Token).AsTask().GetAwaiter().GetResult();
        }

        public void Leave() => _end.Dispose();

        public void Dispose()
        {
            _end.Dispose();
            CloseHandle(Device);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);
    }

    private static byte[] Report(byte number) => [.. Enumerable.Repeat(number, Length)];

    private static void Waiting(TritonPcmWriteRing ring, IntPtr device, int reports)
        => Assert.True(SpinWait.SpinUntil(() => ring.InFlight(device) == reports, 10_000), $"not {reports} on their way");

    // ── The write ring ──

    [Fact]
    public void Reports_LeaveInOrder_AndCountUntilTheyHave()
    {
        using var ring = new TritonPcmWriteRing(Length);
        for (byte n = 1; n <= 3; n++) Assert.True(ring.TrySubmit(_pad.Device, Report(n)));
        Assert.Equal(3, ring.InFlight(_pad.Device));
        for (byte n = 1; n <= 3; n++)
        {
            Assert.Equal(Report(n), _pad.Take());
            Waiting(ring, _pad.Device, 3 - n);
        }
        Assert.Equal(0, ring.HardFailures);
    }

    /// <summary>A report shorter than the pad's reports goes out at their
    /// length, and nothing of the one before it is left in it.</summary>
    [Fact]
    public void AShortReport_IsFilledUpWithZeros()
    {
        using var ring = new TritonPcmWriteRing(Length);
        for (byte n = 1; n <= TritonPcmWriteRing.Slots; n++)
        {
            Assert.True(ring.TrySubmit(_pad.Device, Report(n)));
            _pad.Take();
            Waiting(ring, _pad.Device, 0);
        }
        Assert.True(ring.TrySubmit(_pad.Device, [0x86, 2, 2, 0]));
        byte[] filledUp = [0x86, 2, 2, 0, .. new byte[Length - 4]];
        Assert.Equal(filledUp, _pad.Take());
    }

    /// <summary>Over Bluetooth one packet at a time is on its way, by cable as
    /// many as there are places.</summary>
    [Theory]
    [InlineData(1)]
    [InlineData(TritonPcmWriteRing.Slots)]
    public void NoMoreThanSoMany_AreOnTheirWay(int most)
    {
        using var ring = new TritonPcmWriteRing(Length);
        for (byte n = 1; n <= most; n++) Assert.True(ring.TrySubmit(_pad.Device, Report(n), most));
        Assert.False(ring.TrySubmit(_pad.Device, Report(100), most));
        Assert.Equal(Report(1), _pad.Take());
        Waiting(ring, _pad.Device, most - 1);
        Assert.True(ring.TrySubmit(_pad.Device, Report(200), most));
        // The one that was refused never left.
        for (byte n = 2; n <= most; n++) Assert.Equal(Report(n), _pad.Take());
        Assert.Equal(Report(200), _pad.Take());
    }

    /// <summary>A write that Windows refuses is not taken, so its caller keeps
    /// the packet. After four in a row the ring asks Windows no more, until an
    /// order got through beside it.</summary>
    [Fact]
    public void FourRefusedWrites_StopTheRing_UntilAnOrderGetsThrough()
    {
        using var ring = new TritonPcmWriteRing(Length);
        _pad.Leave();
        for (int i = 0; i < 4; i++) Assert.False(ring.TrySubmit(_pad.Device, Report(1)));
        Assert.Equal(4, ring.HardFailures);
        Assert.False(ring.TrySubmit(_pad.Device, Report(1)));
        Assert.Equal(4, ring.HardFailures);
        ring.Forgive();
        Assert.False(ring.TrySubmit(_pad.Device, Report(1)));
        Assert.Equal(5, ring.HardFailures);
    }

    /// <summary>A report that arrives ends the count of failures.</summary>
    [Fact]
    public void AReportThatArrives_EndsTheCount()
    {
        using var gone = new Pad();
        gone.Leave();
        using var ring = new TritonPcmWriteRing(Length);
        for (byte round = 1; round <= 3; round++)
        {
            for (int i = 0; i < 3; i++) Assert.False(ring.TrySubmit(gone.Device, Report(1)));
            Assert.True(ring.TrySubmit(_pad.Device, Report(round)), $"round {round}");
            Assert.Equal(Report(round), _pad.Take());
            Waiting(ring, _pad.Device, 0);
        }
        Assert.Equal(9, ring.HardFailures);
    }

    /// <summary>A report that was on its way when the pad left has
    /// failed.</summary>
    [Fact]
    public void AReportThatNeverArrives_HasFailed()
    {
        using var ring = new TritonPcmWriteRing(Length);
        Assert.True(ring.TrySubmit(_pad.Device, Report(1)));
        Assert.Equal(0, ring.HardFailures);
        _pad.Leave();
        Waiting(ring, _pad.Device, 0);
        Assert.Equal(1, ring.HardFailures);
    }

    // ── The report reader ──

    [Fact]
    public void AReport_IsReadWithItsLength_AndNoneIsNone()
    {
        using var reader = new TritonReportReader(_pad.Device, Length);
        Assert.True(reader.Next(0).IsEmpty);
        Assert.False(reader.Failed);
        _pad.Say(0x44, 1, 0x22);
        Assert.Equal(new byte[] { 0x44, 1, 0x22 }, reader.Next(10_000).ToArray());
        Assert.True(reader.Next(0).IsEmpty);
        _pad.Say(0x44, 0, 0x20);
        Assert.Equal(new byte[] { 0x44, 0, 0x20 }, reader.Next(10_000).ToArray());
        Assert.False(reader.Failed);
    }

    [Fact]
    public void APadThatLeft_SaysNothingMore()
    {
        using var reader = new TritonReportReader(_pad.Device, Length);
        Assert.True(reader.Next(0).IsEmpty);
        _pad.Leave();
        Assert.True(reader.Next(10_000).IsEmpty);
        Assert.True(reader.Failed);
        // One that begins now fails at once.
        using var later = new TritonReportReader(_pad.Device, Length);
        Assert.True(later.Next(0).IsEmpty);
        Assert.True(later.Failed);
    }

    /// <summary>A reader that is done takes its read back, so the pad's next
    /// report goes to the reader after it.</summary>
    [Fact]
    public void AReaderThatIsDone_TakesNoReportFromTheNext()
    {
        using (var first = new TritonReportReader(_pad.Device, Length)) Assert.True(first.Next(0).IsEmpty);
        using var second = new TritonReportReader(_pad.Device, Length);
        Assert.True(second.Next(0).IsEmpty);
        _pad.Say(0x44, 0, 0x20);
        Assert.Equal(new byte[] { 0x44, 0, 0x20 }, second.Next(10_000).ToArray());
    }
}
