using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using PadForge.Engine;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The touchpad reader takes reports in the background only
    /// while it listens, keeps its arrival and removal notices either way,
    /// and lists a touchpad that has sent no report. The reader's calls to
    /// Windows go through a scripted registration and device list, so no
    /// touchpad of the PC is reached.</summary>
    public class PtpListenTests
    {
        private const uint Remove = 0x00000001, InputSink = 0x00000100, DevNotify = 0x00002000;
        private const uint WM_INPUT_DEVICE_CHANGE = 0x00FE;
        private const int GIDC_ARRIVAL = 1;

        [DllImport("user32.dll")]
        private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        /// <summary>The registrations the reader asked for, the HID
        /// collections present and the touchpads among them.</summary>
        private sealed class ScriptedRawInput
        {
            public readonly ConcurrentQueue<uint> Calls = new();
            public volatile Func<uint, int> Error = _ => 0;
            public volatile IntPtr[] Handles = Array.Empty<IntPtr>();
            public readonly ConcurrentDictionary<IntPtr, string> Pads = new();

            public int Register(uint flags, IntPtr window)
            {
                Calls.Enqueue(flags);
                return Error(flags);
            }

            public PrecisionTouchpadReader.PtpDeviceState At(IntPtr handle)
                => Pads.TryGetValue(handle, out string path)
                    ? new PrecisionTouchpadReader.PtpDeviceState { DevicePath = path, Name = "Bench Touchpad", VendorId = 0x06CB, ProductId = 0xCE26 }
                    : null;
        }

        private static PrecisionTouchpadReader Started(ScriptedRawInput windows, Func<string, bool> own = null)
        {
            var reader = new PrecisionTouchpadReader(own, windows.Register, () => windows.Handles, windows.At);
            reader.Start();
            Assert.True(SpinWait.SpinUntil(() => reader.IsAvailable, 30000), "the reader registered");
            return reader;
        }

        private static void Calls(ScriptedRawInput windows, params uint[] expected)
        {
            Assert.True(SpinWait.SpinUntil(() => windows.Calls.Count >= expected.Length, 30000), "the loop registered again");
            Assert.Equal(expected, windows.Calls);
        }

        [Fact]
        public void Listening_RegistersForBackgroundReports_AndNotices()
        {
            Assert.Equal(InputSink | DevNotify, PrecisionTouchpadReader.RegistrationFlags(true));
            Assert.Equal(DevNotify, PrecisionTouchpadReader.RegistrationFlags(false));
        }

        [Fact]
        public void AReaderListensFromTheStart()
        {
            using var reader = new PrecisionTouchpadReader();
            Assert.True(reader.Listening);
            reader.SetListening(false);
            Assert.False(reader.Listening);
            reader.SetListening(true);
            Assert.True(reader.Listening);
        }

        /// <summary>Turning listening off takes the usage away and registers
        /// it for notices alone, and turning it on registers it for
        /// background reports again, on the reader's own loop.</summary>
        [Fact]
        public void TurningListeningOff_RegistersTheUsageForNoticesAlone_AndOnAgain()
        {
            var windows = new ScriptedRawInput();
            using var reader = Started(windows);
            Calls(windows, InputSink | DevNotify);
            reader.SetListening(false);
            Calls(windows, InputSink | DevNotify, Remove, DevNotify);
            reader.SetListening(true);
            Calls(windows, InputSink | DevNotify, Remove, DevNotify, Remove, InputSink | DevNotify);
        }

        /// <summary>A change Windows refuses registers the flags the usage
        /// had again, so the loop is never left with no registration, and
        /// the next change starts from it.</summary>
        [Fact]
        public void ARefusedChange_RegistersTheFlagsTheUsageHad()
        {
            var windows = new ScriptedRawInput { Error = flags => flags == DevNotify ? 87 : 0 };
            using var reader = Started(windows);
            reader.SetListening(false);
            Calls(windows, InputSink | DevNotify, Remove, DevNotify, InputSink | DevNotify);
            reader.SetListening(true);
            Calls(windows, InputSink | DevNotify, Remove, DevNotify, InputSink | DevNotify, Remove, InputSink | DevNotify);
        }

        /// <summary>A touchpad is listed when the usage is registered and
        /// when Windows reports its arrival, before it sends any report, so
        /// one the user moves the pointer with while the reader does not
        /// listen is on the Devices page. HIDMaestro's own touchpad and a
        /// collection that is no touchpad are not listed.</summary>
        [Fact]
        public void ATouchpadIsListed_WhenTheUsageIsRegistered_AndWhenItArrives()
        {
            const string first = @"\\?\HID#VID_06CB&PID_CE26&Col02#5&2f8d3a1&0&0001#{4d1e55b2-f16f-11cf-88cb-001111000030}";
            const string second = @"\\?\HID#VID_06CB&PID_CE26&Col02#5&2f8d3a1&0&0002#{4d1e55b2-f16f-11cf-88cb-001111000030}";
            const string third = @"\\?\HID#VID_06CB&PID_CE26&Col02#5&2f8d3a1&0&0003#{4d1e55b2-f16f-11cf-88cb-001111000030}";
            const string own = @"\\?\HID#HIDMAESTRO&VID_045E&PID_0B13#2&1a2b3c4d&0&0000#{4d1e55b2-f16f-11cf-88cb-001111000030}";
            var windows = new ScriptedRawInput();
            windows.Pads[(IntPtr)0x5001] = first;
            windows.Pads[(IntPtr)0x5009] = own;
            windows.Handles = new[] { (IntPtr)0x5001, (IntPtr)0x5009, (IntPtr)0x5100 };
            using var reader = Started(windows, path => path.Contains("HIDMAESTRO", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(new[] { first }, reader.GetDevices().Select(d => d.path));
            var listed = reader.GetDevices().Single();
            Assert.Equal(((IntPtr)0x5001, "Bench Touchpad", (ushort)0x06CB, (ushort)0xCE26), (listed.handle, listed.name, listed.vid, listed.pid));

            // With listening off, a touchpad plugged in is listed by its
            // arrival notice.
            reader.SetListening(false);
            Calls(windows, InputSink | DevNotify, Remove, DevNotify);
            windows.Pads[(IntPtr)0x5002] = second;
            Assert.True(PostMessageW(reader.WindowForTest, WM_INPUT_DEVICE_CHANGE, (IntPtr)GIDC_ARRIVAL, (IntPtr)0x5002));
            Assert.True(SpinWait.SpinUntil(() => reader.GetDevices().Any(d => d.path == second), 30000), "the arrival listed the touchpad");

            // A registration lists one present that no notice named.
            windows.Pads[(IntPtr)0x5003] = third;
            windows.Handles = new[] { (IntPtr)0x5001, (IntPtr)0x5003 };
            reader.SetListening(true);
            Assert.True(SpinWait.SpinUntil(() => reader.GetDevices().Any(d => d.path == third), 30000), "the registration listed the touchpad");
            Assert.Equal(new[] { first, second, third }, reader.GetDevices().Select(d => d.path).OrderBy(p => p, StringComparer.Ordinal));
        }
    }
}
