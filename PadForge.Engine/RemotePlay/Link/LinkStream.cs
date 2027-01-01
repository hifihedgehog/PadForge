using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using PadForge.Engine.RemotePlay.Media;

namespace PadForge.Engine.RemotePlay.Link;

/// <summary>A codec that a viewer decodes, and how large its pictures may be.</summary>
/// <param name="Width">The width of the largest picture its decoder takes, in pixels. One that stands upright may have the two sides the other way around, unless <see cref="AsIs"/> is set.</param>
public readonly record struct LinkCodec(PictureCodec Codec, int Width, int Height)
{
    internal const int MostPixels = 16384;

    /// <summary>What a viewer decodes that does not say.</summary>
    internal static readonly LinkCodec[] H264Alone = [new(PictureCodec.H264, MostPixels, MostPixels)];

    /// <summary>The decoder takes that size as it is and not turned by 90 degrees. No picture may be wider than Width or higher than Height then.</summary>
    public bool AsIs { get; init; }

    /// <summary>The most pictures a second that the viewer takes in this codec, or 0 when it does not say.</summary>
    public int Rate { get; init; }

    /// <summary>The most bits a second that its decoder keeps up with, or 0 when it does not say.</summary>
    public int Bits { get; init; }

    /// <summary>It takes pictures with 10 bits a color, and its display shows HDR now: brightness by SMPTE ST 2084 and the colors of ITU-R BT.2020.
    /// A viewer whose user wants none leaves it out. HEVC alone has it.</summary>
    public bool Hdr { get; init; }

    internal JsonObject Write()
    {
        var words = new JsonObject { ["codec"] = Codec == PictureCodec.Hevc ? "hevc" : "h264", ["width"] = Width, ["height"] = Height };
        if (AsIs) words["asIs"] = true;
        if (Rate > 0) words["rate"] = Rate;
        if (Bits > 0) words["bits"] = Bits;
        if (Hdr) words["hdr"] = true;
        return words;
    }

    /// <summary>Reads a list of them. A codec this version does not know is left out, and so is an entry that makes no sense. Null when none is left.</summary>
    internal static LinkCodec[] Read(JsonElement stream)
    {
        if (!stream.TryGetProperty("codecs", out var list) || list.ValueKind != JsonValueKind.Array) return null;
        var codecs = new List<LinkCodec>(2);
        foreach (var entry in list.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("codec", out var name) || name.ValueKind != JsonValueKind.String) continue;
            PictureCodec codec;
            if (name.ValueEquals("hevc")) codec = PictureCodec.Hevc;
            else if (name.ValueEquals("h264")) codec = PictureCodec.H264;
            else continue;
            int width = LinkTerms.Int(entry, "width", 0), height = LinkTerms.Int(entry, "height", 0);
            if (width is < 1 or > MostPixels || height is < 1 or > MostPixels || codecs.Exists(c => c.Codec == codec)) continue;
            codecs.Add(new(codec, width, height)
            {
                AsIs = entry.TryGetProperty("asIs", out var asIs) && asIs.ValueKind == JsonValueKind.True,
                Rate = Math.Max(LinkTerms.Int(entry, "rate", 0), 0), Bits = Math.Max(LinkTerms.Int(entry, "bits", 0), 0),
                Hdr = entry.TryGetProperty("hdr", out var hdr) && hdr.ValueKind == JsonValueKind.True,
            });
        }
        return codecs.Count > 0 ? codecs.ToArray() : null;
    }
}

