using System;
using System.Xml.Serialization;

namespace PadForge.Services
{
    /// <summary>What a Touch Controller control's label shows (#599). Saved
    /// by name.</summary>
    public enum TouchControllerLabels
    {
        /// <summary>The label written in the pad, or the control's slot name
        /// when none is written.</summary>
        AsWritten = 0,

        /// <summary>No label.</summary>
        None = 1,

        /// <summary>What the control does on the virtual controller its
        /// device is assigned to, in that controller's own glyph or name.</summary>
        FollowMapping = 2,
    }

    /// <summary>How a stick added in Arrange plays (#599): New Sticks. Saved
    /// by name.</summary>
    public enum TouchControllerNewStick
    {
        /// <summary>Its base appears where the thumb lands inside its box.</summary>
        Floating = 0,

        /// <summary>Its base stays at its box's middle.</summary>
        Fixed = 1,
    }

    /// <summary>
    /// The Touch Controller's app-wide settings (#599), in PadForge.xml as
    /// one element of the app settings, and the pads built for it
    /// (<see cref="Pads"/>). Null in a file from before the Touch
    /// Controller, which reads as the defaults and no pads. Whether the
    /// Touch Controller is on and which pad shows are the profile's
    /// (AppSettingsData.EnableTouchController and TouchControllerPadId, and
    /// the same on each ProfileData).
    ///
    /// <para>Defaults: opacity 0.7 at rest, RetroArch's overlay opacity
    /// default (config.def.h, read for the design); every notice and fade
    /// off; Size 1, the pad's own; labels as written; new sticks floating,
    /// the Touch Adaptation Kit's relative default; new D-pads eight-way, the
    /// Kit's default; sliding between buttons on; the primary
    /// display; shown in recordings.</para>
    /// </summary>
    public class TouchControllerData
    {
        public const double MinOpacity = 0.1, MaxOpacity = 1, DefaultOpacity = 0.7;
        public const int MaxFadeIdleSeconds = 600;
        public const double MinSize = 0.5, MaxSize = 2, DefaultSize = 1;

        /// <summary>The controls' opacity at rest, 0.1 to 1. A pressed
        /// control lights at full.</summary>
        [XmlElement] public double Opacity { get; set; } = DefaultOpacity;

        /// <summary>Fade When Idle: the seconds after the last touch at which
        /// the pad fades, 0 for off.</summary>
        [XmlElement] public int FadeIdleSeconds { get; set; }

        /// <summary>Fade While Another Device Plays: the pad fades while a
        /// device on the same virtual controller sends input.</summary>
        [XmlElement] public bool FadeWhileOtherPlays { get; set; }

        /// <summary>How many times its own size the pad is drawn, 0.5 to 2,
        /// before it shrinks to fit the display.</summary>
        [XmlElement] public double Size { get; set; } = DefaultSize;

        [XmlElement] public TouchControllerLabels Labels { get; set; } = TouchControllerLabels.AsWritten;

        [XmlElement] public TouchControllerNewStick NewSticks { get; set; } = TouchControllerNewStick.Floating;

        /// <summary>New D-Pads: 8 or 4 ways.</summary>
        [XmlElement] public int NewDpadWays { get; set; } = 8;

        /// <summary>A thumb that slides from one button onto another lets
        /// the first go and presses the second.</summary>
        [XmlElement] public bool SlideBetweenButtons { get; set; } = true;

        [XmlElement] public bool PressSound { get; set; }

        [XmlElement] public bool PressRumble { get; set; }

        /// <summary>The display the pad shows on, by its Windows name
        /// (\\.\DISPLAY2), as Screen Color and the crosshairs name one.
        /// Empty is the primary display.</summary>
        [XmlElement] public string Display { get; set; } = string.Empty;

        /// <summary>The pad stays on the screen and is left out of
        /// screenshots, recordings and streams.</summary>
        [XmlElement] public bool HideFromRecordings { get; set; }

        /// <summary>
        /// Every pad built for the Touch Controller, once for every profile
        /// to choose from: what <see cref="PadForge.Common.TouchController.TouchControllerPads"/>
        /// keeps, in the order the pads were made. Null when there are none,
        /// so a file without pads has no element for them, as
        /// AppSettingsData.KeyboardScreens has none at the defaults. The
        /// store brings a hand-edited pad inside its rules when the file is
        /// loaded (TouchControllerPadRules), so <see cref="Normalize"/> leaves them.
        /// </summary>
        [XmlArray("Pads")]
        [XmlArrayItem("Pad")]
        public TouchControllerPadData[] Pads { get; set; }

        /// <summary>Every setting inside its range, a hand-edited file's
        /// included. NaN and the infinities read as the default. The pads are
        /// the store's to bring inside their rules.</summary>
        public TouchControllerData Normalize()
        {
            Opacity = Within(Opacity, MinOpacity, MaxOpacity, DefaultOpacity);
            FadeIdleSeconds = Math.Clamp(FadeIdleSeconds, 0, MaxFadeIdleSeconds);
            Size = Within(Size, MinSize, MaxSize, DefaultSize);
            if (!Enum.IsDefined(Labels)) Labels = TouchControllerLabels.AsWritten;
            if (!Enum.IsDefined(NewSticks)) NewSticks = TouchControllerNewStick.Floating;
            if (NewDpadWays is not (4 or 8)) NewDpadWays = 8;
            Display ??= string.Empty;
            return this;
        }

