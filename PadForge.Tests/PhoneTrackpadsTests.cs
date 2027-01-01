using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Models2D;
using PadForge.Services;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>A phone that draws a Steam Deck or the 2026 Steam Controller
    /// has two touchpads, as the real controllers do: the left trackpad is the
    /// first and the right one the second, each with its own click. What the
    /// page's own script sends goes to the device the server makes for the
    /// page.</summary>
    public class PhoneTrackpadsTests
    {
        /// <summary>Two thumbs on the two trackpads do not disturb each other.
        /// Both were the first finger of one touchpad.</summary>
        [Theory]
        [InlineData("steamdeck")]
        [InlineData("steamcontroller2")]
        public async Task EachTrackpadHasItsOwnFingers(string layout)
        {
            using var phone = await Phone.Open(layout);
            Assert.Equal(2, phone.Touchpads);
            phone.Touch("LeftTouchpad", "touchstart", 1, 0.25, 0.5);
            phone.Touch("RightTouchpad", "touchstart", 2, 0.75, 0.25);
            Assert.Equal("left 1 at 0.25, 0.5; right 1 at 0.75, 0.25", phone.Holds());
            phone.Touch("RightTouchpad", "touchmove", 2, 0.5, 0.75);
            Assert.Equal("left 1 at 0.25, 0.5; right 1 at 0.5, 0.75", phone.Holds());
            phone.Touch("RightTouchpad", "touchstart", 3, 0.1, 0.9);
            phone.Touch("LeftTouchpad", "touchend", 1, 0, 0);
            Assert.Equal("right 1 at 0.5, 0.75; right 2 at 0.1, 0.9", phone.Holds());
        }

        /// <summary>The left pill presses the left trackpad and the right pill
        /// the right one. Both pressed the left.</summary>
        [Theory]
        [InlineData("steamdeck")]
        [InlineData("steamcontroller2")]
        public async Task EachPillPressesItsOwnTrackpad(string layout)
        {
            using var phone = await Phone.Open(layout);
            phone.Touch("RightTouchpadClick", "touchstart", 1, 0.5, 0.5);
            Assert.Equal("Button 17; Touchpad 1 Click", phone.Holds());
            phone.Touch("LeftTouchpadClick", "touchstart", 2, 0.5, 0.5);
            phone.Touch("RightTouchpadClick", "touchend", 1, 0, 0);
            Assert.Equal("Button 16; Touchpad 0 Click", phone.Holds());
            phone.Touch("LeftTouchpadClick", "touchend", 2, 0, 0);
            Assert.Equal("", phone.Holds());
        }

        /// <summary>A page that is hidden lets go of both trackpads, and so
        /// does a session that ends.</summary>
        [Theory]
        [InlineData("steamdeck")]
        [InlineData("steamcontroller2")]
        public async Task LettingGoLiftsBothTrackpads(string layout)
        {
            using var phone = await Phone.Open(layout);
            foreach (Action letGo in new Action[] { phone.Hide, phone.Device.NeutralizeAll })
            {
                int touch = 0;
                foreach (string control in new[] { "LeftTouchpad", "RightTouchpad" })
                    for (int finger = 0; finger < 2; finger++) phone.Touch(control, "touchstart", ++touch, 0.5, 0.5);
                foreach (string control in new[] { "LeftTouchpadClick", "RightTouchpadClick" })
                    phone.Touch(control, "touchstart", ++touch, 0.5, 0.5);
                Assert.Equal(8, phone.Holds().Split("; ").Length);
                letGo();
                Assert.Equal("", phone.Holds());
                phone.Hide();
            }
        }

        /// <summary>A browser can hold the page from before the trackpads were
        /// two. Its messages name no touchpad, and they are the left
        /// trackpad's. A number the phone has no touchpad for is
        /// nobody's.</summary>
        [Fact]
        public async Task ATouchWithoutATouchpad_IsTheLeftOnes()
        {
            using var phone = await Phone.Open("steamdeck");
            phone.Say("""{"type":"touchpad","finger":0,"x":0.5,"y":0.25,"down":true}""");
            foreach (int none in new[] { 2, -1 })
                phone.Say($$"""{"type":"touchpad","pad":{{none}},"finger":1,"x":0.5,"y":0.5,"down":true}""");
            Assert.Equal("left 1 at 0.5, 0.25", phone.Holds());
        }

        /// <summary>A layout with one touchpad stays a device with one.</summary>
        [Theory]
        [InlineData("ds4")]
        [InlineData("dualsense")]
        [InlineData("dualsenseedge")]
        public async Task OneTouchpadStaysOne(string layout)
        {
            using var phone = await Phone.Open(layout);
            Assert.Equal(1, phone.Touchpads);
            phone.Touch("Touchpad", "touchstart", 1, 0.25, 0.5);
            phone.Touch("Touchpad", "touchstart", 2, 0.75, 0.5);
            phone.Touch("TouchpadClick", "touchstart", 3, 0.5, 0.5);
            Assert.Equal("left 1 at 0.25, 0.5; left 2 at 0.75, 0.5; Button 16; Touchpad 0 Click", phone.Holds());
            Assert.Single(phone.Device.GetCurrentState().Touchpads);
        }

        /// <summary>The surfaces of the 2015 Steam Controller are its D-pad and
        /// its right stick, and no touchpad.</summary>
        [Fact]
        public async Task TheSteamController2015HasNoTouchpad()
        {
            using var phone = await Phone.Open("steamcontroller");
            Assert.Equal(0, phone.Touchpads);
            Assert.Equal("""["pov","stick","none","none"]""",
                phone.Page.Json("['LeftTouchpad', 'RightTouchpad', 'LeftTouchpadClick', 'RightTouchpadClick'].map(function (t) { return entry(t).inputKind; })"));
        }

        /// <summary>A phone connected to the server, and the touch surfaces and
        /// click pills of its page on stand-in elements.</summary>
        private sealed class Phone : IDisposable
        {
            private readonly WebControllerPlainHttpTests.LoopbackRun _run = WebControllerPlainHttpTests.LoopbackRun.Start(localOnly: true);
            private readonly ClientWebSocket _socket = new();
            private OverlayElement[] _controls;
            public PageScript Page { get; private set; }
            public WebControllerDevice Device { get; private set; }

            public static async Task<Phone> Open(string layout)
            {
                var phone = new Phone();
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                using var http = new HttpClient();
                string host = $"127.0.0.1:{phone._run.MainPort}";
                phone.Page = SteamController2PictureTests.Page(await http.GetStringAsync($"http://{host}/api/layout?type={layout}", limit.Token))
                    .Run("""
                        // The element made last, laid out by its style.
                        function laid() {
                            var node = made(), all = touchLayer.at;
                            node.at = { left: all.left + share('left') * all.width, top: all.top + share('top') * all.height, width: share('width') * all.width, height: share('height') * all.height };
                            return node;
                        }
                        """);
                phone._controls = (layout switch
                {
                    "ds4" => DS4Layout.Overlays,
                    "dualsense" => DualSenseLayout.Overlays,
                    "dualsenseedge" => DualSenseEdgeLayout.Overlays,
                    "steamdeck" => SteamDeckLayout.Overlays,
                    "steamcontroller2" => SteamController2Layout.Overlays,
                    _ => Array.Empty<OverlayElement>(),
                }).Where(o => o.TargetName.Contains("Touchpad")).ToArray();
                foreach (var control in phone._controls)
                    phone.Page.Run((control.ElementType == OverlayElementType.Touchpad ? "setupTouchpadZone" : "setupTouchpadClickPill")
                        + $"(entry('{control.TargetName}'), layout); var {control.TargetName} = laid();");

                var connected = new TaskCompletionSource<WebControllerDevice>(TaskCreationOptions.RunContinuationsAsynchronously);
                phone._run.Server.DeviceConnected += d => connected.TrySetResult(d);
                phone._socket.Options.SetRequestHeader("Origin", "http://" + host);
                await phone._socket.ConnectAsync(new Uri($"ws://{host}/ws?id=phone&layout={layout}"
                    + (phone._controls.Length > 0 ? "&touchpad=1" : "")), limit.Token);
                phone.Device = await connected.Task.WaitAsync(limit.Token);
                return phone;
            }

            /// <summary>How many touchpads the device list shows.</summary>
            public int Touchpads => ((ISdlInputDevice)Device).NumTouchpads;

            /// <summary>A finger on the control's point for a reading, and what
            /// the page sends for it.</summary>
            public void Touch(string control, string what, int finger, double u, double v)
            {
                var (x, y) = (0.0, 0.0);
                if (control.EndsWith("Click"))
                    (x, y) = (Page.Number($"{control}.at.left + {control}.at.width / 2"), Page.Number($"{control}.at.top + {control}.at.height / 2"));
                else
                {
                    var at = ControllerModel2DView.FingerPoint(_controls.Single(o => o.TargetName == control), null, u, v);
                    (x, y) = (40 + at.X / 2, 20 + at.Y / 2);
                }
                Page.Run(FormattableString.Invariant($"touch({control}, '{what}', [[{finger}, {x}, {y}]]);"));
                SayNews();
            }

            /// <summary>The page is hidden.</summary>
            public void Hide()
            {
                Page.Run("releaseFns.forEach(function (let_go) { let_go(); });");
                SayNews();
            }

            private void SayNews()
            {
                using var news = JsonDocument.Parse(Page.Json("news()"));
                foreach (var one in news.RootElement.EnumerateArray()) Say(one.GetRawText());
            }

            /// <summary>A message of the page, as the socket hands it on.</summary>
            public void Say(string message)
            {
                var bytes = Encoding.UTF8.GetBytes(message);
                WebControllerServer.ProcessMessage(Device, bytes, bytes.Length);
            }

            /// <summary>The fingers that are down on each touchpad and the
            /// clicks that are pressed.</summary>
            public string Holds()
            {
                var state = Device.GetCurrentState();
                var held = new List<string>();
                for (int pad = 0; pad < (state.Touchpads?.Length ?? 0); pad++)
                    for (int f = 0; f < state.Touchpads[pad].MaxFingers; f++)
                        if (state.Touchpads[pad].FingerDown[f])
                            held.Add(FormattableString.Invariant($"{(pad == 0 ? "left" : "right")} {f + 1} at {state.Touchpads[pad].FingerX[f]:0.###}, {state.Touchpads[pad].FingerY[f]:0.###}"));
                foreach (int button in new[] { 16, 17 })
                    if (state.Buttons[button]) held.Add("Button " + button);
                foreach (string click in new[] { "Touchpad 0 Click", "Touchpad 1 Click" })
                    if (SourceCoercion.ReadTouchpadBool(state, click)) held.Add(click);
                return string.Join("; ", held);
            }

            public void Dispose()
            {
                _socket.Dispose();
                _run.Dispose();
            }
        }
    }
}
