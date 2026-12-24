using PadForge.Common.Input;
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

        /// <summary>The device has other room for the picture now, or cannot
        /// keep up with what it gets.</summary>
        /// <param name="fps">The most pictures a second it takes, or 0 when that
        /// stays.</param>
        void Fit(int width, int height, int fps);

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
        /// <summary>Bits a second at the start, until the network has shown
        /// what it carries.</summary>
        private const int FirstRate = 8_000_000;

        private readonly object _gate = new();
        private readonly RemotePlayHost _host;
        private readonly MediaSender _sender;
        private readonly Action _hangUp;
        private readonly string _profile;
        private readonly bool _hears, _linked;
        private int _width, _height, _fps;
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

        /// <param name="path">Carries the packets.</param>
        /// <param name="hangUp">Ends the connection.</param>
        /// <param name="profile">The first four digits of the H.264 profile the
        /// device takes.</param>
        /// <param name="width">The room for the picture in the device's own
        /// pixels.</param>
        /// <param name="fps">The most pictures a second the device can
        /// show.</param>
        /// <param name="linked">Whether it goes to a linked PC's window, which
        /// plays the sound on that PC.</param>
        /// <param name="cause">The mark of its session on what the device does
        /// here, or null for one of its own.</param>
        internal RemotePlayStream(RemotePlayHost host, IRtpPath path, Action hangUp, MediaPlan plan, string profile, int width, int height, int fps, bool linked = false,
            OutputCause? cause = null)
        {
            (_host, _hangUp, _profile, _width, _height, _fps, _linked) = (host, hangUp, profile, width, height, fps, linked);
            _sender = new MediaSender(path, plan, new RateControl(FirstRate, FirstRate));
            _hears = plan.Audio >= 0;
            Input = new RemotePlayInput(host.Touches, host.Desktop, cause: cause);
        }

        public RemotePlayInput Input { get; }

        /// <summary>Takes one RTCP packet of the device's.</summary>
        internal void Hear(byte[] packet) => _sender.OnRtcp(packet);

        /// <summary>The connection is up.</summary>
        internal void Start()
        {
            lock (_gate)
            {
                if (_ended || _connected) return;
                _connected = true;
                _sender.Start();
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
                if (_viewer != null) _viewer.Resting = on;
                Listen();
            }
        }

        public void Fit(int width, int height, int fps)
        {
            lock (_gate)
            {
                (_width, _height, _fps) = (width, height, fps > 0 ? fps : _fps);
                if (_view != null) Look();
            }
        }

        /// <summary>Takes the PC's sound while the device wants it and somebody
        /// is at its page.</summary>
        private void Listen()
        {
            bool on = _hears && _connected && !_resting && !_ended && _view is { Sound: true };
            if (on == _listens) return;
            _listens = on;
            _host.Listen(_sender, on, _linked);
        }

        /// <summary>Has a viewer at the display that the pick stands for
        /// now.</summary>
        private void Look()
        {
            if (_ended) return;
            var wish = StreamWish.Of(_view, _width, _height, _fps);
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
            _viewer.DisplaysChanged = () => { lock (_gate) Look(); };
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
