using System;
using System.Text.Json;
using System.Xml.Serialization;
using PadForge.Engine.Common;

namespace PadForge.Services.RemotePlay
{
    /// <summary>Whether a device may watch this PC. Saved by name.</summary>
    public enum RemotePlayPermission
    {
        /// <summary>A card on this PC asks each time.</summary>
        Ask = 0,

        /// <summary>It starts at once.</summary>
        Always = 1,

        /// <summary>It is refused at once, and no card shows.</summary>
        Never = 2,
    }

    /// <summary>What a viewer's picture is made for. Saved by name.</summary>
    public enum RemotePlayQuality
    {
        /// <summary>Up to 1080 lines and 60 frames a second.</summary>
        Balanced = 0,

        /// <summary>The display's own size, up to what the viewer can
        /// show.</summary>
        Best = 1,

        /// <summary>The least delay: up to 720 lines, at the viewer's own
        /// refresh rate.</summary>
        Fastest = 2,
    }

    /// <summary>What a picture made by hand is encoded in. Saved by
    /// name.</summary>
    public enum RemotePlayCodec
    {
        /// <summary>HEVC where this PC encodes it and the viewer decodes it
        /// well, and H.264 else.</summary>
        Automatic = 0,

        Hevc = 1,
        H264 = 2,
    }

    /// <summary>How the picture sits on the viewer's screen. Saved by
    /// name.</summary>
    public enum RemotePlayFit
    {
        /// <summary>All of it, with bars where the shapes differ.</summary>
        Whole = 0,

        /// <summary>No bars: what does not fit is cut off.</summary>
        Fill = 1,
    }

    /// <summary>What a finger on the viewer's picture does at this PC. Saved
    /// by name.</summary>
    public enum RemotePlayTouch
    {
        /// <summary>It touches the screen where it is.</summary>
        Screen = 0,

        /// <summary>Nothing. A finger only moves and zooms the picture on its
        /// own screen.</summary>
        Off = 1,

        /// <summary>It moves the pointer from where that is, as on a laptop's
        /// touchpad.</summary>
        Touchpad = 2,
    }

    /// <summary>
    /// What one device picked for its picture, its sound and the pad over
    /// them. Kept on this PC with the device, because a browser may drop what
    /// a page stored: Safari deletes it after seven days without a visit,
    /// and keeps the cookie that names the device.
    /// </summary>
    public sealed class RemotePlayView
    {
        public const double LeastPointer = 1, MostPointer = 5;
        public const double LeastOpacity = 0.1, MostOpacity = 1, DefaultOpacity = 0.6;

        /// <summary>The pad drawn see-through over the picture.</summary>
        public const string StandardPad = "standard";

        /// <summary>No pad: only the picture.</summary>
        public const string NoPad = "none";

        /// <summary>What a built pad's name starts with, before its ID in
        /// <see cref="WebCustomLayoutStore"/>.</summary>
        public const string CustomPad = "custom:";

        public const int LeastLines = 128, MostLines = 8640, LeastFrames = 5, MostFrames = 1000, LeastKbit = 100, MostKbit = 1_000_000;

        [XmlAttribute] public RemotePlayQuality Quality { get; set; }

        /// <summary>The picture is made by the four values below in place of
        /// <see cref="Quality"/>. That one is
        /// <see cref="RemotePlayQuality.Best"/> then, which is what a PadForge
        /// up to 7.1.1 makes of it. The values stay while this is
        /// off.</summary>
        [XmlAttribute] public bool Custom { get; set; }

        /// <summary>The picture's shorter side in pixels, and its longer one
        /// follows the display's shape. 0 is automatic, here and in the next
        /// two.</summary>
        [XmlAttribute] public int Lines { get; set; }

        /// <summary>Pictures a second.</summary>
        [XmlAttribute] public int Frames { get; set; }

        /// <summary>Thousands of bits a second.</summary>
        [XmlAttribute] public int Kbit { get; set; }

        [XmlAttribute] public RemotePlayCodec Codec { get; set; }

        [XmlAttribute] public bool Sound { get; set; } = true;

        /// <summary>The picture comes in HDR while both displays are in it. For
        /// the watch window alone, like the next one.</summary>
        [XmlAttribute] public bool Hdr { get; set; } = true;

        /// <summary>The channels of the sound: 2, 6 or 8, or 0 for as many as the
        /// output has.</summary>
        [XmlAttribute] public int Channels { get; set; }

        /// <summary>The display shown, by its Windows name (\\.\DISPLAY2).
        /// Empty is the main display.</summary>
        [XmlAttribute] public string Display { get; set; } = string.Empty;

        /// <summary>How many times its own size the pointer is drawn.</summary>
        [XmlAttribute] public double Pointer { get; set; } = LeastPointer;

        [XmlAttribute] public RemotePlayFit Fit { get; set; }

        [XmlAttribute] public RemotePlayTouch Touch { get; set; }

        [XmlAttribute] public string Pad { get; set; } = StandardPad;

        /// <summary>How solid the pad is over the picture.</summary>
        [XmlAttribute] public double PadOpacity { get; set; } = DefaultOpacity;

        /// <summary>The picture starts as the page opens.</summary>
        [XmlAttribute] public bool PlayOnOpen { get; set; } = true;

        internal RemotePlayView Clone() => (RemotePlayView)MemberwiseClone();

