using System;
using System.Runtime.InteropServices;

namespace PadForge.Engine
{
    /// <summary>
    /// Cheap fingerprints of what Windows has present, for the threads that
    /// walk devices only after a device change: compared at the period of the
    /// timer a thread had, a fingerprint that moves stands in for a notice
    /// that never came, so a device is found no later than the timer found
    /// it, and the expensive walk runs only when something moved. Each is a
    /// 64-bit FNV-1a hash, or null when Windows could not answer.
    /// </summary>
    public static class DeviceSignature
    {
        /// <summary>GUID_DEVINTERFACE_HID.</summary>
        public static readonly Guid Hid = new("4D1E55B2-F16F-11CF-88CB-001111000030");

        private const int CR_SUCCESS = 0;
        private const int CR_BUFFER_SMALL = 0x1A;
        private const uint CM_GET_DEVICE_INTERFACE_LIST_PRESENT = 0;
        private const uint CM_GETIDLIST_FILTER_ENUMERATOR = 0x1;
        private const uint CM_GETIDLIST_FILTER_PRESENT = 0x100;
        private const uint CM_DRP_SERVICE = 0x5;

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_Interface_List_SizeW(out uint length, ref Guid interfaceClass, string deviceId, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_Interface_ListW(ref Guid interfaceClass, string deviceId, char[] buffer, uint length, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_ID_List_SizeW(out uint length, string filter, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_Device_ID_ListW(string filter, char[] buffer, uint length, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

        [DllImport("cfgmgr32.dll")]
        private static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint devInst, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_DevNode_Registry_PropertyW(uint devInst, uint property, out uint type, char[] buffer, ref uint length, uint flags);

        private const ulong Offset = 14695981039346656037UL;
        private const ulong Prime = 1099511628211UL;

        internal static ulong Mix(ulong hash, char c) => (hash ^ c) * Prime;

        internal static ulong Mix(ulong hash, uint value)
        {
            for (int i = 0; i < 4; i++) hash = (hash ^ ((value >> (8 * i)) & 0xFF)) * Prime;
            return hash;
        }

        /// <summary>The present interfaces of one class: every path, as one
        /// hash. Two tries, since an interface that arrives between the size
        /// and the fill makes the fill fail.</summary>
        public static long? InterfaceList(Guid interfaceClass)
        {
            try
            {
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    var g = interfaceClass;
                    if (CM_Get_Device_Interface_List_SizeW(out uint length, ref g, null, CM_GET_DEVICE_INTERFACE_LIST_PRESENT) != CR_SUCCESS) return null;
                    var buffer = new char[Math.Max(1, length)];
                    int cr = CM_Get_Device_Interface_ListW(ref g, null, buffer, (uint)buffer.Length, CM_GET_DEVICE_INTERFACE_LIST_PRESENT);
                    if (cr == CR_BUFFER_SMALL) continue;
                    if (cr != CR_SUCCESS) return null;
                    ulong hash = Offset;
                    foreach (char c in buffer) hash = Mix(hash, char.ToUpperInvariant(c));
                    return (long)hash;
                }
            }
            catch { }
            return null;
        }

        /// <summary>The present nodes of one enumerator ("USB"): each node's
        /// instance id, status, problem code and driver service, as one hash,
        /// so a node that came, left, finished starting or moved to another
        /// driver moves it.</summary>
        public static long? Nodes(string enumerator)
        {
            try
            {
                const uint flags = CM_GETIDLIST_FILTER_ENUMERATOR | CM_GETIDLIST_FILTER_PRESENT;
                for (int attempt = 0; attempt < 2; attempt++)
                {
                    if (CM_Get_Device_ID_List_SizeW(out uint length, enumerator, flags) != CR_SUCCESS) return null;
                    var buffer = new char[Math.Max(1, length)];
                    int cr = CM_Get_Device_ID_ListW(enumerator, buffer, (uint)buffer.Length, flags);
                    if (cr == CR_BUFFER_SMALL) continue;
                    if (cr != CR_SUCCESS) return null;
                    ulong hash = Offset;
                    var service = new char[256];
                    int start = 0;
                    for (int i = 0; i < buffer.Length; i++)
                    {
                        if (buffer[i] != '\0') continue;
                        if (i == start) break;
                        string id = new string(buffer, start, i - start);
                        start = i + 1;
                        foreach (char c in id) hash = Mix(hash, char.ToUpperInvariant(c));
                        if (CM_Locate_DevNodeW(out uint devInst, id, 0) != CR_SUCCESS) continue;
                        if (CM_Get_DevNode_Status(out uint status, out uint problem, devInst, 0) == CR_SUCCESS)
                            hash = Mix(Mix(hash, status), problem);
                        uint size = (uint)(service.Length * 2);
                        Array.Clear(service);
                        if (CM_Get_DevNode_Registry_PropertyW(devInst, CM_DRP_SERVICE, out _, service, ref size, 0) == CR_SUCCESS)
                            foreach (char c in service)
                            {
                                if (c == '\0') break;
                                hash = Mix(hash, char.ToUpperInvariant(c));
                            }
                        hash = Mix(hash, '|');
                    }
                    return (long)hash;
                }
            }
            catch { }
            return null;
        }
    }
}
