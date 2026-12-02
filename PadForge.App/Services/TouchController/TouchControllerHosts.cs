using System;
using PadForge.Common.TouchController;
using PadForge.Engine;

namespace PadForge.Services.TouchController
{
    /// <summary>Why the Touch Controller shows no pad (#599), for the page's
    /// status card. <see cref="None"/> while a pad shows.</summary>
    public enum TouchControllerAbsence
    {
        None,
        /// <summary>The switch is off.</summary>
        Off,
        /// <summary>No pad is chosen.</summary>
        NoPadChosen,
        /// <summary>The chosen pad is not in the store any more.</summary>
        PadMissing,
        /// <summary>The input engine is stopped.</summary>
        EngineStopped,
        /// <summary>A game in exclusive full screen covers the pad, as the
        /// overlay host reports it. The windows stay up and show again when
        /// the game leaves exclusive full screen.</summary>
        ExclusiveFullScreen,
    }

    /// <summary>A display as the Touch Controller places a pad on it: its
    /// Windows name (empty for the primary) and its bounds in virtual
    /// screen pixels.</summary>
    public sealed record TouchControllerDisplay(string Name, int Left, int Top, int Width, int Height);

    /// <summary>The settings the windows follow, as one snapshot taken on
    /// the interface's thread whenever one changes. Immutable, so any thread
    /// may read it.</summary>
    public sealed record TouchControllerLook(
        double Opacity,
        int FadeIdleSeconds,
        bool FadeWhileOtherPlays,
        double Size,
        TouchControllerLabels Labels,
        TouchControllerNewStick NewSticks,
        int NewDpadWays,
        bool SlideBetweenButtons,
        bool PressSound,
        bool PressRumble,
        string Display,
        bool HideFromRecordings);

    /// <summary>What the Touch Controller shows or shows no more, and why
    /// (#599). Immutable. The page's status card reads it.</summary>
    public sealed record TouchControllerStatus(
        bool On,
        string PadId,
        string PadName,
        TouchControllerAbsence Absence,
        bool HiddenToGrip,
        bool Arranging,
        TouchControllerDisplay Display)
    {
        /// <summary>Whether a pad is up on the screen: on, chosen, found, the
        /// engine running, and not hidden to the grip or behind Arrange. A
        /// game in exclusive full screen covers a pad that is up.</summary>
        public bool Showing => Absence is TouchControllerAbsence.None or TouchControllerAbsence.ExclusiveFullScreen
                               && !HiddenToGrip && !Arranging;
    }

    /// <summary>
    /// Everything the overlay host needs to put a pad up (#599): the pad,
    /// placed on the display in the display's own pixels (PadScene, with its
    /// labels and face), the look, the device whose state the touch thread
    /// writes, and the probe for Fade While Another Device Plays. Made on the
    /// interface's thread. The host owns the scene from the call on: it
    /// writes its looks on its own thread, and the service makes a new one
    /// for each call and never touches a scene it handed over.
    /// </summary>
    public sealed class TouchControllerShow
    {
        public TouchControllerShow(TouchControllerPad pad, PadScene scene, TouchControllerLook look, TouchControllerDisplay display,
            TouchControllerDevice device, Func<bool> anotherDevicePlays, bool hiddenToGrip, int version)
        {
            Version = version;
            Pad = pad;
            Scene = scene;
            Look = look;
            Display = display;
            Device = device;
            AnotherDevicePlays = anotherDevicePlays;
            HiddenToGrip = hiddenToGrip;
        }

        /// <summary>The pad that shows, a copy: the host does not save it.</summary>
        public TouchControllerPad Pad { get; }

        /// <summary>The pad placed on <see cref="Display"/>: rectangles in the
        /// display's pixels from its top-left, clusters, hit shapes, labels.
        /// A window's place on the screen is its cluster window's place plus
        /// the display's left and top.</summary>
        public PadScene Scene { get; }

        public TouchControllerLook Look { get; }
        public TouchControllerDisplay Display { get; }

        /// <summary>The device the touches go to, through its state API.</summary>
        public TouchControllerDevice Device { get; }

        /// <summary>Whether a device on the Touch Controller's virtual
        /// controller sends input now. Cheap, for the host's own thread at
        /// its own pace while Fade While Another Device Plays is on, one
        /// caller thread at a time.</summary>
        public Func<bool> AnotherDevicePlays { get; }

        /// <summary>Whether the pad is hidden to the grip: the grip shows,
        /// dimmed, and no control does.</summary>
        public bool HiddenToGrip { get; }

        /// <summary>The number of the Show these windows were put up by,
        /// carried by every Update of them. A hold and a cover report send it
        /// back, and the service drops one from windows a later Show
        /// replaced.</summary>
        public int Version { get; }
    }

    /// <summary>
    /// What the overlay host and its grip ask of the Touch Controller's
    /// service (#599). Any thread: the service carries each out on the
    /// interface's thread, and one sent from inside a host call after that
    /// call has returned.
    /// </summary>
    public interface ITouchControllerCommands
    {
        /// <summary>The grip's Hide: the pad hides, the grip stays dimmed.</summary>
        void HideToGrip();

        /// <summary>A tap on the dimmed grip: the pad shows again.</summary>
        void ShowFromGrip();