        /// <summary>Every value inside its range, a hand-edited file's
        /// included.</summary>
        internal RemotePlayView Normalize()
        {
            if (!Enum.IsDefined(Quality)) Quality = RemotePlayQuality.Balanced;
            if (!Enum.IsDefined(Codec)) Codec = RemotePlayCodec.Automatic;
            Lines = Picked(Lines, LeastLines, MostLines);
            Frames = Picked(Frames, LeastFrames, MostFrames);
            Kbit = Picked(Kbit, LeastKbit, MostKbit);
            if (Channels is not (2 or 6 or 8)) Channels = 0;
            if (!Enum.IsDefined(Fit)) Fit = RemotePlayFit.Whole;
            if (!Enum.IsDefined(Touch)) Touch = RemotePlayTouch.Screen;
            Pointer = Within(Pointer, LeastPointer, MostPointer, LeastPointer);
            PadOpacity = Within(PadOpacity, LeastOpacity, MostOpacity, DefaultOpacity);
            Display = Cut(Display, 64);
            if (!IsPad(Pad)) Pad = StandardPad;
            return this;
        }

        /// <summary>This view with what a page's message names changed. A
        /// value the message leaves out, or gives in another shape, stays as
        /// it is.</summary>
        internal RemotePlayView With(JsonElement message)
        {
            var next = Clone();
            if (message.ValueKind != JsonValueKind.Object) return next;
            // Whoever names a quality and says nothing of Custom does not know it.
            if (Name(message, "quality") is { } quality && Enum.TryParse(quality, true, out RemotePlayQuality q)) (next.Quality, next.Custom) = (q, false);
            if (Flag(message, "custom") is { } custom) next.Custom = custom;
            if (Number(message, "lines") is { } lines) next.Lines = Whole(lines);
            if (Number(message, "frames") is { } frames) next.Frames = Whole(frames);
            if (Number(message, "kbit") is { } kbit) next.Kbit = Whole(kbit);
            next.Codec = Name(message, "codec") switch
            {
                "" => RemotePlayCodec.Automatic,
                "hevc" => RemotePlayCodec.Hevc,
                "h264" => RemotePlayCodec.H264,
                _ => next.Codec,
            };
            if (Name(message, "fit") is { } fit && Enum.TryParse(fit, true, out RemotePlayFit f)) next.Fit = f;
            if (Name(message, "touch") is { } touch && Enum.TryParse(touch, true, out RemotePlayTouch t)) next.Touch = t;
            if (Name(message, "display") is { } display) next.Display = display;
            if (Name(message, "pad") is { } pad && IsPad(pad)) next.Pad = pad;
            if (Flag(message, "sound") is { } sound) next.Sound = sound;
            if (Flag(message, "playOnOpen") is { } open) next.PlayOnOpen = open;
            if (Number(message, "pointer") is { } pointer) next.Pointer = pointer;
            if (Number(message, "padOpacity") is { } opacity) next.PadOpacity = opacity;
            return next.Normalize();
        }

        /// <summary>The view as the page reads it.</summary>
        internal object ForPage() => new
        {
            quality = Quality.ToString().ToLowerInvariant(),
            custom = Custom,
            lines = Lines,
            frames = Frames,
            kbit = Kbit,
            codec = Codec == RemotePlayCodec.Automatic ? string.Empty : Codec.ToString().ToLowerInvariant(),
            sound = Sound,
            display = Display,
            pointer = Pointer,
            fit = Fit.ToString().ToLowerInvariant(),
            touch = Touch.ToString().ToLowerInvariant(),
            pad = Pad,
            padOpacity = PadOpacity,
            playOnOpen = PlayOnOpen,
        };

        private static bool IsPad(string pad)
            => pad is StandardPad or NoPad
               || (pad != null && pad.Length <= CustomPad.Length + 32 && pad.StartsWith(CustomPad, StringComparison.Ordinal));

        private static string Name(JsonElement message, string name)
            => message.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static bool? Flag(JsonElement message, string name)
            => message.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

        private static double? Number(JsonElement message, string name)
            => message.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out double d) ? d : null;

        private static int Whole(double value) => (int)Math.Round(Math.Clamp(value, 0, int.MaxValue));

        private static int Picked(int value, int least, int most) => value <= 0 ? 0 : Math.Clamp(value, least, most);

        private static double Within(double value, double least, double most, double otherwise)
            => double.IsFinite(value) ? Math.Clamp(value, least, most) : otherwise;

        private static string Cut(string text, int most)
        {
            text = XmlSafeText.Clean(text ?? string.Empty);
            return text.Length <= most ? text : text.Substring(0, most);
        }
    }

    /// <summary>One device the user answered for, in PadForge.xml. A
    /// browser's key is kept as its SHA-256 hash only.</summary>
    public sealed class RemotePlayDeviceData
    {
        [XmlAttribute] public string Id { get; set; }
        [XmlAttribute] public string Name { get; set; }

        /// <summary>SHA-256 of a browser's key, lower hex. The key itself is
        /// never written.</summary>
        [XmlAttribute] public string KeyHash { get; set; }

        /// <summary>A linked PC's fingerprint, in place of a key.</summary>
        [XmlAttribute] public string Peer { get; set; }

        [XmlAttribute] public RemotePlayPermission Permission { get; set; }

        /// <summary>It may also control this PC, with touch, mouse and
        /// keyboard.</summary>
        [XmlAttribute] public bool Input { get; set; }

        [XmlAttribute] public DateTime Added { get; set; }
        [XmlAttribute] public DateTime LastWatched { get; set; }
        [XmlElement] public RemotePlayView View { get; set; }
    }
}
