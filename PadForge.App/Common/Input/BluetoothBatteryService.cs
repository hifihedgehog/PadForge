using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace PadForge.Common.Input
{
    /// <summary>
    /// Battery percent for Bluetooth controllers from the device's own PnP
    /// battery property (issue #187). This is the number Windows Settings
    /// displays: DEVPKEY {104EA319-6EE2-4701-BD47-8DDBF425BBE5} pid 2 on the
    /// pad's Bluetooth devnode, verified on the reporting hardware (Series X
    /// over Bluetooth LE reads 74 here while the WinRT gaming stack's
    /// synthesized report says 10 and the XInput battery IOCTL says
    /// disconnected). The Steam Controller's Bluetooth node carries the same
    /// property, so non-Xbox pads benefit too.
    ///
    /// The lookup walks UP the queried device's OWN PnP parent chain, starting
    /// from the HID interface path SDL (with the HIDMaestro-filtered shim)
    /// handed us. That anchoring matters: there is no name or VID/PID search
    /// that a HIDMaestro virtual controller could collide with. A virtual
    /// pad's chain terminates at the HIDMaestro bus with no Bluetooth battery
    /// property anywhere, so the probe misses and its indicator stays hidden,
    /// exactly as before.
    ///
    /// The property is a cached devnode value (cheap local reads, no radio
    /// round-trip), so polling it on the 5 s battery tick cannot rate-limit
    /// or flicker the way live WinRT battery reports did.
    ///
    /// A pad with a synthetic path is found by its VID/PID among the present
    /// HID nodes, a walk of every HID-class devnode. Which nodes are present
    /// changes only with a device change Windows reports
    /// (<see cref="DeviceChanges"/>), so the nodes found are kept per VID/PID,
    /// walked for again through the settle window after a change, and the
    /// battery tick reads only the property on them. The walk ran on every
    /// tick, on the window thread.
    /// </summary>
    internal static class BluetoothBatteryService
    {
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, SetLastError = false)]
        private static extern int CM_Locate_DevNodeW(
            out uint pdnDevInst, [MarshalAs(UnmanagedType.LPWStr)] string pDeviceID, uint ulFlags);

        [DllImport("cfgmgr32.dll")]
        private static extern int CM_Get_Parent(out uint pdnDevInst, uint dnDevInst, uint ulFlags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_DevNode_PropertyW(
            uint dnDevInst, in DEVPROPKEY propertyKey,
            out uint propertyType, byte[] propertyBuffer,
            ref uint propertyBufferSize, uint ulFlags);

        [StructLayout(LayoutKind.Sequential)]
        private struct DEVPROPKEY
        {
            public Guid fmtid;
            public uint pid;
        }

        // The Bluetooth battery devnode property Windows Settings displays.
        private static readonly DEVPROPKEY DEVPKEY_Bluetooth_Battery =
            new() { fmtid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), pid = 2 };

        private const int CR_SUCCESS = 0;
        private const uint DEVPROP_TYPE_BYTE = 0x00000003;

        /// <summary>Returns the battery percent (0-100) for the device, or -1
        /// when no devnode carries the Bluetooth battery property (wired pads,
        /// virtual pads). Devices with a real HID interface path anchor the
        /// walk to their own devnode. XInput-backend pads carry a SYNTHETIC
        /// path ("XInput#0", the reason the first cut of this service returned
        /// nothing for the very pad it was built for), so they resolve real
        /// instance IDs by VID/PID through FindInstanceIdsByVidPid, which
        /// matches USB, BLE-GATT, and BT-classic instance forms and already
        /// excludes HIDMaestro devices by ancestry, so a virtual pad can never
        /// be matched.</summary>
        public static int TryGetPercent(string devicePath, int vendorId, int productId)
        {
            if (!string.IsNullOrEmpty(devicePath)
                && devicePath.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                string instanceId = HidHideController.DevicePathToInstanceId(devicePath);
                return Walk(instanceId);
            }

            // Synthetic path: resolve the physical pad's PnP instances by
            // VID/PID (HM-filtered) and take the first chain with a battery.
            if (vendorId <= 0 || productId <= 0) return -1;
            foreach (var id in IdsFor((ushort)vendorId, (ushort)productId))
            {
                int pct = Walk(id);
                if (pct >= 0) return pct;
            }
            return -1;
        }

        private static readonly object s_idsGate = new();
        private static readonly Dictionary<(ushort Vid, ushort Pid), (DeviceScanGate Gate, List<string> Ids, long? Signature)> s_ids = new();
        private static int s_lookups;

        /// <summary>Test seams: the walk of the present HID nodes by VID/PID,
        /// the device changes so far, and the walk up one node's
        /// ancestry.</summary>
        internal static Func<ushort, ushort, List<string>> FindIds = HidHideController.FindInstanceIdsByVidPid;
        internal static Func<int> Changes = () => DeviceChanges.Count;
        internal static Func<long> Now = () => Environment.TickCount64;

        /// <summary>The present HID interfaces' fingerprint, read at every
        /// call: one that moved walks again, so a node that came with no
        /// notice is found at the same tick the walk on every tick found it.</summary>
        internal static Func<long?> HidSignature = () => PadForge.Engine.DeviceSignature.InterfaceList(PadForge.Engine.DeviceSignature.Hid);
        internal static Func<string, int> Walk = WalkForBattery;

        /// <summary>Walks of the present HID nodes made so far, for the tests.</summary>
        internal static int Lookups => Volatile.Read(ref s_lookups);

        /// <summary>The present HID nodes of a VID/PID, from the last walk
        /// unless the key's gate says to walk: at the first call, and at every
        /// call for the settle window after a device change
        /// (<see cref="DeviceScanGate.SettleMs"/>), since a node can come
        /// after the last notice Windows sends for it. The count is read
        /// before the walk, so a change during it makes the next call walk
        /// again. Any thread: the gate is asked under the lock.</summary>
        internal static List<string> IdsFor(ushort vendorId, ushort productId)
        {
            int changes = Changes();
            long now = Now();
            long? signature = HidSignature();
            lock (s_idsGate)
            {
                if (!s_ids.TryGetValue((vendorId, productId), out var entry))
                    entry = (new DeviceScanGate(DeviceScanGate.NoRescan), null, null);
                bool walk = entry.Gate.Due(now, changes) | entry.Ids == null
                    | signature == null | signature != entry.Signature;
                s_ids[(vendorId, productId)] = entry;
                if (!walk) return entry.Ids;
            }
            var ids = FindIds(vendorId, productId) ?? new List<string>();
            Interlocked.Increment(ref s_lookups);
            lock (s_idsGate)
            {
                if (s_ids.TryGetValue((vendorId, productId), out var entry)) s_ids[(vendorId, productId)] = (entry.Gate, ids, signature);
            }
            return ids;
        }

        /// <summary>Test seam: forgets the nodes found.</summary>
        internal static void ResetForTest()
        {
            lock (s_idsGate) s_ids.Clear();
        }

        /// <summary>Walks UP the instance's own PnP ancestry and returns the
        /// first Bluetooth battery percent found, or -1. The property sits on
        /// the BTHLE / BTHENUM function node, typically 1-3 hops above the HID
        /// devnode; 8 bounds the walk well past any real controller stack.</summary>
        private static int WalkForBattery(string instanceId)
        {
            if (string.IsNullOrEmpty(instanceId)) return -1;
            if (CM_Locate_DevNodeW(out uint devInst, instanceId, 0) != CR_SUCCESS)
                return -1;

            var buf = new byte[4];
            for (int hop = 0; hop < 8; hop++)
            {
                uint size = (uint)buf.Length;
                if (CM_Get_DevNode_PropertyW(devInst, in DEVPKEY_Bluetooth_Battery,
                        out uint type, buf, ref size, 0) == CR_SUCCESS
                    && type == DEVPROP_TYPE_BYTE && size >= 1)
                {
                    return Math.Clamp(buf[0], (byte)0, (byte)100);
                }
                if (CM_Get_Parent(out uint parent, devInst, 0) != CR_SUCCESS)
                    break;
                devInst = parent;
            }
            return -1;
        }
    }
}
