using System;
using System.Runtime.InteropServices;

namespace PadForge.Common
{
    /// <summary>The SetupAPI struct that HidHideController and the callers of
    /// setupapi.dll beside it share.</summary>
    internal static class SetupApiInterop
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct SP_DEVINFO_DATA
        {
            public int cbSize;
            public Guid ClassGuid;
            public int DevInst;
            public IntPtr Reserved;
        }
    }
}
