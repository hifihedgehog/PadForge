using System.Buffers;

namespace PadForge.Engine.RemotePlay.Link;

/// <summary>One whole picture of another PC: an H.264 access unit with start codes (Annex B), ready for a decoder.</summary>
public sealed class LinkPicture : IDisposable
{
    private byte[] _array;
    private int _length;

    internal LinkPicture(byte[] pooled, int length, uint timestamp, bool isKeyFrame, long arrived)
    {
        _array = pooled;
        _length = length;
        Timestamp = timestamp;
        IsKeyFrame = isKeyFrame;
        Arrived = arrived;
    }

    public ReadOnlyMemory<byte> Data => new(_array, 0, _length);
    /// <summary>When it was on the other PC's screen, on a clock of 90,000 a second that starts anywhere and wraps.</summary>
    public uint Timestamp { get; }
    /// <summary>A decoder can start with this one.</summary>
    public bool IsKeyFrame { get; }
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
/// <param name="Timestamp">Counts samples at 48 kHz.</param>
public readonly record struct LinkSound(ushort Sequence, uint Timestamp, byte[] Opus);