/// <summary>What a viewer wants, in the field "stream": of a linked PC's "ask" and "view", and of a page's "offer" and "view".</summary>
/// <param name="Slot">The number it wants in front of each datagram. Only "ask" has it.</param>
/// <param name="Width">The room for the picture, in the viewer's own pixels.</param>
/// <param name="Rate">The most pictures a second it takes, for a PC its display's refresh rate in hertz, or 0.</param>
public readonly record struct LinkStreamWish(int Slot, int Width, int Height, double Rate)
{
    private const int MostPixels = LinkCodec.MostPixels;
    /// <summary>120 ms, which no Opus packet exceeds (RFC 6716 3.2.5).</summary>
    private const int MostSoundFrames = 12;

    private readonly LinkCodec[] _codecs;
    private readonly int _moreSound, _moreChannels;

    /// <summary>What it decodes, its favorite first, each codec once. H.264 alone, of any size, for one that does not say. Never empty.</summary>
    public LinkCodec[] Codecs { get => _codecs ?? LinkCodec.H264Alone; init => _codecs = value is { Length: > 0 } ? value : null; }

    /// <summary>The most frames of 10 ms that one packet of sound may have. 1 for a viewer that does not say, as no PadForge up to 7.1.1 does.</summary>
    public int SoundFrames { get => _moreSound + 1; init => _moreSound = Math.Clamp(value, 1, MostSoundFrames) - 1; }

    /// <summary>The most channels that its sound output plays: 8 for 7.1, 6 for 5.1, and 2 for stereo and for a viewer that does not say.</summary>
    public int Channels { get => _moreChannels + RtpOpus.Channels; init => _moreChannels = SoundLayout.Fit(value) - RtpOpus.Channels; }

    public bool Equals(LinkStreamWish other)
        => Slot == other.Slot && Width == other.Width && Height == other.Height && Rate.Equals(other.Rate) && SoundFrames == other.SoundFrames
            && Channels == other.Channels && Codecs.AsSpan().SequenceEqual(other.Codecs);

    public override int GetHashCode() => HashCode.Combine(Slot, Width, Height, Rate, SoundFrames, Channels, Codecs[0]);

    /// <summary>Reads the field, or gives null for a message without one, as a browser's "ask" is, and for one that makes no sense.</summary>
    public static LinkStreamWish? Read(JsonElement message)
    {
        if (message.ValueKind != JsonValueKind.Object || !message.TryGetProperty("stream", out var stream) || stream.ValueKind != JsonValueKind.Object) return null;
        int slot = LinkTerms.Int(stream, "slot", 0), width = LinkTerms.Int(stream, "width", 0), height = LinkTerms.Int(stream, "height", 0);
        double rate = stream.TryGetProperty("rate", out var r) && r.ValueKind == JsonValueKind.Number && r.TryGetDouble(out double hertz) && hertz is > 0 and < 10_000 ? hertz : 0;
        return slot is < 0 or > 255 || width is < 1 or > MostPixels || height is < 1 or > MostPixels
            ? null : new(slot, width, height, rate)
            {
                Codecs = LinkCodec.Read(stream), SoundFrames = LinkTerms.Int(stream, "soundFrames", 1), Channels = LinkTerms.Int(stream, "channels", RtpOpus.Channels),
            };
    }
}

