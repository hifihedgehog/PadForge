using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace PadForge.Services
{
    /// <summary>
    /// Sees BthPS3 turn PSM patching off on a radio (#602). The profile driver
    /// refuses an incoming HID connection from a pad outside the PlayStation 3
    /// family, a DualShock 4 or a DualSense, and with AutoDisableFilter set
    /// turns patching off on filter instance 0 so the pad's retry reaches
    /// Windows' own HID stack (BthPS3 v3.2.1 L2CAP.Connect.c:215-279). An
    /// older instance a radio restart leaves behind writes the same radio's
    /// key, so the disable is seen even when it lands there. The filter writes
    /// <see cref="PatchValue"/> to the radio's device key on every change
    /// (BthPS3PSM Sideband.c:430-471, :603-643), so a registry watch on that
    /// key sees the disable at once and costs nothing while nothing changes.
    /// Each key's watch fires once per arming (RegNotifyChangeKeyValue) and is
    /// armed again on its notice, as
    /// <see cref="PadForge.Common.Input.Peripherals.VendorStateNotice"/> does.
    /// <see cref="Ds3PairingService"/> decides what a disable means.
    /// </summary>
    internal sealed class PsmAutoDisableWatch : IDisposable
    {
        /// <summary>The filter's per-radio patch state (BthPS3PSM Device.h:50):
        /// 1 while it rewrites the HID PSMs, 0 while it does not.</summary>
        internal const string PatchValue = "BthPS3PSMPatchEnabled";

        private const int REG_NOTIFY_CHANGE_LAST_SET = 0x4;
        private const int REG_NOTIFY_THREAD_AGNOSTIC = 0x10000000;

        [DllImport("advapi32.dll")]
        private static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key, bool watchSubtree,
            int notifyFilter, SafeWaitHandle changed, bool asynchronous);

        private sealed class Watch
        {
            internal string Path;
            internal RegistryKey Key;
            internal AutoResetEvent Signal;
            internal RegisteredWaitHandle Wait;
        }

        private readonly RegistryKey _root;
        private readonly Func<IReadOnlyList<string>> _paths;
        private readonly Action<string> _disabled;
        private readonly object _gate = new();
        private readonly Dictionary<string, Watch> _watches = new(StringComparer.OrdinalIgnoreCase);
        private bool _disposed;

        /// <summary>A watch over the keys <paramref name="paths"/> names under
        /// <paramref name="root"/>, calling <paramref name="disabled"/> with a
        /// key's path each time its patch value is written as 0. Nothing is
        /// watched until <see cref="Refresh"/>.</summary>
        internal PsmAutoDisableWatch(RegistryKey root, Func<IReadOnlyList<string>> paths, Action<string> disabled)
        {
            _root = root;
            _paths = paths;
            _disabled = disabled;
        }

        /// <summary>A watch on every radio the filter keeps its state for and
        /// every present radio it has not written to yet, or null in the test
        /// host, which fences the BthPS3 stack.</summary>
        internal static PsmAutoDisableWatch StartForRadios(Action<string> disabled)
        {
            if (Ds3DriverInstaller.OffLimitsForTest) return null;
            var watch = new PsmAutoDisableWatch(Registry.LocalMachine,
                () => WatchPaths(Ds3DriverInstaller.PsmRadioKeyPaths(), RadioInstanceIds()), disabled);
            watch.Refresh();
            return watch;
        }

        /// <summary>The keys the watch follows: each key the filter saved its
        /// state in, and the device key of every present radio, so a radio the
        /// filter has not written to yet is watched for its first save. Each
        /// key once.</summary>
        internal static IReadOnlyList<string> WatchPaths(IReadOnlyList<string> saved, IEnumerable<string> radioInstanceIds)
        {
            var paths = new List<string>(saved);
            var listed = new HashSet<string>(saved, StringComparer.OrdinalIgnoreCase);
            foreach (string id in radioInstanceIds)
            {
                string path = @"SYSTEM\CurrentControlSet\Enum\" + id + @"\Device Parameters";
                if (listed.Add(path)) paths.Add(path);
            }
            return paths;
        }

        private const int DIGCF_PRESENT = 0x2;
        private const int DIGCF_DEVICEINTERFACE = 0x10;

        [StructLayout(LayoutKind.Sequential)]
        private struct SP_DEVINFO_DATA
        {
            public int cbSize;
            public Guid ClassGuid;
            public uint DevInst;
            public IntPtr Reserved;
        }

        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr w, int f);
        [DllImport("setupapi.dll", SetLastError = true)]
        private static extern bool SetupDiEnumDeviceInfo(IntPtr s, int i, ref SP_DEVINFO_DATA data);
        [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool SetupDiGetDeviceInstanceId(IntPtr set, ref SP_DEVINFO_DATA data,
            System.Text.StringBuilder id, int size, out int required);
        [DllImport("setupapi.dll")]
        private static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);

        /// <summary>The device instance ids of the present Bluetooth radios,
        /// found by their radio interface. Read-only.</summary>
        private static List<string> RadioInstanceIds()
        {
            var ids = new List<string>();
            Guid radio = Ds3DriverInstaller.RadioInterface;
            IntPtr set = SetupDiGetClassDevs(ref radio, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (set == IntPtr.Zero || set == new IntPtr(-1)) return ids;
            try
            {
                var dev = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                var id = new System.Text.StringBuilder(512);
                for (int i = 0; SetupDiEnumDeviceInfo(set, i, ref dev); i++)
                {
                    id.Clear();
                    if (SetupDiGetDeviceInstanceId(set, ref dev, id, id.Capacity, out _)) ids.Add(id.ToString());
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
            return ids;
        }

        internal int WatchedCount
        {
            get { lock (_gate) return _watches.Count; }
        }

        /// <summary>Watches the radios the path list names now: a radio new to
        /// it is opened and armed, one gone from it is dropped.</summary>
        internal void Refresh()
        {
            IReadOnlyList<string> paths;
            try { paths = _paths(); }
            catch { return; }
            lock (_gate)
            {
                if (_disposed) return;
                var keep = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
                foreach (string path in new List<string>(_watches.Keys))
                    if (!keep.Contains(path)) DropLocked(path);
                foreach (string path in paths)
                    if (!_watches.ContainsKey(path)) OpenLocked(path);
            }
        }

        private void OpenLocked(string path)
        {
            RegistryKey key = null;
            try { key = _root.OpenSubKey(path, writable: false); }
            catch { }
            if (key == null) return;
            var watch = new Watch { Path = path, Key = key, Signal = new AutoResetEvent(false) };
            if (!Arm(watch))
            {
                Close(watch);
                return;
            }
            watch.Wait = ThreadPool.RegisterWaitForSingleObject(watch.Signal, Fired, watch,
                Timeout.Infinite, executeOnlyOnce: false);
            _watches[path] = watch;
        }

        private static bool Arm(Watch watch)
        {
            try
            {
                return RegNotifyChangeKeyValue(watch.Key.Handle, false,
                    REG_NOTIFY_CHANGE_LAST_SET | REG_NOTIFY_THREAD_AGNOSTIC,
                    watch.Signal.SafeWaitHandle, true) == 0;
            }
            catch { return false; }
        }

        private void Fired(object state, bool timedOut)
        {
            var watch = (Watch)state;
            bool off;
            lock (_gate)
            {
                if (_disposed || !_watches.TryGetValue(watch.Path, out var current) || !ReferenceEquals(current, watch))
                    return;
                // Armed again before the read, so a write between the two is
                // still seen. A key that is gone cannot be armed and is
                // dropped. The next refresh opens it again if it comes back.
                if (!Arm(watch))
                {
                    DropLocked(watch.Path);
                    return;
                }
                off = ReadsOff(watch.Key);
            }
            if (!off) return;
            try { _disabled(watch.Path); }
            catch { /* the decision must never take the watch down */ }
        }

        private const int DBT_DEVICEARRIVAL = 0x8000;
        private const int DBT_DEVTYP_DEVICEINTERFACE = 0x5;

        private static readonly long RadioLow = BitConverter.ToInt64(Ds3DriverInstaller.RadioInterface.ToByteArray(), 0);
        private static readonly long RadioHigh = BitConverter.ToInt64(Ds3DriverInstaller.RadioInterface.ToByteArray(), 8);

        /// <summary>True for a WM_DEVICECHANGE notice that a Bluetooth radio's
        /// device interface arrived, which the main window registers for. It
        /// reads the notice's device type and class GUID, at offsets 4 and 12
        /// of DEV_BROADCAST_DEVICEINTERFACE, and nothing else, so any other
        /// notice costs a compare or three.</summary>
        internal static bool IsRadioArrival(IntPtr wParam, IntPtr lParam)
        {
            if ((long)wParam != DBT_DEVICEARRIVAL || lParam == IntPtr.Zero) return false;
            if (Marshal.ReadInt32(lParam, 4) != DBT_DEVTYP_DEVICEINTERFACE) return false;
            return Marshal.ReadInt64(lParam, 12) == RadioLow && Marshal.ReadInt64(lParam, 20) == RadioHigh;
        }

        /// <summary>True when the key's patch value reads 0. A missing or
        /// unreadable value is not a disable.</summary>
        internal static bool ReadsOff(RegistryKey key)
        {
            try { return key.GetValue(PatchValue) is int value && value == 0; }
            catch { return false; }
        }

        private void DropLocked(string path)
        {
            if (!_watches.Remove(path, out var watch)) return;
            Close(watch);
        }

        private static void Close(Watch watch)
        {
            try { watch.Wait?.Unregister(null); } catch { }
            try { watch.Key?.Dispose(); } catch { }
            try { watch.Signal?.Dispose(); } catch { }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                foreach (var watch in _watches.Values) Close(watch);
                _watches.Clear();
            }
        }
    }
}
