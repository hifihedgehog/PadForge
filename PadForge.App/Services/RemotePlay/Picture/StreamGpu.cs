using System.Runtime.InteropServices;
using PadForge.Common.Input.ScreenColor;
using static PadForge.Common.Input.ScreenColor.ScreenDxgi;

namespace PadForge.Services.RemotePlay.Picture
{
    /// <summary>What the COM calls here need beside ScreenDxgi's
    /// slots.</summary>
    internal static class Com
    {
        public static void Check(int hr, string call)
        {
            if (hr < 0) throw new InvalidOperationException($"{call} 0x{hr:X8}");
        }

        /// <summary>Another interface of the same object, or 0 when it has
        /// none.</summary>
        public static nint Query(nint com, Guid iid) => Marshal.QueryInterface(com, in iid, out nint other) == 0 ? other : 0;
    }

    /// <summary>
    /// The Direct3D 11 device a display's pictures are drawn on, on the graphics
    /// card that drives the display. This PC's own pictures are encoded on it
    /// for a viewer. Those of another PC are decoded on it and shown.
    ///
    /// <para>The capture has a device of its own on the same card.
    /// AcquireNextFrame holds its device's lock while it waits, and an encoder
    /// on that device would hand its picture over only when the wait
    /// ends.</para>
    /// </summary>
    internal sealed unsafe class StreamGpu : IDisposable
    {
        /// <summary>A picture with 8 bits for each number, and one with 10, which
        /// stand in the upper bits of 16 (DXGI_FORMAT).</summary>
        public const uint FormatNv12 = 103, FormatP010 = 104;

        /// <summary>Who uses a texture: a shader reads it, a shader draws into
        /// it, a decoder does, an encoder reads it (D3D11_BIND_FLAG).</summary>
        public const uint ShaderReads = 0x8, ShaderDraws = 0x20, DecoderDraws = 0x200, EncoderReads = 0x400;

        /// <summary>Another device can open the texture, and the two take turns
        /// (D3D11_RESOURCE_MISC_SHARED_KEYEDMUTEX).</summary>
        public const uint TakesTurns = 0x100;

        internal static readonly Guid IID_ID3D11Multithread = new("9B7E4E00-342C-4106-A19F-4F2704F689F0");

        private nint _device, _context;

        public nint Device => _device;
        public nint Context => _context;

        /// <summary>Names the graphics card.</summary>
        public long Luid { get; }

        /// <summary>Its maker and model as the PCI bus numbers them, and its
        /// driver as Windows does, 32.0.101.5762 for one. What a driver is known
        /// to get wrong goes by these.</summary>
        public (uint Maker, uint Model, Version Driver) Card { get; }

        /// <summary>The makers whose drivers have such faults.</summary>
        public const uint Intel = 0x8086, Nvidia = 0x10DE, Amd = 0x1002;

        public StreamGpu(nint adapter)
        {
            const uint Bgra = 0x20, Video = 0x800;
            // The driver's own threads only cost here: NVIDIA's made 138 of them in place of 70, and a stream took 8 % of a core in place of 6.
            const uint NoDriverThreads = 0x8;
            (Luid, uint maker, uint model) = About(adapter);
            Card = (maker, model, DriverOf(adapter));
            // Windows' own software renderer, all that a PC without a graphics driver has, refuses the video flag.
            try { CreateDevice(adapter, out _device, out _context, Bgra | NoDriverThreads | Video); }
            catch (ScreenGrabberUnavailable) { CreateDevice(adapter, out _device, out _context, Bgra | NoDriverThreads); }
            // An encoder or a decoder calls the device from threads of its own.
            nint turns = Com.Query(_context, IID_ID3D11Multithread);
            if (turns != 0) ((delegate* unmanaged[Stdcall]<nint, int, int>)Slot(turns, 5))(turns, 1);
            Release(ref turns);
            // Ahead of a game's pictures where Windows lets the card choose (IDXGIDevice::SetGPUThreadPriority).
            nint dxgi = Com.Query(_device, IID_IDXGIDevice);
            if (dxgi != 0) ((delegate* unmanaged[Stdcall]<nint, int, int>)Slot(dxgi, 10))(dxgi, 7);
            Release(ref dxgi);
        }

        private StreamGpu(StreamGpu other)
        {
            (Luid, Card, _device, _context) = (other.Luid, other.Card, other._device, other._context);
            Marshal.AddRef(_device);
            Marshal.AddRef(_context);
        }

        /// <summary>The same device for another holder. It goes away with the
        /// last of them.</summary>
        public StreamGpu Share() => new(this);

        public static long LuidOf(nint adapter) => About(adapter).Luid;

        private static (long Luid, uint Maker, uint Model) About(nint adapter)
        {
            byte* desc = stackalloc byte[320]; // DXGI_ADAPTER_DESC1: WCHAR[128], four UINT, three SIZE_T, then the LUID
            Com.Check(((delegate* unmanaged[Stdcall]<nint, byte*, int>)Slot(adapter, 10))(adapter, desc), "IDXGIAdapter1::GetDesc1");
            return (*(long*)(desc + 256 + 16 + 24), *(uint*)(desc + 256), *(uint*)(desc + 260));
        }

