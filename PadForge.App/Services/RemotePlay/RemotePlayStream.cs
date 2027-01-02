using PadForge.Common.Input;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Services.RemotePlay.Picture;

namespace PadForge.Services.RemotePlay
{
    /// <summary>What goes to a device, as its session holds it. Each call comes
    /// with the lock of <see cref="RemotePlaySessions"/> held, so none of them
    /// waits.</summary>
    internal interface IRemotePlayStream
    {
        /// <summary>What the device picked. The first call starts it.</summary>
        void See(RemotePlayView view);

        /// <summary>Whether nobody looks at the device's page now.</summary>
        void Rest(bool on);

        /// <summary>The device has other room for the picture now, decodes
        /// something else, or cannot keep up with what it gets.</summary>
        /// <param name="room">Its rate is 0 when the one before stays.</param>
        void Fit(LinkStreamWish room);

        /// <summary>What the device does on this PC.</summary>
        RemotePlayInput Input { get; }

        /// <summary>Nothing more goes there.</summary>
        void End();
    }

    /// <summary>
    /// One connection of a device: the sender on it, the viewer at the display
    /// the device picked, its share of the PC's sound, and what it does there.
    /// A device that comes back gets another one.
    /// </summary>
    internal sealed class RemotePlayStream : IRemotePlayStream
    {
        private readonly object _gate = new();
        private readonly RemotePlayHost _host;
        private readonly MediaSender _sender;
        private readonly Action _hangUp;
        private readonly string _profile;
        private readonly bool _hears, _hevc, _linked;
        private LinkStreamWish _room;
        private StreamViewer _viewer;
        private RemotePlayView _view;
        private string _display;
        private bool _connected, _resting, _listens, _ended;

        /// <summary>There is no picture for it, and why. Called with no lock
        /// held.</summary>
        internal Action<RemotePlayEnd> Failed;

        /// <summary>Whether Windows keeps the desktop to itself. Called often,
        /// with no lock held.</summary>
        internal Action<bool> Held;

        /// <summary>The PC's displays may be others now. Called with the lock of the
        /// sessions when somebody is back at the device's page, and else with no lock
        /// held.</summary>
        internal Action DisplaysChanged;

        /// <param name="path">Carries the packets.</param>
        /// <param name="hangUp">Ends the connection.</param>
        /// <param name="profile">The first four digits of the H.264 profile the
        /// device takes.</param>
        /// <param name="room">For the picture, in the device's own pixels, with
        /// the most pictures a second it can show and what it decodes.</param>
        /// <param name="linked">Whether it goes to a linked PC's window, which
        /// plays the sound on that PC.</param>
        /// <param name="cause">The mark of its session on what the device does
        /// here, or null for one of its own.</param>
        internal RemotePlayStream(RemotePlayHost host, IRtpPath path, Action hangUp, MediaPlan plan, string profile, LinkStreamWish room, bool linked = false,
            OutputCause? cause = null)
        {
            (_host, _hangUp, _profile, _room, _linked) = (host, hangUp, profile, room, linked);
            _sender = new MediaSender(path, plan, new RateControl(RateControl.FirstRate, RateControl.FirstRate));
            (_hears, _hevc) = (plan.Audio >= 0, plan.Hevc >= 0);
            Input = new RemotePlayInput(host.Touches, host.Desktop, cause: cause);
        }

        public RemotePlayInput Input { get; }

        /// <summary>Takes one RTCP packet of the device's.</summary>
        internal void Hear(byte[] packet) => _sender.OnRtcp(packet);

        /// <summary>The connection is up.</summary>
        /// <param name="way">How long the way takes there and back, as far as it
        /// is known.</param>
        internal void Start(long way = 0)
        {
            lock (_gate)
            {
                if (_ended || _connected) return;
                _connected = true;
                _sender.Start(way);
                _viewer?.Connected();
                Listen();
            }
        }

        public void See(RemotePlayView view)
        {
            lock (_gate)
            {
                _view = view;
                Look();
                Listen();
            }
        }

        public void Rest(bool on)
        {
            lock (_gate)
            {
                _resting = on;
                // The display's thread says nothing to a viewer that rests, so the pick may stand for another display by now. The viewer goes there
                // before it wakes up, or a picture of the former one could still go out.
                if (!on && _view != null) Look();
                if (_viewer != null) _viewer.Resting = on;
                Listen();
            }
            if (!on) DisplaysChanged?.Invoke();
        }

        public void Fit(LinkStreamWish room)
        {
            lock (_gate)
            {
                _room = room.Rate > 0 ? room : room with { Rate = _room.Rate };
                if (_view != null) Look();
                Listen();
            }
        }

        /// <summary>Takes the PC's sound while the device wants it and somebody
        /// is at its page, in as many channels as the device plays.</summary>
        private void Listen()
        {
            bool on = _hears && _connected && !_resting && !_ended && _view is { Sound: true };
            if (on || _listens) _sender.Hears(on, !_linked ? SoundKind.Thin : _room.SoundFrames >= 4 ? SoundKind.ThinJoined : SoundKind.ThinSingle, _room.Channels);
            if (on == _listens) return;
            _listens = on;
            _host.Listen(_sender, on, _linked);
        }

        /// <summary>Has a viewer at the display that the pick stands for
        /// now.</summary>
        private void Look()
        {
            if (_ended) return;
            // A PadForge up to 7.1.1 asks for as many pictures as its display shows, and was made for a sender that stops at 120. When it does not keep up
            // it has one step down, to 60.
            var room = _linked && _room.SoundFrames == 1 ? _room with { Rate = Math.Min(_room.Rate, QualityLimits.SureFps) } : _room;
            var wish = StreamWish.Of(_view, room, _hevc);
            string display = _host.DisplayOf(_view.Display);
            if (_viewer != null && display == _display)
            {
                _viewer.Wish = wish;
                return;
            }
            // The former one ends first, so that no picture of its comes after the new one's key frame.
            _viewer?.End();
            _display = display;
            Input.Show(display);
            var viewer = _viewer = new StreamViewer(_sender, _profile, wish) { Resting = _resting };
            _viewer.Failed = why =>
            {
                // The device may have picked another display meanwhile.
                lock (_gate) if (viewer != _viewer) return;
                Failed?.Invoke(why);
            };
            _viewer.Held = on => Held?.Invoke(on);
            _viewer.DisplaysChanged = () => { lock (_gate) Look(); DisplaysChanged?.Invoke(); };
            _sender.KeyFrameWanted = _viewer.WantWhole;
            if (_connected) _viewer.Connected();
            _host.Show(display, _viewer);
        }

        public void End()
        {
            lock (_gate)
            {
                if (_ended) return;
                _ended = true;
                Input.Dispose();
                Listen();
                _viewer?.End();
                _sender.Dispose();
            }
            _hangUp();
        }
    }
}