/// <summary>
/// What the streaming PC says about its stream, in the field "stream" of
/// "allowed". The rest is fixed, where a browser's offer would decide it:
/// H.264 as type 96, its repairs as 97, Opus as 98, HEVC as 99, its repairs as
/// 100, 5.1 and 7.1 sound as 101 and 102, and one header extension, the number
/// that counts the packets of all streams. Both codecs share the picture's
/// stream, so the type of a packet alone says which one it is, and a stream
/// changes from one to the other at a key picture. The three kinds of sound
/// share a stream in the same way and change with any packet. The types 64 to 95
/// are RTCP's (RFC 5761 4). The playout delay and the stream's name are for
/// browsers.
/// </summary>
internal readonly record struct LinkTerms(int Slot, byte[] Salt, uint Video, uint Repair, uint Audio)
{
    /// <summary>The half of the key's salt that the streaming PC chooses. The other half is the talk's number.</summary>
    public const int SaltSize = LinkCarrier.SaltSize / 2;

    /// <summary>The <see cref="Rate"/> of a PC that does not say it, as no PadForge up to 7.1.1 does.</summary>
    public const int UnsaidRate = 120;

    /// <summary>The most pictures a second that the streaming PC gives.</summary>
    public int Rate { get; init; } = UnsaidRate;

    public static LinkTerms New(int slot)
    {
        uint video = RtpStream.RandomSsrc(), repair, audio;
        do repair = RtpStream.RandomSsrc(); while (repair == video);
        do audio = RtpStream.RandomSsrc(); while (audio == video || audio == repair);
        return new(slot, RandomNumberGenerator.GetBytes(SaltSize), video, repair, audio);
    }

    public MediaPlan Plan() => new()
    {
        Video = 96, Repair = 97, Audio = 98, Hevc = 99, HevcRepair = 100, Audio51 = 101, Audio71 = 102,
        VideoSsrc = Video, RepairSsrc = Repair, AudioSsrc = Audio,
        VideoExtensions = new RtpExtensions(1, 0, 0, null), AudioExtensions = new RtpExtensions(1, 0, 0, null),
    };

    /// <summary>The salt of the stream's key.</summary>
    public byte[] KeySalt(UInt128 talk)
    {
        var salt = new byte[LinkCarrier.SaltSize];
        BinaryPrimitives.WriteUInt128BigEndian(salt, talk);
        Salt.CopyTo(salt, LinkCarrier.SaltSize - SaltSize);
        return salt;
    }

    public JsonObject Write() => new()
    {
        ["slot"] = Slot, ["salt"] = Convert.ToBase64String(Salt),
        ["video"] = Video, ["repair"] = Repair, ["audio"] = Audio, ["rate"] = Rate,
    };

    /// <summary>Null when a part is missing or makes no sense, the rate excepted.</summary>
    public static LinkTerms? Read(JsonElement message)
    {
        if (!message.TryGetProperty("stream", out var s) || s.ValueKind != JsonValueKind.Object) return null;
        var salt = new byte[SaltSize];
        int slot = Int(s, "slot", -1);
        if (slot is < 0 or > 255 || !s.TryGetProperty("salt", out var text) || text.ValueKind != JsonValueKind.String
            || !Convert.TryFromBase64String(text.GetString(), salt, out int length) || length != SaltSize) return null;
        uint video = Ssrc(s, "video"), repair = Ssrc(s, "repair"), audio = Ssrc(s, "audio");
        if (video == 0 || repair == 0 || audio == 0 || video == repair || video == audio || repair == audio) return null;
        return new(slot, salt, video, repair, audio) { Rate = Int(s, "rate", 0) is > 0 and var rate ? rate : UnsaidRate };
    }

    internal static int Int(JsonElement o, string name, int otherwise)
        => o.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int n) ? n : -1 : otherwise;

    private static uint Ssrc(JsonElement o, string name)
        => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetUInt32(out uint n) ? n : 0;
}

/// <summary>
/// The streaming PC's way to one watching PC: what a <see cref="MediaSender"/>
/// writes goes out in Remote Link's sealed datagrams, over the direct path or
/// not at all. Two seconds without a sign of the watching PC end its talk.
/// </summary>
public sealed class LinkStream : IRtpPath, IDisposable
{
    private static readonly TimeSpan Beat = PlayInputReceiver.Beat;
    /// <summary>In beats: how long the watching PC may be silent, and how long until its first sign after the first packet went out.</summary>
    private const int MostSilent = 20, MostUntilTheFirst = 50;

    private readonly LinkTalk _talk;
    private readonly LinkTerms _terms;
    private readonly LinkCarrier _carrier;
    private readonly PlayInputReceiver _input = new();
    private readonly ITimer _timer;
    private volatile bool _sent, _heard, _closed;
    private int _silent, _givenBack;

