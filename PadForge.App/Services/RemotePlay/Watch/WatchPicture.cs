using PadForge.Services.RemotePlay.Picture;
using static PadForge.Common.Input.ScreenColor.ScreenDxgi;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>A decoded picture that stays, as an NV12 texture of exactly its
    /// size.</summary>
    internal sealed class WatchPicture : IDisposable
    {
        private nint _texture;

        public nint Texture => _texture;
        public int Width { get; private set; }
        public int Height { get; private set; }
        public PictureColors Colors { get; private set; }

        /// <summary>Makes room for a picture of that size.</summary>
        public void Fit(StreamGpu gpu, int width, int height, PictureColors colors)
        {
            Colors = colors;
            if ((width, height) == (Width, Height)) return;
            Dispose();
            _texture = gpu.Texture(width, height, StreamGpu.FormatNv12, StreamGpu.ShaderReads);
            (Width, Height) = (width, height);
        }

        public void Dispose()
        {
            Release(ref _texture);
            Width = Height = 0;
        }
    }
}
