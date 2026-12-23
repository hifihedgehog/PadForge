using System.Buffers.Binary;
using System.Security.Cryptography;

namespace PadForge.Engine.RemotePlay.Link;

/// <summary>
/// The talks of one connection. A browser's page has a WebSocket, which
/// gives it order, no loss and an end. This gives two linked PCs the same
/// over datagrams, with the rules of <see cref="RemoteLink.LinkAssignmentChannel"/>:
/// one message at a time in each direction, again every 500 ms until the
/// other PC has heard it, and over after five seconds without that. A
/// message that comes twice is answered twice and handled once. Where a
/// socket closes, a talk says so: whichever PC ends it, and for whatever
/// reason, tells the other one behind its last message. So neither PC keeps
/// a talk that is over at the other end.
///
/// Message kind 10:
///   [0]      version, 1
///   [1]      1 = a message, 2 = heard, 3 = this end of the talk is gone, 4 = touch, mouse and keyboard
///   [2..17]  the talk's number, 16 random bytes of the PC that began it
///   [18..21] the message's number in this direction (u32 LE), from 1. 0 for 4.
///   [22..]   the message, JSON in UTF-8, 32 KB at most. Nothing for 2 and 3, and one packet of <see cref="PlayInputWire"/> for 4.
/// </summary>
internal sealed class LinkTalks
{
    /// <summary>A browser's offer fits, and the datagram stays under the 64 KB that UDP takes.</summary>
    public const int LongestMessage = 32 * 1024;
    /// <summary>Where the text begins.</summary>
    public const int Header = 22;

    private const byte Version = 1, IsMessage = 1, IsHeard = 2, IsGone = 3, IsInput = 4;
    /// <summary>What another PC can make this one keep: the talks that run, those together with the ones whose end was not heard yet, and
    /// the numbers of the last ones that are over. A late copy of the first message must not begin such a talk again.</summary>
    private const int MostTalks = 16, MostKept = 64, MostOver = 64;

    private readonly Func<Action<LinkTalk>> _opened;
    private readonly Dictionary<UInt128, LinkTalk> _talks = new();
    private readonly Queue<UInt128> _past = new();
    private bool _closed;

    /// <summary>Guards the state of all talks of the connection. Nothing is sent and no handler is called under it.</summary>
    internal readonly object Gate = new();
    internal readonly ILinkHost Host;

    /// <param name="opened">Gives the handler for talks the other PC begins, or null while nobody listens.</param>
    public LinkTalks(ILinkHost host, Func<Action<LinkTalk>> opened)
    {
        Host = host;
        _opened = opened;
    }

    /// <summary>Begins a talk. Null when the connection is gone or too many run.</summary>
    public LinkTalk Open()
    {
        Span<byte> random = stackalloc byte[16];
        RandomNumberGenerator.Fill(random);
        var talk = new LinkTalk(this, BinaryPrimitives.ReadUInt128BigEndian(random));
        lock (Gate)
        {
            if (_closed || IsFull) return null;
            _talks.Add(talk.Number, talk);
        }
        return talk;
    }

    /// <summary>A talk that waits for its end to be heard takes no place of one that runs. A browser's pages can come and go quickly.</summary>
    private bool IsFull => _talks.Count >= MostKept || _talks.Values.Count(talk => !talk.IsEnding) >= MostTalks;

    /// <summary>Takes one message of kind 10. The connection's own seal and replay window are behind it.</summary>
    public void Receive(byte[] m)
    {
        if (m.Length is < Header or > Header + LongestMessage || m[0] != Version) return;
        var number = BinaryPrimitives.ReadUInt128BigEndian(m.AsSpan(2));
        uint n = BinaryPrimitives.ReadUInt32LittleEndian(m.AsSpan(18));
        LinkTalk talk;
        if (m[1] == IsHeard)
        {
            lock (Gate) _talks.TryGetValue(number, out talk);
            talk?.OnHeard(n);
            return;
        }
        if (m[1] == IsInput)
        {
            lock (Gate) _talks.TryGetValue(number, out talk);
            talk?.OnInput(m.AsSpan(Header));
            return;
        }
        if (m[1] is not (IsMessage or IsGone) || n == 0) return;
        bool answer;
        lock (Gate)
        {
            if (_closed) return;
            bool known = _talks.TryGetValue(number, out talk);
            if (m[1] == IsGone)
            {
                if (known) talk.OnGone();
                else OnOver(number);                                   // its first message may still be on the way, and is too late
                answer = true;
            }
            else
            {
                if (!known)
                {
                    if (n != 1 || _past.Contains(number) || IsFull || _opened() is not { } opened) return;
                    talk = new LinkTalk(this, number);
                    _talks.Add(number, talk);
                    var begun = talk;
                    talk.Post(() => opened(begun));
                }
                answer = talk.OnMessage(n, m);
            }
        }
        if (answer) SayHeard(number, n);
    }

    internal void SayHeard(UInt128 talk, uint n) => Host.SendTalk(Write(IsHeard, talk, n, []));

    internal static byte[] WriteMessage(UInt128 talk, uint n, byte[] text) => Write(IsMessage, talk, n, text);

    internal static byte[] WriteGone(UInt128 talk, uint n) => Write(IsGone, talk, n, []);

    internal static byte[] WriteInput(UInt128 talk, ReadOnlySpan<byte> packet) => Write(IsInput, talk, 0, packet);

    private static byte[] Write(byte kind, UInt128 talk, uint n, ReadOnlySpan<byte> text)
    {
        var m = new byte[Header + text.Length];
        m[0] = Version;
        m[1] = kind;
        BinaryPrimitives.WriteUInt128BigEndian(m.AsSpan(2), talk);
        BinaryPrimitives.WriteUInt32LittleEndian(m.AsSpan(18), n);
        text.CopyTo(m.AsSpan(Header));
        return m;
    }

    /// <summary>Keeps the number of a talk that is over, and nothing else of it. Called under the gate.</summary>
    internal void OnOver(UInt128 number)
    {
        _talks.Remove(number);
        if (_past.Contains(number)) return;
        _past.Enqueue(number);
        if (_past.Count > MostOver) _past.Dequeue();
    }

    /// <summary>The connection is gone, and with it every talk and every stream.</summary>
    public void Close()
    {
        LinkTalk[] open;
        lock (Gate)
        {
            _closed = true;
            open = [.. _talks.Values];
        }
        foreach (var talk in open) talk.Finish(LinkTalkEnd.Disconnected);
    }
}
