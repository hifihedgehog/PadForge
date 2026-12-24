using System.Xml.Serialization;
using PadForge.Engine.Privacy;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>A PC that was watched from here, in PadForge.xml: what the user
    /// picked for its picture, how loud it is here, and where its window
    /// stood.</summary>
    public sealed class WatchData
    {
        /// <summary>The other PC's fingerprint.</summary>
        [XmlAttribute] public string Peer { get; set; }

        /// <summary>0 to 100.</summary>
        [XmlAttribute] public int Volume { get; set; } = 100;

        /// <summary>The window's place (<see cref="WatchPlace"/>). Without a
        /// width there is none.</summary>
        [XmlAttribute] public int Left { get; set; }
        [XmlAttribute] public int Top { get; set; }
        [XmlAttribute] public int Width { get; set; }
        [XmlAttribute] public int Height { get; set; }
        [XmlAttribute] public bool Maximized { get; set; }

        [XmlElement] public RemotePlayView View { get; set; } = new();

        internal WatchPlace? Place
        {
            get => Width > 0 && Height > 0 ? new(Left, Top, Width, Height, Maximized) : null;
            init => (Left, Top, Width, Height, Maximized) = value ?? default;
        }
    }

    /// <summary>What is remembered of each PC that was watched from here. An
    /// entry is replaced, never changed.</summary>
    internal sealed class WatchStore
    {
        /// <summary>The most PCs kept. A new one past it takes the place of the
        /// one that was watched the longest ago.</summary>
        internal const int Most = 32;

        internal static WatchStore Shared { get; } = new();

        private readonly object _sync = new();
        /// <summary>The one watched last comes last.</summary>
        private readonly List<WatchData> _pcs = [];

        /// <summary>PadForge.xml keeps what changed.</summary>
        internal event Action Changed;

        internal WatchData Find(string peer)
        {
            lock (_sync) return _pcs.Find(p => Is(p, peer));
        }

        internal void Keep(WatchData pc)
        {
            lock (_sync)
            {
                _pcs.RemoveAll(p => Is(p, pc.Peer));
                if (_pcs.Count >= Most) _pcs.RemoveAt(0);
                _pcs.Add(pc);
            }
            Changed?.Invoke();
        }

        /// <summary>Takes what PadForge.xml holds, or nothing.</summary>
        internal void Load(WatchData[] data)
        {
            lock (_sync)
            {
                _pcs.Clear();
                foreach (var pc in data ?? [])
                {
                    if (string.IsNullOrWhiteSpace(pc?.Peer) || _pcs.Exists(p => Is(p, pc.Peer))) continue;
                    pc.Volume = Math.Clamp(pc.Volume, 0, 100);
                    pc.View = (pc.View ?? new RemotePlayView()).Normalize();
                    _pcs.Add(pc);
                    if (_pcs.Count == Most) break;
                }
            }
        }

        /// <summary>What goes into PadForge.xml, or null when there is
        /// nothing.</summary>
        internal WatchData[] Save()
        {
            lock (_sync) return _pcs.Count == 0 ? null : _pcs.ToArray();
        }

        /// <summary>The values a read and a recording must never carry: each
        /// PC's fingerprint.</summary>
        internal void PrivateValues(List<(PrivateKind Kind, string Value)> into)
        {
            lock (_sync) into.AddRange(_pcs.Select(p => (PrivateKind.Peer, p.Peer)));
        }

        private static bool Is(WatchData pc, string peer) => string.Equals(pc.Peer, peer, StringComparison.OrdinalIgnoreCase);
    }
}
