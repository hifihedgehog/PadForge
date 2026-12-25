using System.Buffers;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Engine.RemotePlay.Link;

/// <summary>One whole picture of another PC: an access unit of H.264 or HEVC with start codes (Annex B), ready for a decoder.</summary>
public sealed class LinkPicture : IDisposable
{
    private byte[] _array;
    private int _length;

    internal LinkPicture(byte[] pooled, int length, bool isKeyFrame, long arrived, PictureCodec codec = PictureCodec.H264)
    {
        _array = pooled;
        _length = length;
        IsKeyFrame = isKeyFrame;
        Arrived = arrived;
        Codec = codec;
    }

    public ReadOnlyMemory<byte> Data => new(_array, 0, _length);
    /// <summary>A decoder can start with this one.</summary>
    public bool IsKeyFrame { get; }
    /// <summary>What it is encoded with. It changes with a key picture and never in between.</summary>
    public PictureCodec Codec { get; }
    /// <summary>When its last missing packet came, on the media clock.</summary>
    public long Arrived { get; }

    /// <summary>Gives the memory back. <see cref="Data"/> is empty from then on. A picture that is not disposed costs a new array, and nothing else.</summary>
    public void Dispose()
    {
        _length = 0;
        if (Interlocked.Exchange(ref _array, null) is { } array) ArrayPool<byte>.Shared.Return(array);
    }
}

/// <summary>One Opus packet of 10 ms of another PC's sound.</summary>
/// <param name="Sequence">Counts the packets, and wraps. A number that is left out is a packet that was lost.</param>
/// <param name="IsFirst">The first one of its stream that came. Each stream begins with a number of its own.</param>
public readonly record struct LinkSound(ushort Sequence, byte[] Opus, bool IsFirst = false);
