using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using PadForge.Engine.RemotePlay.Link;

namespace PadForge.Engine.RemoteLink
{
    /// <summary>
    /// A device list in pieces, each a datagram of its own. The network cuts
    /// up a datagram that one packet does not hold, and there are routers
    /// that pass no part of such a one on, so a long list never arrived.
    /// Pieces go only to a peer whose capability bytes say that it reads
    /// them. Every other peer gets each list whole.
    ///
    /// <para>A list keeps its number as long as nothing in it changes, and it
    /// goes out every two seconds. The peer keeps the pieces that came, so a
    /// later sending only has to bring the lost ones.</para>
    ///
    /// A piece before it is sealed, in the handshake and on the session:
    ///   [0..3] the list's number (u32 LE), higher for each list that differs from the one before it
    ///   [4]    which piece it is, from 0
    ///   [5]    how many there are, 2 to 56
    ///   [6..]  its bytes of the list: 1,185, and what is left in the last one
    /// </summary>
    internal sealed class DeviceListPieces
    {
        /// <summary>Which capability byte says that a peer reads pieces, and since which version of them.</summary>
        private const int Capability = 3, Version = 1;

        /// <summary>The longest message before it is sealed: a packet of a stream, less what the handshake's channel puts in
        /// front. Sealed and with its headers it has 1,278 bytes there, and every IPv6 path carries 1,280.</summary>
        internal const int MaxPacket = LinkCarrier.MaxPacket - UdpControlChannel.HeaderLen;
        /// <summary>Where a piece's bytes of the list begin, how many it has, and how many pieces the longest list takes. The
        /// handshake sends all of them before it reads, so they stay below the messages its channel holds unread.</summary>
        internal const int Header = 6, PieceSize = MaxPacket - Header,
            MostPieces = (LinkConnection.MaxListPayload + PieceSize - 1) / PieceSize;

        internal static bool ReadBy(byte[] capabilities)
            => capabilities != null && capabilities.Length > Capability && capabilities[Capability] >= Version;

        /// <summary>The pieces of a list, or null when it goes whole: one packet holds it, or it is longer than a list may be.</summary>
        internal static byte[][] Cut(byte[] list, uint number)
        {
            if (list.Length is <= MaxPacket or > LinkConnection.MaxListPayload) return null;
            var pieces = new byte[(list.Length + PieceSize - 1) / PieceSize][];
            for (int i = 0; i < pieces.Length; i++)
            {
                var part = list.AsSpan(i * PieceSize, Math.Min(PieceSize, list.Length - i * PieceSize));
                var piece = pieces[i] = new byte[Header + part.Length];
                BinaryPrimitives.WriteUInt32LittleEndian(piece, number);
                piece[4] = (byte)i;
                piece[5] = (byte)pieces.Length;
                part.CopyTo(piece.AsSpan(Header));
            }
            return pieces;
        }

        /// <summary>Whether a message can be a piece of a list: there are others, and each one but the last is full.</summary>
        private static bool MakesSense(byte[] piece)
        {
            if (piece.Length <= Header) return false;
            int i = piece[4], count = piece[5], size = piece.Length - Header;
            return count is >= 2 and <= MostPieces && i < count && (i < count - 1 ? size == PieceSize : size <= PieceSize);
        }

        /// <summary>Whether a message is the next piece of the list that these ones began, on a channel that keeps the order.</summary>
        internal static bool Follows(List<byte[]> pieces, byte[] next)
            => MakesSense(next) && next[4] == pieces.Count
                && (pieces.Count == 0 || next[5] == pieces[0][5] && next.AsSpan(0, 4).SequenceEqual(pieces[0].AsSpan(0, 4)));

        /// <summary>The list that was cut into these pieces, or null when it is longer than one may be.</summary>
        internal static byte[] Join(IReadOnlyList<byte[]> pieces)
        {
            int size = pieces.Sum(piece => piece.Length - Header);
            if (size > LinkConnection.MaxListPayload) return null;
            var list = new byte[size];
            for (int i = 0; i < pieces.Count; i++) pieces[i].AsSpan(Header).CopyTo(list.AsSpan(i * PieceSize));
            return list;
        }

        // ── One connection ──────────────────────────────────────────────────

        private readonly bool _peerReads;
        private readonly Action<byte[], uint> _arrived;

        // Guarded by the connection's send gate.
        private byte[] _sent;
        private uint _number;

        // Guarded by the queue itself, which is held to put one piece in or to take one out.
        private readonly Queue<(byte[] Piece, uint Sequence)> _came = new();
        private bool _reading;

        // Only the one thread of the pool that reads the queue has these.
        private byte[][] _pieces;
        private uint? _of;
        private uint _newest;

        /// <param name="arrived">Takes a list that is complete and the sequence of its newest piece. Called on the pool, for one
        /// list at a time, and does not throw.</param>
        internal DeviceListPieces(byte[] peerCapabilities, Action<byte[], uint> arrived)
        {
            _peerReads = ReadBy(peerCapabilities);
            _arrived = arrived;
        }

        /// <summary>The pieces in which a list goes to the peer, or null when it goes whole. Every list that goes out passes here,
        /// under the connection's send gate.</summary>
        internal byte[][] Cut(byte[] list)
        {
            if (!_peerReads) return null;
            if (_sent == null || !list.AsSpan().SequenceEqual(_sent)) _number++;
            _sent = list;
            return Cut(list, _number);
        }

        /// <summary>Takes a piece from a thread that receives. Input packets wait for that thread, so it only puts the piece aside,
        /// and one of the pool does the rest. When more pieces wait than the longest list has, this one is lost and comes with a
        /// later sending.</summary>
        internal void Receive(byte[] piece, uint sequence)
        {
            if (piece.Length > MaxPacket) return;
            lock (_came)
            {
                if (_came.Count >= MostPieces) return;
                _came.Enqueue((piece, sequence));
                if (_reading) return;
                _reading = true;
            }
            ThreadPool.UnsafeQueueUserWorkItem(static pieces => pieces.Read(), this, false);
        }

        private void Read()
        {
            while (true)
            {
                (byte[] Piece, uint Sequence) next;
                lock (_came)
                    if (!_came.TryDequeue(out next)) { _reading = false; return; }
                if (Add(next.Piece, next.Sequence) is { } list) _arrived(list, _newest);
            }
        }

        /// <summary>Keeps one piece, and gives the list when none is missing any more. Pieces of one list are kept at a time: those
        /// of a newer one take their place, and those of an older one are dropped.</summary>
        private byte[] Add(byte[] piece, uint sequence)
        {
            if (!MakesSense(piece)) return null;
            uint number = BinaryPrimitives.ReadUInt32LittleEndian(piece);
            if (_of is { } of && number != of && !AntiReplayWindow.IsAfter(number, of)) return null;
            if (_pieces?.Length != piece[5] || number != _of)
            {
                _pieces = new byte[piece[5]][];
                _newest = sequence;
            }
            _of = number;
            _pieces[piece[4]] = piece;
            // The list is as new as its newest piece. A whole list that went out after it still wins over it.
            if (AntiReplayWindow.IsAfter(sequence, _newest)) _newest = sequence;
            if (Array.IndexOf(_pieces, null) >= 0) return null;
            byte[] list = Join(_pieces);
            _pieces = null;
            return list;
        }
    }
}
