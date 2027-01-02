using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.WebSockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jint;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The Indicator LEDs card on a phone that draws a DualSense. Its
    /// player pattern, its brightness and its mute light reach the page, as they
    /// reach a DualSense. Each test goes the whole way: the card's settings, the
    /// controller's lighting, the server, the socket, and the page's own
    /// script.</summary>
    [Collection("AudioProfileLifecycle")]
    public sealed class PhoneIndicatorLedsTests : IDisposable
    {
        private static readonly BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance;
        private static readonly TimeSpan Soon = TimeSpan.FromSeconds(20);
        private const int Slot = 15;

        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly bool[] _created = SettingsManager.SlotCreated;
        private readonly bool[] _enabled = SettingsManager.SlotEnabled;
        private readonly List<int> _order = SettingsManager.XboxSlotOrder;
        private readonly Func<int, IReadOnlyDictionary<Guid, DeviceSlotConfig>> _configs = UserEffectsDispatcher.SlotPerDeviceConfigsProvider;

        private readonly CancellationTokenSource _stop = new(Soon);
        private readonly DeviceSlotConfig _card = new() { LightbarMode = LightbarMode.Static, LightbarRed = 16, LightbarGreen = 20, LightbarBlue = 24 };
        private readonly ClientWebSocket _phone = new();
        private readonly Jint.Engine _page = new(options => options.TimeoutInterval(TimeSpan.FromSeconds(5)));
        private readonly WebControllerServer _server;
        private readonly WebControllerDevice _device;
        private readonly UserEffectsDispatcher _lights;
        private byte _mark = 100;

        public PhoneIndicatorLedsTests()
        {
            var connected = new TaskCompletionSource<WebControllerDevice>(TaskCreationOptions.RunContinuationsAsynchronously);
            var rng = new Random();
            for (int attempt = 0; ; attempt++)
            {
                int port = 20000 + rng.Next(20000);
                _server = new WebControllerServer(_ => new Lease(), () => new LoopbackListener());
                _server.DeviceConnected += d => connected.TrySetResult(d);
                if (_server.Start(port, null, ServedPages.Controls))
                {
                    _phone.Options.SetRequestHeader("Origin", "https://127.0.0.1:" + port);
                    _phone.ConnectAsync(new Uri("ws://127.0.0.1:" + port + "/ws?layout=dualsense&id=phone"), _stop.Token).GetAwaiter().GetResult();
                    break;
                }
                _server.Dispose();
                Assert.True(attempt < 10, "no free loopback port");
            }
            _device = connected.Task.WaitAsync(Soon).GetAwaiter().GetResult();

            // The phone is on the second controller.
            SettingsManager.UserDevices = new();
            SettingsManager.UserSettings = new();
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
            SettingsManager.XboxSlotOrder = new List<int> { 0, Slot };
            foreach (int slot in SettingsManager.XboxSlotOrder) SettingsManager.SlotCreated[slot] = SettingsManager.SlotEnabled[slot] = true;
            SettingsManager.UserDevices.Items.Add(new UserDevice { InstanceGuid = _device.InstanceGuid, IsOnline = true, IsEnabled = true, Device = _device });
            SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = _device.InstanceGuid, MapTo = Slot });
            UserEffectsDispatcher.SlotPerDeviceConfigsProvider = _ => new Dictionary<Guid, DeviceSlotConfig> { [_device.InstanceGuid] = _card };
            _lights = new UserEffectsDispatcher(Slot, _card, startTimer: false);

            _page.Execute(Browser);
            string script = File.ReadAllText(AuditDelta20260823Tests.FindRepoFile(Path.Combine("PadForge.App", "WebAssets", "js", "controller_client.js")));
            string Part(string from, string to)
            {
                int start = script.IndexOf(from, StringComparison.Ordinal);
                int end = script.IndexOf(to, start + 1, StringComparison.Ordinal);
                Assert.True(start >= 0 && end > start, from);
                return script.Substring(start, end - start);
            }
            _page.Execute(Part("    function connect() {", "    function scheduleReconnect()"));
            _page.Execute(Part("    // Lighting lives ON THE CONTROLLER", "    function fetchLayoutAndBuild()"));
            _page.Execute("buildLighting(layout, container); connect();");
        }

        public void Dispose()
        {
            _lights?.Dispose();
            _phone.Abort();
            _phone.Dispose();
            _server.Dispose();
            _page.Dispose();
            _stop.Dispose();
            UserEffectsDispatcher.SlotPerDeviceConfigsProvider = _configs;
            SettingsManager.UserDevices = _devices;
            SettingsManager.UserSettings = _settings;
            SettingsManager.SlotCreated = _created;
            SettingsManager.SlotEnabled = _enabled;
            SettingsManager.XboxSlotOrder = _order;
        }

        // What the page's script needs of a browser, and a DualSense's layout.
        private const string Browser = """
            var ws = null, clientId = 'phone', layoutType = 'dualsense', vibrate = null, navigator = {}, resyncFns = [], sockets = [];
            var console = {log: () => {}, error: () => {}}, location = {host: 'padforge.test', protocol: 'https:'};
            var localStorage = {getItem: () => null};
            function Style() {}
            Object.defineProperty(Style.prototype, 'cssText', {set: function (text) {
                text.split(';').forEach(part => {
                    var at = part.indexOf(':');
                    if (at > 0) this[part.slice(0, at).trim().replace(/-([a-z])/g, (_, c) => c.toUpperCase())] = part.slice(at + 1).trim();
                });
            }});
            var document = {createElement: () => ({style: new Style(), className: ''}), getElementById: () => ({style: {}})};
            var container = {children: [], appendChild: function (e) { this.children.push(e); }};
            var layout = {baseWidth: 1000, baseHeight: 1000, lightbar: [{image: 'bar.png', x: 0, y: 0, w: 10, h: 10}],
                indicatorLeds: {cx: 500, y: 500, w: 10, h: 10, gap: 16}, overlays: [{target: 'ButtonMute', type: 'button', x: 250, y: 750, w: 125, h: 25}]};
            function setStatus() {}
            function send() {}
            function scheduleReconnect() {}
            function WebSocket(url) { this.readyState = 1; sockets.push(this); }
            WebSocket.CONNECTING = 0; WebSocket.OPEN = 1;
            function lit(e) { return e.style.background !== '#2a2a2a'; }
            function pips() { return container.children.filter(e => e.style.top === '50%'); }
            function overMuteButton() { return container.children.filter(e => e.style.left === '25%' && e.style.top === '75%')[0]; }
            """;

        /// <summary>Hands the page every message up to a light that is set
        /// last.</summary>
        private async Task Settle()
        {
            _device.SetLed(++_mark, 0, 0);
            var buffer = new byte[8192];
            while (true)
            {
                var got = await _phone.ReceiveAsync(buffer, _stop.Token);
                Assert.True(got.EndOfMessage);
                string text = Encoding.UTF8.GetString(buffer, 0, got.Count);
                _page.SetValue("text", text).Execute("sockets[0].onmessage({data: text});");
                if (text.Contains("\"led\"") && text.Contains("\"r\":" + _mark + ",")) return;
            }
        }

        /// <summary>One pass of the controller's lighting, as the page shows
        /// it.</summary>
        private async Task Pass()
        {
            _lights.ApplyOnce();
            await Settle();
        }

        private string Row => _page.Evaluate("pips().map(e => lit(e) ? '1' : '0').join('')").AsString();
        private double Brightness => _page.Evaluate("Math.max(...pips().filter(lit).map(e => e.style.opacity === undefined ? 1 : Number(e.style.opacity)))").AsNumber();
        private string MuteLight => _page.Evaluate("overMuteButton() ? overMuteButton().className : 'none'").AsString();

        [Fact]
        public async Task ThePlayerPatternThatIsPicked_IsWhatThePhoneShows()
        {
            var shown = new List<string>();
            foreach (var mode in Enum.GetValues<PlayerLedMode>())
            {
                _card.PlayerLedMode = mode;
                await Pass();
                shown.Add(mode + " " + Row);
            }
            // A phone reports no charge, which reads as full, as it does for
            // the Battery color.
            Assert.Equal(new[]
            {
                "Off 00000", "Player1 00100", "Player2 01010", "Player3 10101", "Player4 11011", "All 11111", "PlayerNumber 01010", "Battery 11111",
            }, shown);
        }

        [Fact]
        public async Task TheBrightness_DimsTheRow()
        {
            var shown = new List<double>();
            foreach (var level in new[] { PlayerLedBrightness.High, PlayerLedBrightness.Medium, PlayerLedBrightness.Low })
            {
                _card.PlayerLedBrightness = level;
                await Pass();
                shown.Add(Brightness);
            }
            Assert.Equal(1, shown[0]);
            Assert.True(shown[1] < shown[0] && shown[2] < shown[1] && shown[2] > 0, string.Join(", ", shown));
        }

        [Fact]
        public async Task TheMuteLight_IsTheMuteButtonLit()
        {
            var shown = new List<string>();
            foreach (var mode in new[] { MicLedMode.Off, MicLedMode.Solid, MicLedMode.Pulse, MicLedMode.Off })
            {
                _card.MicLedMode = mode;
                await Pass();
                shown.Add(MuteLight);
            }
            Assert.Equal(new[] { "mic-light", "mic-light on", "mic-light pulse", "mic-light" }, shown);
            string sheet = File.ReadAllText(AuditDelta20260823Tests.FindRepoFile(Path.Combine("PadForge.App", "WebAssets", "css", "controller.css")));
            Assert.Contains("#controller-container .mic-light.on {", sheet);
            Assert.Contains("#controller-container .mic-light.pulse {", sheet);
        }

        /// <summary>The row has the lightbar's color, at full strength
        /// whatever the bar's own level, and it keeps it while the bar is
        /// dark, whose black it took before.</summary>
        [Fact]
        public async Task WithTheLightbarOff_TheRowIsStillLit()
        {
            _card.PlayerLedMode = PlayerLedMode.All;
            await Pass();
            string Colors(int r, int g, int b)
            {
                _page.Execute("sockets[0].onmessage({data: JSON.stringify({type: 'led', r: " + r + ", g: " + g + ", b: " + b + "})});");
                return _page.Evaluate("Array.from(new Set(pips().map(e => e.style.background))).join(' ')").AsString();
            }
            Assert.Equal("rgb(85,170,255)", Colors(20, 40, 60));
            Assert.Equal("rgb(85,170,255)", Colors(0, 0, 0));
            Assert.Equal("11111", Row);
        }

        /// <summary>The identity pass gives a phone its stored settings while
        /// its controller has no lighting of its own running. A phone that no
        /// controller holds shows nothing.</summary>
        [Fact]
        public async Task WithoutTheControllersLighting_TheStoredSettingsShow_AndALoosePhoneIsDark()
        {
            _lights.Dispose();
            var vm = new MainViewModel();
            var pad = vm.Pads[Slot];
            pad.MappedDevices.Add(new PadViewModel.MappedDeviceInfo { InstanceGuid = _device.InstanceGuid, Name = "Phone", IsOnline = true });
            var stored = pad.GetOrCreateDeviceConfig(_device.InstanceGuid);
            stored.PlayerLedMode = PlayerLedMode.Player4;
            stored.MicLedMode = MicLedMode.Solid;
            var service = (InputService)RuntimeHelpers.GetUninitializedObject(typeof(InputService));
            typeof(InputService).GetField("_mainVm", Private)!.SetValue(service, vm);
            service.ApplyGuideLeds();
            await Settle();
            Assert.Equal(("11011", "mic-light on"), (Row, MuteLight));

            InputService.LetGoOfUnheldRelayedDevices(SettingsManager.UserDevices, new HashSet<Guid>());
            await Settle();
            Assert.Equal(("00000", "mic-light"), (Row, MuteLight));
        }

        /// <summary>A phone that comes back is told again.</summary>
        [Fact]
        public async Task APhoneThatComesBack_IsToldAgain()
        {
            _card.PlayerLedMode = PlayerLedMode.Player3;
            _card.MicLedMode = MicLedMode.Pulse;
            await Pass();
            _page.Execute("container.children = []; buildLighting(layout, container);");
            _device.ResendIdentity();
            await Settle();
            Assert.Equal(("10101", "mic-light pulse"), (Row, MuteLight));
        }

        private sealed class Lease : IDisposable
        {
            public void Dispose() { }
        }

        /// <summary>The production listener's behavior on 127.0.0.1 in place of
        /// the strong wildcard, https as http.</summary>
        private sealed class LoopbackListener : IWebControllerListener
        {
            private readonly HttpListener _listener = new();
            private static string Loopback(string prefix) => prefix.Replace("https://+:", "http://127.0.0.1:").Replace("http://+:", "http://127.0.0.1:");
            public bool IsListening => _listener.IsListening;
            public void Start(string prefix) { _listener.Prefixes.Add(Loopback(prefix)); _listener.Start(); }
            public void AddPrefix(string prefix) => _listener.Prefixes.Add(Loopback(prefix));
            public HttpListenerContext GetContext() => _listener.GetContext();
            public void Stop() => _listener.Stop();
            public void Close() => _listener.Close();
        }
    }
}
