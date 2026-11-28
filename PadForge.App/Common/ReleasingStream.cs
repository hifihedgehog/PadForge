using System;
using System.IO;

namespace PadForge.Common
{
    /// <summary>
    /// A stream over another stream that lets go of it when disposed.
    ///
    /// <para>A BitmapImage keeps its StreamSource for as long as the image
    /// lives, and a MemoryStream keeps its buffer after Dispose, so an image
    /// decoded with BitmapCacheOption.OnLoad from a MemoryStream held the
    /// encoded bytes for life. Given this stream instead, and the stream
    /// disposed once EndInit has decoded, the image keeps only this empty
    /// shell. Until Dispose every call goes to the stream under it
    /// unchanged. After it, the stream reads as closed, as a disposed
    /// MemoryStream does.</para>
    /// </summary>
    internal sealed class ReleasingStream : Stream
    {
        private Stream _inner;

        internal ReleasingStream(Stream inner)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        }

        private Stream Inner => _inner ?? throw new ObjectDisposedException(nameof(ReleasingStream));

        public override bool CanRead => _inner?.CanRead ?? false;
        public override bool CanSeek => _inner?.CanSeek ?? false;
        public override bool CanWrite => _inner?.CanWrite ?? false;
        public override long Length => Inner.Length;

        public override long Position
        {
            get => Inner.Position;
            set => Inner.Position = value;
        }

        public override void Flush() => Inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => Inner.Read(buffer, offset, count);
        public override int Read(Span<byte> buffer) => Inner.Read(buffer);
        public override int ReadByte() => Inner.ReadByte();
        public override long Seek(long offset, SeekOrigin origin) => Inner.Seek(offset, origin);
        public override void SetLength(long value) => Inner.SetLength(value);
        public override void Write(byte[] buffer, int offset, int count) => Inner.Write(buffer, offset, count);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner?.Dispose();
                _inner = null;
            }
            base.Dispose(disposing);
        }
    }
}
