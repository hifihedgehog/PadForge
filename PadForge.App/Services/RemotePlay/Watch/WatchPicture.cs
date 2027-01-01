using PadForge.Services.RemotePlay.Picture;
using static PadForge.Common.Input.ScreenColor.ScreenDxgi;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>A decoded picture that stays, as a texture of exactly its size. It
    /// is NV12, or P010 when its numbers have 10 bits.</summary>
    internal sealed class WatchPicture : IDisposable
    {
        private nint _texture;

        public nint Texture => _texture;
        public int Width { get; private set; }
        public int Height { get; private set; }
        public PictureColors Colors { get; private set; }

        /// <summary>Its numbers have 10 bits and not 8.</summary>
        public bool Ten { get; private set; }

        /// <summary>What an HDR stream says of its light.</summary>
        public PictureLight Light { get; private set; }

        /// <summary>Makes room for a picture of that size.</summary>
        public void Fit(StreamGpu gpu, int width, int height, PictureColors colors, bool ten = false, PictureLight light = default)
        {
            (Colors, Light) = (colors, light);
            if ((width, height, ten) == (Width, Height, Ten)) return;
            Dispose();
            _texture = gpu.Texture(width, height, ten ? StreamGpu.FormatP010 : StreamGpu.FormatNv12, StreamGpu.ShaderReads);
            (Width, Height, Ten) = (width, height, ten);
        }

        public void Dispose()
        {
            Release(ref _texture);
            Width = Height = 0;
        }
    }
}