        public static double Within(double value, double least, double most, double fallback)
            => double.IsFinite(value) ? Math.Clamp(value, least, most) : fallback;

        /// <summary>A copy of the settings. The pads are the same array: a
        /// pad's data is read on a load and written new on each save, never
        /// changed in place.</summary>
        public TouchControllerData Clone() => (TouchControllerData)MemberwiseClone();

        /// <summary>A stick's mode for a new stick.</summary>
        public static string StickModeOf(TouchControllerNewStick stick)
            => stick == TouchControllerNewStick.Fixed
                ? PadForge.Common.TouchController.TouchControllerControl.StickFixed
                : PadForge.Common.TouchController.TouchControllerControl.StickFloating;
    }
}

namespace PadForge.Services
{
    /// <summary>
    /// A Touch Controller pad as PadForge.xml keeps it (#599), inside
    /// <see cref="TouchControllerData.Pads"/>: its id, which a profile names
    /// it by (TouchControllerPadId), its name, the shape of the screen of
    /// each arrangement, width over height, its controls and the grip's
    /// place in each arrangement. A part that is absent is null, and a
    /// number that is absent reads as no number, which the store's rules
    /// give a value (TouchControllerPadRules.Clean).
    /// </summary>
    public class TouchControllerPadData
    {
        [XmlAttribute] public string Id { get; set; }
        [XmlAttribute] public string Name { get; set; }

        /// <summary>The first arrangement's screen.</summary>
        [XmlAttribute] public double Aspect { get; set; } = double.NaN;

        /// <summary>The second arrangement's screen, 0 for none.</summary>
        [XmlAttribute] public double Aspect2 { get; set; }
        public bool ShouldSerializeAspect2() => Aspect2 > 0;

        [XmlElement("Control")]
        public TouchControllerControlData[] Controls { get; set; }

        /// <summary>The grip's middle in the first arrangement, null for the
        /// top's middle.</summary>
        [XmlElement] public TouchControllerPointData Grip { get; set; }

        /// <summary>The grip's middle in the second arrangement.</summary>
        [XmlElement] public TouchControllerPointData Grip2 { get; set; }
    }

    /// <summary>One control of a pad: its kind, its box in the first
    /// arrangement as shares of that screen, its slot code, its label, its
    /// kind's choice, and its box in the second arrangement when the pad has
    /// one. Kind and the choices are words, so a hand-edited word the store
    /// does not know drops one control or one choice, never the file.</summary>
    public class TouchControllerControlData
    {
        [XmlAttribute] public string Kind { get; set; }
        [XmlAttribute] public double X { get; set; } = double.NaN;
        [XmlAttribute] public double Y { get; set; } = double.NaN;
        [XmlAttribute] public double W { get; set; } = double.NaN;
        [XmlAttribute] public double H { get; set; } = double.NaN;
        [XmlAttribute] public int Code { get; set; }

        [XmlAttribute] public string Label { get; set; }
        public bool ShouldSerializeLabel() => !string.IsNullOrEmpty(Label);

        /// <summary>A button's shape: round or pill.</summary>
        [XmlAttribute] public string Shape { get; set; }
        public bool ShouldSerializeShape() => Shape != null;

        /// <summary>A stick's mode: floating or fixed.</summary>
        [XmlAttribute] public string StickMode { get; set; }
        public bool ShouldSerializeStickMode() => StickMode != null;

        /// <summary>A D-pad's ways: 8 or 4.</summary>
        [XmlAttribute] public int DpadWays { get; set; }
        public bool ShouldSerializeDpadWays() => DpadWays != 0;

        /// <summary>A trigger's style: slide or press.</summary>
        [XmlAttribute] public string TriggerStyle { get; set; }
        public bool ShouldSerializeTriggerStyle() => TriggerStyle != null;

        /// <summary>The control's box in the second arrangement.</summary>
        [XmlElement] public TouchControllerBoxData Second { get; set; }
    }

    /// <summary>A control's box as shares of a screen.</summary>
    public class TouchControllerBoxData
    {
        [XmlAttribute] public double X { get; set; } = double.NaN;
        [XmlAttribute] public double Y { get; set; } = double.NaN;
        [XmlAttribute] public double W { get; set; } = double.NaN;
        [XmlAttribute] public double H { get; set; } = double.NaN;
    }

    /// <summary>A point as shares of a screen. A pair with a coordinate
    /// absent is not kept.</summary>
    public class TouchControllerPointData
    {
        [XmlAttribute] public double X { get; set; } = double.NaN;
        [XmlAttribute] public double Y { get; set; } = double.NaN;
    }
}
