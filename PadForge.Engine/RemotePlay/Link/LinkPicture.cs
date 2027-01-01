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

/// <summary>10 ms of another PC's sound, as one Opus packet.</summary>
/// <param name="Sequence">Counts them, and wraps. A number that is left out is one that was lost.</param>
/// <param name="IsFirst">The first one of its stream that came. Each stream begins with a number of its own.</param>
/// <param name="Channels">2, or 6 or 8 for a packet with several streams (<see cref="SoundLayout"/>). Any packet may have another number than the one
/// before.</param>
public readonly record struct LinkSound(ushort Sequence, byte[] Opus, bool IsFirst = false, int Channels = RtpOpus.Channels);