        /// <summary>IDXGIAdapter::CheckInterfaceSupport. One that does not say
        /// it counts as the oldest.</summary>
        private static Version DriverOf(nint adapter)
        {
            Guid device = IID_IDXGIDevice;
            ulong version;
            if (((delegate* unmanaged[Stdcall]<nint, Guid*, ulong*, int>)Slot(adapter, 9))(adapter, &device, &version) < 0) version = 0;
            return VersionOf(version);
        }

        /// <summary>A driver's version, whose four parts have 16 bits
        /// each.</summary>
        internal static Version VersionOf(ulong packed)
            => new((int)(packed >> 48), (int)(packed >> 32 & 0xFFFF), (int)(packed >> 16 & 0xFFFF), (int)(packed & 0xFFFF));

        /// <summary>What <see cref="EndedBy"/> says when the device's own work was
        /// the reason: it hung the card, or the driver failed at it
        /// (DXGI_ERROR_DEVICE_HUNG and DXGI_ERROR_DRIVER_INTERNAL_ERROR).</summary>
        public const int CardHung = unchecked((int)0x887A0006), DriverFailed = unchecked((int)0x887A0020);

        /// <summary>Why the driver ended the device, or 0 while it works
        /// (GetDeviceRemovedReason). A driver that was updated and a card that
        /// another program hung have reasons of their own.</summary>
        public int EndedBy => ((delegate* unmanaged[Stdcall]<nint, int>)Slot(_device, 39))(_device);

        /// <summary>Whether the driver ended the device: it was updated, it
        /// crashed, or the card was switched off. Nothing made on it works any
        /// more.</summary>
        public bool Ended => EndedBy != 0;

        /// <summary>Whether the device's own work was the reason for its end. It
        /// is known once this holder has let go of the device.</summary>
        public bool Hung { get; private set; }

        [StructLayout(LayoutKind.Sequential)]
        private struct Subresource { public uint* Data; public uint Pitch, Slice; }

        /// <param name="pixels">What it holds from the start, four bytes a
        /// pixel, or null.</param>
        /// <param name="usage">D3D11_USAGE.</param>
        /// <param name="access">D3D11_CPU_ACCESS_FLAG.</param>
        /// <param name="slices">So many pictures of that size in one
        /// texture.</param>
        public nint Texture(int width, int height, uint format, uint use, uint misc = 0, uint[] pixels = null, uint usage = 0, uint access = 0, int slices = 1)
        {
            // D3D11_TEXTURE2D_DESC: size, one mip, the slices, format, one sample, usage, bind, CPU access, misc.
            uint* desc = stackalloc uint[11] { (uint)width, (uint)height, 1, (uint)slices, format, 1, 0, usage, use, access, misc };
            nint texture;
            fixed (uint* data = pixels)
            {
                var first = new Subresource { Data = data, Pitch = (uint)width * 4 };
                Com.Check(((delegate* unmanaged[Stdcall]<nint, uint*, Subresource*, nint*, int>)Slot(_device, 5))(_device, desc, data == null ? null : &first, &texture),
                    $"CreateTexture2D {width}x{height} format {format}");
            }
            return texture;
        }

        /// <summary>A texture the processor is at
        /// (D3D11_MAPPED_SUBRESOURCE).</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct Mapped
        {
            private byte* _data;
            private uint _pitch, _depth;

            public readonly Span<byte> Row(int y, int bytes) => new(_data + y * (nint)_pitch, bytes);
        }

        /// <summary>D3D11_MAP.</summary>
        public const uint MapRead = 1, MapWrite = 2;

        /// <summary>Lets the processor at a texture, until
        /// <see cref="Unmap"/>.</summary>
        /// <param name="flags">D3D11_MAP_FLAG.</param>
        public int Map(nint texture, uint how, uint flags, out Mapped mapped)
        {
            fixed (Mapped* m = &mapped) return ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, Mapped*, int>)Slot(_context, 14))(_context, texture, 0, how, flags, m);
        }

        public void Unmap(nint texture) => ((delegate* unmanaged[Stdcall]<nint, nint, uint, void>)Slot(_context, 15))(_context, texture, 0);

        /// <summary>One texture into another of the same size and format
        /// (CopyResource).</summary>
        public void Copy(nint from, nint to) => ((delegate* unmanaged[Stdcall]<nint, nint, nint, void>)Slot(_context, 47))(_context, to, from);

        /// <summary>A part of one texture's slice into the upper left corner of
        /// another (CopySubresourceRegion).</summary>
        public void Copy(nint from, uint slice, int x, int y, int width, int height, nint to)
        {
            uint* part = stackalloc uint[6] { (uint)x, (uint)y, 0, (uint)(x + width), (uint)(y + height), 1 }; // D3D11_BOX: left, top, front, right, bottom, back
            ((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint, uint, nint, uint, uint*, void>)Slot(_context, 46))(_context, to, 0, 0, 0, 0, from, slice, part);
        }

        /// <summary>Hands the card everything drawn so far. NVIDIA's encoder
        /// may not see a picture otherwise.</summary>
        public void Flush() => ((delegate* unmanaged[Stdcall]<nint, void>)Slot(_context, 111))(_context);

        public void Dispose()
        {
            if (_device != 0) Hung = EndedBy is CardHung or DriverFailed;
            Release(ref _context);
            Release(ref _device);
        }
    }
}