    private LinkStream(LinkTalk talk, byte watching, int number)
    {
        _talk = talk;
        _terms = LinkTerms.New(number);
        Plan = _terms.Plan();
        _carrier = new LinkCarrier(talk.Host.DataKey, _terms.KeySalt(talk.Number), true, watching, talk.Host.SendStream);
        talk.Host.Attach(number, _carrier, OnPacket, false);
        _timer = talk.Host.Timers.CreateTimer(_ => OnBeat(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _timer.Change(Beat, Timeout.InfiniteTimeSpan);                 // each beat sets the next one, so the field has to be there first
    }

    /// <param name="watching">The stream's number at the watching PC.</param>
    internal static LinkStream Open(LinkTalk talk, byte watching)
    {
        int number = talk.Host.TakeNumber();
        return number < 0 ? null : new LinkStream(talk, watching, number);
    }

    /// <summary>What the <see cref="MediaSender"/> of this stream is made with.</summary>
    public MediaPlan Plan { get; }

    /// <summary>The most pictures a second this PC gives. <see cref="Terms"/> says it, so it is set before they go out.</summary>
    public int MostRate { get; set; } = LinkTerms.UnsaidRate;

    /// <summary>The field "stream" of "allowed", from which the watching PC opens its half. A new object each time, because a JSON node has one parent.</summary>
    public JsonObject Terms => (_terms with { Rate = MostRate }).Write();

    /// <summary>A plain compound RTCP packet from the watching PC, on the network thread.</summary>
    public Action<byte[]> RtcpArrived;

    /// <summary>Takes the watching PC's keyboard and mouse. Null until the user has allowed that, and then they meet nothing.
    /// What that PC holds goes up when this changes and when the stream ends, and after that nothing comes to the old one.</summary>
    public IPlayInputOutput Input { get => _input.Output; set => _input.Output = value; }

    public int MaxPacket => LinkCarrier.MaxPacket;

    public void SendRtp(byte[] packet, int length) => Send(packet, length);

    public void SendRtcp(byte[] packet, int length) => Send(packet, length);

    private void Send(byte[] packet, int length)
    {
        _sent = true;
        _carrier.Send(packet.AsSpan(0, length));
    }

    private void OnPacket(ReadOnlySpan<byte> packet)
    {
        if (_closed) return;
        _heard = true;
        Volatile.Write(ref _silent, 0);
        if (packet.Length >= 8 && packet[0] >> 6 == 2 && (packet[1] & 0x7F) is >= 64 and <= 95) RtcpArrived?.Invoke(packet.ToArray());
        else if (packet[0] == PlayInputWire.Message)
        {
            Span<byte> answer = stackalloc byte[PlayInputWire.AnswerSize];
            if (_input.OnMessage(packet, _talk.Host.Now, answer)) _carrier.Send(answer);
        }
    }

    /// <summary>
    /// Counts the beats since the last sign of the watching PC. A PC that
    /// was busy for a second misses beats as it misses datagrams, so a count
    /// does not take that for silence, as a comparison of times would. The
    /// next beat is set behind everything else, so an output that takes its
    /// time holds one thread.
    /// </summary>
    private void OnBeat()
    {
        try
        {
            if (_closed) return;
            int silent = _heard || _sent ? Interlocked.Increment(ref _silent) : 0;
            if (silent >= (_heard ? MostSilent : MostUntilTheFirst) || _carrier.IsUsedUp) { _talk.Lose(); return; }
            _input.Tick(_talk.Host.Now);
            _timer.Change(Beat, Timeout.InfiniteTimeSpan);
        }
        catch (ObjectDisposedException) { }                            // it was closed just now
        catch (Exception e) { SdlDiagLog.WriteLine("REMOTE PLAY stream: " + e); }
    }

    /// <summary>Ends the stream and leaves the talk open. What was held is up when this returns, also when another thread was here first.</summary>
    public void Dispose()
    {
        _closed = true;
        if (Interlocked.Exchange(ref _givenBack, 1) == 0)
        {
            _carrier.Close();
            _timer.Dispose();
            _talk.Host.GiveBack(_terms.Slot);
        }
        _input.Close();
    }
}
