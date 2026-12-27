using System;
using System.Diagnostics;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using PadForge.Common.Input;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A report that is handed to a device without a wait
    /// (<see cref="RawHidOutput.Start"/>), on a handle that Windows treats as a
    /// device's: a pipe of this test host without room for a byte, so a report
    /// is on its way until the test takes it.
    /// </summary>
    [Collection("PeripheralOutputStatics")]
    public sealed class RawReportStartTests : IDisposable
    {
        private readonly IDisposable _allowed = RealHidAccess.AllowForTest();
        private readonly string _name = "padforge-test-" + Guid.NewGuid().ToString("N");

        private string Device => @"\\.\pipe\" + _name;

        public void Dispose()
        {
            RawHidOutput.ResetDevice(Device);
            _allowed.Dispose();
        }

        private NamedPipeServerStream PluggedIn()
            => new(_name, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Message, PipeOptions.Asynchronous, 0, 0);

        private static byte[] Report(byte number) => new byte[] { 0, number, 0x80, 0, 0, 0, 0, 0 };

        /// <summary>The next report the device takes, or none once the other
        /// end is closed.</summary>
        private static async Task<byte[]> Next(NamedPipeServerStream device)
        {
            var report = new byte[32];
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            return report[..await device.ReadAsync(report, limit.Token)];
        }

        /// <summary>Runs a send that waits, while the device takes the
        /// report.</summary>
        private static async Task<T> Taken<T>(NamedPipeServerStream device, Func<T> send, byte number)
        {
            var sending = Task.Run(send);
            if (!device.IsConnected) await device.WaitForConnectionAsync();
            Assert.Equal(Report(number), await Next(device));
            return await sending;
        }

        /// <summary>A device that has taken its first report.</summary>
        private async Task<NamedPipeServerStream> Opened()
        {
            var device = PluggedIn();
            Assert.True(await Taken(device, () => RawHidOutput.Write(Device, Report(1)), 1));
            return device;
        }

        private static void Until(Func<bool> condition)
            => Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(30)));

        /// <summary>One report is on its way at a time. One that comes in the
        /// meantime is not sent, now or later.</summary>
        [Fact]
        public async Task AStartedReport_HoldsUpNobody()
        {
            using var device = await Opened();
            Assert.Equal(RawHidOutput.Started.Taken, RawHidOutput.Start(Device, Report(2)));
            Assert.Equal(RawHidOutput.Started.Busy, RawHidOutput.Start(Device, Report(3)));
            Assert.False(RawHidOutput.StartFailed(Device));
            Assert.Equal(Report(2), await Next(device));

            var fourth = RawHidOutput.Started.Busy;
            Until(() => (fourth = RawHidOutput.Start(Device, Report(4))) != RawHidOutput.Started.Busy);
            Assert.Equal(RawHidOutput.Started.Taken, fourth);
            Assert.Equal(Report(4), await Next(device));
            Until(() => !RawHidOutput.StartFailed(Device) && RawHidOutput.Start(Device, Report(5)) == RawHidOutput.Started.Taken);
            Assert.Equal(Report(5), await Next(device));
        }

        /// <summary>A stop that is waited for lands behind the level that is
        /// still on its way, and the device holds the stop. The device takes
        /// neither until the stop is waiting.</summary>
        [Fact]
        public async Task AWrite_LandsBehindAStartedReport()
        {
            using var device = await Opened();
            uint thread = 0;
            bool arrived = false;
            var stop = new Thread(() =>
            {
                Volatile.Write(ref thread, GetCurrentThreadId());
                arrived = RawHidOutput.Write(Device, Report(3));
            }) { IsBackground = true };
            Assert.Equal(RawHidOutput.Started.Taken, RawHidOutput.Start(Device, Report(2)));
            stop.Start();
            Until(() => WaitsForWindows(Volatile.Read(ref thread)));
            Assert.Equal(Report(2), await Next(device));
            Assert.Equal(Report(3), await Next(device));
            Assert.True(stop.Join(TimeSpan.FromSeconds(30)));
            Assert.True(arrived);
            Assert.False(RawHidOutput.StartFailed(Device));
        }

        /// <summary>Whether a thread of this test host waits in a call of
        /// Windows. The state of a .NET thread does not show such a
        /// wait.</summary>
        private static bool WaitsForWindows(uint thread)
        {
            using var host = Process.GetCurrentProcess();
            return host.Threads.Cast<ProcessThread>().Any(t => t.Id == thread
                && t.ThreadState == System.Diagnostics.ThreadState.Wait && t.WaitReason == ThreadWaitReason.UserRequest);
        }

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        /// <summary>A path that nothing was written to is opened by the first
        /// report, which is waited for. A path without a device takes
        /// none.</summary>
        [Fact]
        public async Task TheFirstReport_OpensTheDevice()
        {
            Assert.Equal(RawHidOutput.Started.Refused, RawHidOutput.Start(Device, Report(1)));
            using var device = PluggedIn();
            Assert.Equal(RawHidOutput.Started.Taken, await Taken(device, () => RawHidOutput.Start(Device, Report(1)), 1));
        }

        /// <summary>The device goes away with a report on its way. That report is
        /// known to be lost, and the next one opens the device anew when it is
        /// back.</summary>
        [Fact]
        public async Task AReportTheDeviceNeverTook_IsKnown()
        {
            var unplugged = await Opened();
            Assert.Equal(RawHidOutput.Started.Taken, RawHidOutput.Start(Device, Report(2)));
            unplugged.Dispose();
            Until(() => RawHidOutput.StartFailed(Device));
            Assert.Equal(RawHidOutput.Started.Refused, RawHidOutput.Start(Device, Report(3)));

            using var device = PluggedIn();
            Assert.Equal(RawHidOutput.Started.Taken, await Taken(device, () => RawHidOutput.Start(Device, Report(4)), 4));
            Assert.False(RawHidOutput.StartFailed(Device));
        }

        /// <summary>A report that the device leaves lying is taken back after the
        /// time any report may take, and does not arrive later.</summary>
        [Fact]
        public async Task AReportTheDeviceLeavesLying_IsTakenBack()
        {
            using var device = await Opened();
            Assert.Equal(RawHidOutput.Started.Taken, RawHidOutput.Start(Device, Report(2)));
            Until(() => RawHidOutput.StartFailed(Device));
            Assert.Equal(RawHidOutput.Started.Taken, await Taken(device, () => RawHidOutput.Start(Device, Report(3)), 3));
        }

        /// <summary>A device that PadForge closes gets no report behind its
        /// close.</summary>
        [Fact]
        public async Task ADeviceThatIsClosed_GetsNothingMore()
        {
            using var device = await Opened();
            Assert.Equal(RawHidOutput.Started.Taken, RawHidOutput.Start(Device, Report(2)));
            RawHidOutput.ResetDevice(Device);
            Assert.Empty(await Next(device));
        }
    }
}
