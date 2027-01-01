using System.Xml.Serialization;
using PadForge.Engine.Privacy;
using PadForge.Engine.Sound;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>A sound output of this PC in PadForge.xml, with how the user
    /// wants to hear other PCs on it.</summary>
    public sealed class WatchOutputData
    {
        /// <summary>Windows' ID of the output.</summary>
        [XmlAttribute] public string Id { get; set; }

        /// <summary>Its name at the last change.</summary>
        [XmlAttribute] public string Name { get; set; }

        [XmlElement] public SoundShape Shape { get; set; } = new();
    }

    /// <summary>How the user wants to hear other PCs, for each output of this one
    /// that they changed something for: a headphone's curve is wrong for a
    /// speaker. An output that is gone keeps its entry, since it may come back.
    /// An entry is replaced, never changed.</summary>
    internal sealed class WatchOutputs
    {
        /// <summary>The most outputs kept. A new one past it takes the place of
        /// the one that was changed the longest ago.</summary>
        internal const int Most = 64;

        internal static WatchOutputs Shared { get; } = new();

        private readonly object _sync = new();
        /// <summary>The one changed last comes last.</summary>
        private readonly List<WatchOutputData> _outputs = [];

        /// <summary>The user changed something for the output with that ID, which
        /// PadForge.xml keeps. Null for all of them, after a file was
        /// loaded.</summary>
        internal event Action<string> Changed;

        /// <summary>How the user wants to hear the output with that ID. One they
        /// never changed has what a new one has. Called on the speaker's threads
        /// too.</summary>
        internal SoundShape ShapeOf(string id)
        {
            lock (_sync) return _outputs.Find(o => Is(o, id))?.Shape ?? new SoundShape();
        }

        internal void Keep(string id, string name, SoundShape shape)
        {
            lock (_sync)
            {
                _outputs.RemoveAll(o => Is(o, id));
                if (_outputs.Count >= Most) _outputs.RemoveAt(0);
                _outputs.Add(new WatchOutputData { Id = id, Name = name, Shape = shape });
            }
            Changed?.Invoke(id);
        }

        /// <summary>Takes what PadForge.xml holds, or nothing.</summary>
        internal void Load(WatchOutputData[] data)
        {
            lock (_sync)
            {
                _outputs.Clear();
                foreach (var output in data ?? [])
                {
                    if (string.IsNullOrWhiteSpace(output?.Id) || _outputs.Exists(o => Is(o, output.Id))) continue;
                    output.Shape = Normalize(output.Shape ?? new SoundShape());
                    _outputs.Add(output);
                }
                // The last ones are the ones changed last.
                if (_outputs.Count > Most) _outputs.RemoveRange(0, _outputs.Count - Most);
            }
            Changed?.Invoke(null);
        }

        /// <summary>What goes into PadForge.xml, or null when there is
        /// nothing.</summary>
        internal WatchOutputData[] Save()
        {
            lock (_sync) return _outputs.Count == 0 ? null : _outputs.ToArray();
        }

        /// <summary>The values a read and a recording must never carry: the
        /// outputs' names. A Bluetooth headset has the one its owner gave it, and
        /// Windows does not list it while it is away.</summary>
        internal void PrivateValues(List<(PrivateKind Kind, string Value)> into)
        {
            lock (_sync) into.AddRange(_outputs.Select(o => (PrivateKind.AudioDevice, o.Name)));
        }

        /// <summary>Every value inside its range, a hand-edited file's
        /// included.</summary>
        private static SoundShape Normalize(SoundShape shape)
        {
            static double Within(double value, double least, double most, double otherwise)
                => double.IsFinite(value) ? Math.Clamp(value, least, most) : otherwise;
            var usual = new SoundShape();
            shape.EqBands ??= string.Empty;
            shape.EqPreampDb = Within(shape.EqPreampDb, SoundShape.MinPreampDb, SoundShape.MaxPreampDb, usual.EqPreampDb);
            shape.CrossfeedLevel = shape.CrossfeedLevel is < 0 or > CrossfeedStage.MaxLevel ? 0 : shape.CrossfeedLevel;
            shape.CrossfeedCutHz = Math.Clamp(shape.CrossfeedCutHz, CrossfeedStage.MinCutHz, CrossfeedStage.MaxCutHz);
            shape.CrossfeedFeedDb = Within(shape.CrossfeedFeedDb, CrossfeedStage.MinFeedDb, CrossfeedStage.MaxFeedDb, usual.CrossfeedFeedDb);
            shape.LimiterCeiling = Math.Clamp(shape.LimiterCeiling, SoundShape.MinLimiterCeiling, 100);
            return shape;
        }

        private static bool Is(WatchOutputData output, string id) => string.Equals(output.Id, id, StringComparison.OrdinalIgnoreCase);
    }
}
