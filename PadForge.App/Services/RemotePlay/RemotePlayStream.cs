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

        /// <summary>Nothing more goes there.</summary>
        void End();
    }

    /// <summary>
    /// One connection of a device: the sender on it, and the viewer at the
    /// display the device picked. A device that comes back gets another one.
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
        private readonly int _fps;
        private int _width, _height;
        private StreamViewer _viewer;
        private RemotePlayView _view;
        private string _display;
        private bool _connected, _resting, _ended;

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
        internal RemotePlayStream(RemotePlayHost host, IRtpPath path, Action hangUp, MediaPlan plan, string profile, int width, int height, int fps)
        {
            (_host, _hangUp, _profile, _width, _height, _fps) = (host, hangUp, profile, width, height, fps);
            _sender = new MediaSender(path, plan, new RateControl(FirstRate, FirstRate));
        }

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
            }
        }

        public void See(RemotePlayView view)
        {
            lock (_gate)
            {
                _view = view;
                Look();
            }
        }

        public void Rest(bool on)
        {
            lock (_gate)
            {
                _resting = on;
                if (_viewer != null) _viewer.Resting = on;
            }
        }

        /// <summary>The device's room for the picture is another one
        /// now.</summary>
        internal void Fit(int width, int height)
        {
            lock (_gate)
            {
                (_width, _height) = (width, height);
                if (_view != null) Look();
            }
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
            _viewer = new StreamViewer(_sender, _profile, wish) { Resting = _resting };
            _viewer.Failed = why => Failed?.Invoke(why);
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
                _viewer?.End();
                _sender.Dispose();
            }
            _hangUp();
        }
    }
}