        /// <summary>The grip's Arrange: the pad is arranged on its display.</summary>
        void Arrange();

        /// <summary>The grip's Switch Pad: the next pad (1) or the previous
        /// (-1) in the pads' order.</summary>
        void SwitchPad(int step);

        /// <summary>The grip held: the pad hides while it is held.
        /// <paramref name="version"/> is the Version of the show the grip's
        /// windows are up for. A Show and a TakeDown end the hold, as they
        /// let every control go, and a hold from windows no longer up is
        /// dropped.</summary>
        void HoldHidden(int version, bool held);

        /// <summary>A game in exclusive full screen started or stopped
        /// covering the pad, from the windows of <paramref name="version"/>.
        /// A Show and a TakeDown end the report, and one from windows no
        /// longer up is dropped: after each Show the host reports a game that
        /// covers the pad again.</summary>
        void ReportExclusiveFullScreen(int version, bool covered);

        /// <summary>A display was plugged in, removed, rotated or rescaled,
        /// as a host window hears it (WM_DISPLAYCHANGE, WM_DPICHANGED). When
        /// the pad's display has moved or changed size, every control is let
        /// go and the pad is placed again with a Show. Otherwise nothing
        /// changes.</summary>
        void ReportDisplayChanged();
    }

    /// <summary>
    /// The overlay host's windows, as the Touch Controller's service drives
    /// them (#599). Every call comes on the interface's thread. Before a
    /// Show, before an Update that hides the pad and before a TakeDown, the
    /// service has let every control go on the device. The host drops its
    /// own touches with each of those, a finger still down needing a new
    /// press, and once its thread that writes the device has stopped
    /// writing for the old touches it calls the device's ReleaseAll there,
    /// so a write that raced the service's release is let go too. An Update
    /// that only changes the look keeps the touches.
    /// </summary>
    public interface ITouchControllerOverlayHost
    {
        /// <summary>Gives the host what its grip asks through. Called once,
        /// before anything shows.</summary>
        void Attach(ITouchControllerCommands commands);

        /// <summary>Puts the pad up on its display, or the grip alone,
        /// dimmed, when <see cref="TouchControllerShow.HiddenToGrip"/>, in
        /// place of whatever showed.</summary>
        void Show(TouchControllerShow show);

        /// <summary>The look, the labels, the display's place or the hidden
        /// state changed while the same pad is up: the windows take the new
        /// scene, placed again.</summary>
        void Update(TouchControllerShow show);

        /// <summary>Every window down, every control let go: off, no pad,
        /// the engine stopped, Arrange taking the screen, or PadForge
        /// closing.</summary>
        void TakeDown();
    }

    /// <summary>What Arrange is given (#599): the pad (a copy, or a new one
    /// from a starter, with no id yet), the display to arrange it on and the
    /// look.</summary>
    public sealed record TouchControllerArrangeRequest(TouchControllerPad Pad, TouchControllerDisplay Display, TouchControllerLook Look);

    /// <summary>
    /// The Arrange host's surface, as the Touch Controller's service drives
    /// it (#599). Calls come on the interface's thread.
    /// </summary>
    public interface ITouchControllerArrangeHost
    {
        /// <summary>Arranges a pad on its display. The host saves the pad
        /// through the store on Done and calls <paramref name="done"/> with
        /// the pad as the store kept it (TouchControllerPads.Find of its id), or with
        /// null on Cancel, on the interface's thread, once.</summary>
        void Arrange(TouchControllerArrangeRequest request, Action<TouchControllerPad> done);

        /// <summary>Ends an Arrange in progress as a Cancel: PadForge
        /// closing or the engine stopping. Calls its done with null.</summary>
        void Cancel();

        /// <summary>Whether an Arrange is in progress.</summary>
        bool IsArranging { get; }
    }

    /// <summary>The overlay host PadForge runs without windows: it shows
    /// nothing and lets go of the device on every call, so the service, the
    /// device and the macros run and are tested without windows.</summary>
    public sealed class NullTouchControllerOverlayHost : ITouchControllerOverlayHost
    {
        /// <summary>The last scene handed over, for tests.</summary>
        public TouchControllerShow Last { get; private set; }

        /// <summary>Whether a pad or the grip is up as far as this host
        /// knows.</summary>
        public bool Up { get; private set; }

        public ITouchControllerCommands Commands { get; private set; }

        public void Attach(ITouchControllerCommands commands) => Commands = commands;

        public void Show(TouchControllerShow show)
        {
            show?.Device?.ReleaseAll();
            Last = show;
            Up = show != null;
        }

        public void Update(TouchControllerShow show)
        {
            if (show?.HiddenToGrip == true) show.Device?.ReleaseAll();
            Last = show;
            Up = show != null;
        }

        public void TakeDown()
        {
            Last?.Device?.ReleaseAll();
            Up = false;
        }
    }

    /// <summary>The Arrange host PadForge runs without windows: every
    /// Arrange ends at once as a Cancel.</summary>
    public sealed class NullTouchControllerArrangeHost : ITouchControllerArrangeHost
    {
        public void Arrange(TouchControllerArrangeRequest request, Action<TouchControllerPad> done) => done?.Invoke(null);

        public void Cancel() { }

        public bool IsArranging => false;
    }
}
