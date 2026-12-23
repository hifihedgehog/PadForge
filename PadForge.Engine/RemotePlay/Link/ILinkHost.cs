namespace PadForge.Engine.RemotePlay.Link;

/// <summary>What Remote Play needs of one connection of Remote Link. <see cref="RemoteLink.LinkServer"/> gives one to each linked PC that knows it.</summary>
internal interface ILinkHost
{
    /// <summary>The other PC.</summary>
    string PeerFingerprint { get; }

    /// <summary>The connection's data key. Each stream makes its own key from it.</summary>
    byte[] DataKey { get; }

    /// <summary>The two PCs reach each other without a relay right now.</summary>
    bool IsDirect { get; }

    /// <summary>The media clock.</summary>
    long Now { get; }

    TimeProvider Timers { get; }

    /// <summary>Has this called on a thread of the pool.</summary>
    void OnPool(Action call);

    /// <summary>Sends one message of a talk over the way the connection has now, a relay too. It can wait for a
    /// rumble write to end, so no lock is held around it.</summary>
    void SendTalk(byte[] message);

    /// <summary>Sends one sealed datagram of a stream over the direct way, or not at all.</summary>
    bool SendStream(ReadOnlySpan<byte> datagram);

    /// <summary>Tells the other PC where this one can be reached, so that both open a direct way at once.</summary>
    void OfferPath();

    /// <summary>Takes a free number for a stream that will come to this PC, or gives -1 when all are taken.</summary>
    int TakeNumber();

    /// <summary>From now on the datagrams with this number are opened by this carrier, and each packet goes to
    /// <paramref name="received"/> on the network thread. The connection counts as alive while they come.</summary>
    /// <param name="watching">This PC gets the picture. Its receive loop then puts everything else aside.</param>
    void Attach(int number, LinkCarrier carrier, LinkPacket received, bool watching);

    /// <summary>Gives a number back, and with it the carrier. One more packet may come while this runs.</summary>
    void GiveBack(int number);
}
