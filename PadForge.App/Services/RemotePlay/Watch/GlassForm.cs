using PadForge.Engine;
using static PadForge.Common.Input.ScreenColor.ScreenDxgi;
using static PadForge.Services.RemotePlay.Picture.Com;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>
    /// What the numbers in a watch's swap chain stand for. Ordinary pictures have
    /// 8 bits and sRGB, as in every other window. An HDR picture on a display
    /// that shows HDR has 10 bits in PQ with BT.2020.
    ///
    /// <para>Windows also takes 16-bit floats in scRGB. Those need twice the
    /// memory and have to be converted once more for the display, and Windows'
    /// own guide gives a player of HDR10 video the form with 10 bits ("Use
    /// DirectX with Advanced Color"). Moonlight
    /// (app/streaming/video/ffmpeg-renderers/d3d11va.cpp), Chromium
    /// (ui/gl/swap_chain_presenter.cc) and libplacebo (src/dxgi/swapchain.c)
    /// take it too. The swap chain stays the same one and only gets other
    /// buffers, because the window would be black for a moment between
    /// two.</para>
    /// </summary>
    internal static unsafe class GlassForm
    {
        /// <summary>DXGI_FORMAT_R10G10B10A2_UNORM.</summary>
        public const uint FormatHdr = 24;

        private const uint OrdinarySpace = 0, HdrSpace = 12; // DXGI_COLOR_SPACE_RGB_FULL_G22_NONE_P709 and _RGB_FULL_G2084_NONE_P2020

        private static readonly Guid IID_IDXGISwapChain4 = new("3D585D5A-BD4A-489E-B1F4-3DBCB6452FFB");

        /// <summary>Says what the buffers hold from the next Present on.</summary>
        /// <param name="chain">Its buffers have the format for that
        /// already.</param>
        /// <param name="light">What the stream says of its light, for the
        /// display.</param>
        /// <returns>Whether the chain takes HDR now. Where Windows or the driver
        /// does not do it, the chain goes on with ordinary pictures.</returns>
        public static bool Set(nint chain, bool hdr, in PictureLight light)
        {
            const uint Presents = 1; // DXGI_SWAP_CHAIN_COLOR_SPACE_SUPPORT_FLAG_PRESENT
            bool takes = false;
            nint chain4 = Query(chain, IID_IDXGISwapChain4);
            if (chain4 != 0)
            {
                uint can = 0;
                var check = (delegate* unmanaged[Stdcall]<nint, uint, uint*, int>)Slot(chain4, 37); // CheckColorSpaceSupport
                var set = (delegate* unmanaged[Stdcall]<nint, uint, int>)Slot(chain4, 38);          // SetColorSpace1
                takes = hdr && check(chain4, HdrSpace, &can) >= 0 && (can & Presents) != 0 && set(chain4, HdrSpace) >= 0;
                if (!takes) set(chain4, OrdinarySpace);
                Tell(chain4, takes, light);
                Release(ref chain4);
            }
            if (hdr && !takes) SdlDiagLog.WriteLine("REMOTE PLAY watch: the window takes no HDR, so such pictures are shown in ordinary color");
            return takes;
        }

        /// <summary>Another key picture may say something else of the
        /// light.</summary>
        public static void Tell(nint chain, in PictureLight light)
        {
            nint chain4 = Query(chain, IID_IDXGISwapChain4);
            if (chain4 == 0) return;
            Tell(chain4, true, light);
            Release(ref chain4);
        }

        /// <summary>SetHDRMetaData. A stream that names no display leaves this one
        /// without a word too, because light of nothing but zeros has crashed
        /// Intel's driver (Chromium's ui/gl/swap_chain_presenter.cc). Nothing
        /// depends on whether Windows takes it.</summary>
        private static void Tell(nint chain4, bool hdr, in PictureLight light)
        {
            const uint Nothing = 0, Hdr10 = 1; // DXGI_HDR_METADATA_TYPE
            bool says = hdr && light.HasDisplay;
            fixed (PictureLight* p = &light)
                ((delegate* unmanaged[Stdcall]<nint, uint, uint, void*, int>)Slot(chain4, 40))(chain4, says ? Hdr10 : Nothing, says ? (uint)sizeof(PictureLight) : 0, says ? p : null);
        }
    }
}
