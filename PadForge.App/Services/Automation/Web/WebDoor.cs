using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using PadForge.Services.Plugins;

namespace PadForge.Services.Automation.Web
{
    /// <summary>Where the web helper stands, as the page says it.</summary>
    internal enum WebHelperState
    {
        Off,
        Starting,
        Running,
        /// <summary>It could not start, or it ended, four times or more in a
        /// row: PadForge starts it again every 30 seconds while a switch is
        /// on.</summary>
        Stopped,

        /// <summary>The switch is on and Automation is off: it starts once
        /// Automation is on.</summary>
        WaitsForAutomation,
    }

    /// <summary>A tunnel program's report, as the page says it.</summary>
    internal sealed record WebTunnelStatus(string Key, string State, string Address, string Words);

    /// <summary>The network door's listener as the helper reported it
    /// (#600 item 53): listening, taken, denied, failed, waiting or off,
    /// and its port.</summary>
    internal sealed record NetworkDoorState(string State, int Port);

    /// <summary>
    /// The app's side of Reach PadForge From the Web (#600 item 11). It
    /// starts the web helper (<c>PadForge.exe --web</c>) through the plugin
    /// launcher, as a child of PadForge with its rights, no engine and no
    /// window, and a one-time key in its variables. It takes the helper's pipe
    /// connection only from that process with that key, so a helper
    /// anything else starts is refused. It owns what the user decides: the
    /// switch, the armed window of Accept a New Web Assistant, the question
    /// card of each sign-in, the allowed web assistants and their hashed
    /// tokens in PadForge.xml, and Revoke. The helper owns none of it.
    ///
    /// <para>It owns Reach PadForge From This Network too (#600 item 53):
    /// its switch and port, the URL reservation and firewall rule it makes
    /// with PadForge's rights (<see cref="NetworkDoor"/>), and the keys the
    /// user makes, kept as hashes. The helper runs while either switch is
    /// on.</para>
    /// </summary>
    internal sealed class WebDoor : IDisposable
    {
        /// <summary>How long Accept a New Web Assistant stays armed.</summary>
        internal static readonly TimeSpan ArmedFor = TimeSpan.FromMinutes(5);

        /// <summary>The waits before the helper is started again after it
        /// ended by itself or Windows did not start it. Past the last, it is
        /// started again after the last wait for as long as a switch is on,
        /// and the page says PadForge keeps trying.</summary>
        internal static readonly TimeSpan[] Restarts = { TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30) };

        /// <summary>How long a helper runs past its hello before the failures
        /// before it no longer count, as a plugin's run that said hello and
        /// lasted a minute (PluginManager.SteadyRunMs).</summary>
        internal static readonly TimeSpan SteadyRun = TimeSpan.FromMilliseconds(PluginManager.SteadyRunMs);

        private static readonly ConditionalWeakTable<AutomationHost, WebDoor> Doors = new();

        /// <summary>The web door of a host, or null.</summary>
        internal static WebDoor Of(AutomationHost host) => host != null && Doors.TryGetValue(host, out var door) ? door : null;

        private readonly AutomationHost _host;
        private readonly WebAccessStore _store;
        private readonly IPluginLauncher _launcher;
        private readonly Func<string> _exe;
        private readonly string _pipeName;
        private readonly Func<DateTimeOffset> _now;
        private readonly object _sync = new object();
        private IPluginProcess _helper;
        private byte[] _key;
        private Stream _link;
        private readonly SemaphoreSlim _write = new(1, 1);
        private DateTimeOffset _armedUntil = DateTimeOffset.MinValue;
        private int _failures;
        private int _tunnelRun;
        private bool _disposed;
        private IReadOnlyList<WebTunnelFound> _found = Array.Empty<WebTunnelFound>();
        private readonly NetworkDoor _network;
        private readonly object _netshSync = new object();
        private string _helperSid;
        private int _readyPort;
        private string _tunnelClient;
        private Task _download;

        /// <param name="host">The Automation host whose pipe the helper
        /// reaches and whose question card asks.</param>
        /// <param name="store">The settings and allowed web assistants.</param>
        /// <param name="launcher">The plugin launcher. A test gives its own.</param>
        /// <param name="exe">PadForge.exe's path.</param>
        /// <param name="pipeName">The pipe's name, handed to the helper.</param>
        /// <param name="network">Makes the network door's reservation and
        /// rule. netsh with PadForge's rights when null.</param>
        public WebDoor(AutomationHost host, WebAccessStore store, IPluginLauncher launcher, Func<string> exe = null,
            string pipeName = null, Func<DateTimeOffset> now = null, NetworkDoor network = null)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _network = network ?? new NetworkDoor();
            _launcher = launcher;
            _exe = exe ?? (() => Environment.ProcessPath);
            _pipeName = pipeName ?? AutomationPipe.PipeName;
            _now = now ?? (() => DateTimeOffset.UtcNow);
            Doors.AddOrUpdate(host, this);
            Remember();
            _store.Changed += OnStoreChanged;
            _store.Loaded += OnStoreLoaded;
            _host.Changed += OnHostChanged;
        }

        /// <summary>Automation turned on or off: the helper follows it, since
        /// nothing serves its pipe while Automation is off.</summary>
        private void OnHostChanged(object sender, EventArgs e)
        {
            bool running;
            lock (_sync) running = _helper != null;
            if (_host.IsOn && Wanted && !running)
            {
                lock (_sync) _failures = 0;
                Start();
            }
            else if (!_host.IsOn && running) Stop(WebHelperState.WaitsForAutomation, null);
            else if (!_host.IsOn && Wanted && HelperState != WebHelperState.WaitsForAutomation) SetState(WebHelperState.WaitsForAutomation, null);
        }

        /// <summary>The file was read in, as at a Reload on Settings: the
        /// sessions of grants and keys it no longer holds close, the network
        /// door's reservation follows its row and port, and the helper is
        /// told the state, or stops when neither row is on.</summary>
        private void OnStoreLoaded(object sender, EventArgs e)
        {
            Seen before;
            lock (_sync) before = _seen;
            var now = Remember();
            // A row the file turns off closes all its sessions, as its
            // switch does (TurnOff, TurnNetworkOff), and a grant or a key the
            // file no longer holds closes its own.
            foreach (string id in before.On && !now.On ? before.Grants : before.Grants.Except(now.Grants)) _host.Sessions.CloseWeb(WebKey(id));
            foreach (string id in before.NetworkOn && !now.NetworkOn ? before.Keys : before.Keys.Except(now.Keys)) _host.Sessions.CloseWeb(NetKey(id));
            if (before.NetworkOn && before.NetworkPort != 0 && (!now.NetworkOn || now.NetworkPort != before.NetworkPort))
            {
                lock (_sync) _readyPort = 0;
                NetworkState = null;
                if (now.NetworkOn) ApplyNetwork(before.NetworkPort);
                else RunNetsh(() => _network.Remove(before.NetworkPort));
            }
            else if (now.NetworkOn && !before.NetworkOn) ApplyNetwork(0);
            Raise();
            if (!Wanted)
            {
                lock (_sync) _armedUntil = DateTimeOffset.MinValue;
                Stop(WebHelperState.Off, null);
                return;
            }
            Start();
            _ = SayStateAsync();
        }

        /// <summary>What the door last saw in the store: the grants' and
        /// keys' IDs and both rows, so a load can tell what it
        /// dropped.</summary>
        private sealed record Seen(IReadOnlyList<string> Grants, IReadOnlyList<string> Keys, bool On, bool NetworkOn, int NetworkPort);

        private Seen _seen = new(Array.Empty<string>(), Array.Empty<string>(), false, false, 0);

        private Seen Remember()
        {
            var seen = new Seen(_store.Grants.Select(g => g.Id).ToList(), _store.Keys.Select(k => k.Id).ToList(), _store.On, _store.NetworkOn, _store.NetworkPort);
            lock (_sync) _seen = seen;
            return seen;
        }

        /// <summary>Whether the helper should run: either switch is on.</summary>
        private bool Wanted => _store.On || _store.NetworkOn;

        /// <summary>Raised on any change the page shows, on any thread.</summary>
        public event EventHandler Changed;

        public WebHelperState HelperState { get; internal set; } = WebHelperState.Off;

        /// <summary>Why the helper stopped, in words, or null.</summary>
        public string HelperWords { get; private set; }

        /// <summary>The loopback port the helper listens on, or 0.</summary>
        public int Port => _store.Port;

        public IReadOnlyList<WebTunnelFound> Found
        {
            get { lock (_sync) return _found; }
        }

        public WebTunnelStatus Tunnel { get; private set; }

        public DateTimeOffset ArmedUntil
        {
            get { lock (_sync) return _armedUntil; }
        }

        public bool Armed => _now() < ArmedUntil;

        /// <summary>The address to give a web assistant now, or null.</summary>
        public string PublicAddress
        {
            get
            {
                string base_ = _store.Tunnel == "paste" ? WebAddress.Base(_store.Address)
                    : Tunnel?.State == "running" && Tunnel.Key == _store.Tunnel ? WebAddress.Base(Tunnel.Address) : null;
                return base_ == null ? null : base_ + WebAddress.McpPath;
            }
        }

        // ─────────────────────────────────────────────
        //  The switch and the helper
        // ─────────────────────────────────────────────

        /// <summary>Turns the door on, after the user said yes to the
        /// question the page puts: kept in PadForge.xml, and the helper
        /// starts.</summary>
        public void TurnOn()
        {
            _store.SetOn(true);
            lock (_sync) _failures = 0;
            Start();
            // A helper the network row keeps hears it at once.
            _ = SayStateAsync();
        }

        /// <summary>Turns the door off: its tunnel ends, every web
        /// assistant's connection closes, and the helper ends too unless the
        /// network door keeps it.</summary>
        public void TurnOff()
        {
            _store.SetOn(false);
            Disarm();
            foreach (var grant in _store.Grants) _host.Sessions.CloseWeb(WebKey(grant.Id));
            if (_store.NetworkOn) _ = SayStateAsync();
            else Stop(WebHelperState.Off, null);
        }

        /// <summary>Starts the helper when the switch is on and none runs,
        /// as at PadForge's start.</summary>
        public void Start()
        {
            IPluginProcess helper;
            lock (_sync)
            {
                if (_disposed || !Wanted || _helper != null) return;
                if (!_host.IsOn)
                {
                    SetState(WebHelperState.WaitsForAutomation, null);
                    return;
                }
                var s = PadForge.Resources.Strings.Strings.Instance;
                string exe = _exe();
                if (_launcher == null || string.IsNullOrEmpty(exe))
                {
                    StartAgainLocked(s.Web_Helper_Why_NotStarted);
                    return;
                }
                byte[] key = RandomNumberGenerator.GetBytes(32);
                var launch = _launcher.Start(new PluginCommand(exe, "\"" + exe + "\" --web", Path.GetDirectoryName(exe) ?? string.Empty),
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        [WebHelper.KeyVariable] = WebSecrets.Base64Url(key),
                        [WebHelper.PipeVariable] = _pipeName,
                    });
                if (launch?.Process == null)
                {
                    // Windows did not start it: it is tried again after a
                    // pause.
                    StartAgainLocked(s.Web_Helper_Why_NotStarted);
                    return;
                }
                _helper = helper = launch.Process;
                _key = key;
                _helloAt = DateTimeOffset.MinValue;
                _foundSinceStart = false;
                SetState(WebHelperState.Starting, null);
            }
            helper.Exited += code => OnHelperExited(helper, code);
        }

        private void OnHelperExited(IPluginProcess helper, int code)
        {
            lock (_sync)
            {
                if (!ReferenceEquals(_helper, helper)) return;
                _helper = null;
                _key = null;
                // A helper that said hello and ran a minute was a good one:
                // the failures before it no longer count. One that ended
                // sooner, hello or not, is one more.
                if (_helloAt != DateTimeOffset.MinValue && _now() - _helloAt >= SteadyRun) _failures = 0;
                _helloAt = DateTimeOffset.MinValue;
                _helperSid = null;
                _readyPort = 0;
                NetworkState = null;
                Tunnel = null;
                KeyNotKeptLocked();
                if (!_disposed && Wanted)
                    StartAgainLocked(string.Format(CultureInfo.CurrentCulture, PadForge.Resources.Strings.Strings.Instance.Web_Helper_Why_Ended_Format,
                        code.ToString(CultureInfo.InvariantCulture)));
                else SetState(WebHelperState.Off, null);
            }
            try { helper.Dispose(); } catch { }
        }

        /// <summary>Under the lock: one more failure in a row, and a start
        /// after its pause, 2, 10 and then 30 seconds for as long as a switch
        /// is on. After the first three the row says it is starting, and
        /// from the fourth on that PadForge keeps trying.</summary>
        private void StartAgainLocked(string why)
        {
            int failures = _failures++;
            SetState(failures < Restarts.Length ? WebHelperState.Starting : WebHelperState.Stopped, why);
            var pause = Restarts[Math.Min(failures, Restarts.Length - 1)];
            // One restart waits at a time: a later one, as from a second
            // caller's refused start, takes the earlier one's place.
            int restart = ++_restart;
            _ = (DelaySeam ?? Task.Delay)(pause).ContinueWith(_ =>
            {
                lock (_sync) if (restart != _restart) return;
                Start();
            }, TaskScheduler.Default);
        }

        private int _restart;

        private DateTimeOffset _helloAt = DateTimeOffset.MinValue;
        private bool _foundSinceStart;

        /// <summary>Waits before a restart. A test gives its own.</summary>
        internal Func<TimeSpan, Task> DelaySeam { get; set; }

        /// <summary>The SID of the user the helper runs as: PadForge's own,
        /// since the plugin launcher starts it as PadForge's child. A test
        /// gives its own.</summary>
        internal Func<string> HelperUserSeam { get; set; } = OwnUser;

        /// <summary>The SID of the user this process runs as.</summary>
        private static string OwnUser()
        {
            using var self = System.Security.Principal.WindowsIdentity.GetCurrent();
            return self.User?.Value;
        }

        private void Stop(WebHelperState state, string words)
        {
            IPluginProcess helper;
            lock (_sync)
            {
                helper = _helper;
                _helper = null;
                _key = null;
                Tunnel = null;
                KeyNotKeptLocked();
                _helperSid = null;
                _readyPort = 0;
                NetworkState = null;
                SetState(state, words);
            }
            if (helper != null)
            {
                try { helper.Stop(); } catch { }
                try { helper.Dispose(); } catch { }
            }
        }

        private void SetState(WebHelperState state, string words)
        {
            HelperState = state;
            HelperWords = words;
            Raise();
        }

        /// <summary>Whether a pipe hello with this key comes from the helper
        /// PadForge started: the key it was given, from that very process
        /// (not one it started in turn, which a tunnel is).</summary>
        internal bool AcceptHelper(string key, int processId)
        {
            lock (_sync)
            {
                if (_helper == null || _key == null || string.IsNullOrEmpty(key) || processId <= 0) return false;
                byte[] given;
                try { given = Convert.FromBase64String(key.Replace('-', '+').Replace('_', '/') + new string('=', (4 - key.Length % 4) % 4)); }
                catch (FormatException) { return false; }
                if (!CryptographicOperations.FixedTimeEquals(given, _key)) return false;
                return _helper.Id == processId && _helper.Owns(processId);
            }
        }

        /// <summary>The grant a web assistant's pipe hello names, when it
        /// comes from the helper PadForge started with its key, or null.</summary>
        internal WebGrant AcceptWeb(string key, int processId, string grantId)
        {
            // While the web row is off no web assistant comes in, as no
            // network key does while its row is off.
            if (!_store.On || !AcceptHelper(key, processId) || string.IsNullOrEmpty(grantId)) return null;
            return _store.Grants.FirstOrDefault(g => g.Id == grantId);
        }

        /// <summary>The network key a pipe hello names (#600 item 53), when
        /// it comes from the helper PadForge started with its key and the row
        /// is on, or null. Its name and level are PadForge's own, never the
        /// hello's.</summary>
        internal NetworkKey AcceptNetwork(string key, int processId, string keyId)
        {
            if (!_store.NetworkOn || !AcceptHelper(key, processId) || string.IsNullOrEmpty(keyId)) return null;
            return _store.Keys.FirstOrDefault(k => k.Id == keyId);
        }

        // ─────────────────────────────────────────────
        //  The helper's pipe
        // ─────────────────────────────────────────────

        /// <summary>Serves the helper's pipe after its hello until it
        /// closes: says the state, and takes its sign-ins, tokens, port and
        /// tunnel reports.</summary>
        internal async Task ServeHelperAsync(Stream stream, CancellationToken stopping)
        {
            lock (_sync)
            {
                _link = stream;
                // A line that says no helper runs is false from here.
                if (_wordsSayNoHelper)
                {
                    _wordsSayNoHelper = false;
                    RuntimeKeyWords = null;
                }
            }
            if (HelperState == WebHelperState.Starting) SetState(WebHelperState.Running, null);
            // Its failures count until it has run a while (SteadyRun).
            lock (_sync) _helloAt = _now();
            await SayStateAsync().ConfigureAwait(false);
            try
            {
                while (!stopping.IsCancellationRequested)
                {
                    string line;
                    try { line = await WebLink.ReadLineAsync(stream, stopping, timeoutMs: 0).ConfigureAwait(false); }
                    catch (Exception error) when (error is IOException or ObjectDisposedException or OperationCanceledException) { break; }
                    if (line == null) break;
                    JsonObject message;
                    try { message = JsonNode.Parse(line) as JsonObject; }
                    catch (System.Text.Json.JsonException) { continue; }
                    if (message != null) Take(message);
                }
            }
            finally
            {
                lock (_sync) if (ReferenceEquals(_link, stream)) _link = null;
            }
        }

        internal void Take(JsonObject message)
        {
            switch (Str(message["t"]))
            {
                case "port":
                    if (message["port"] is JsonValue p && p.TryGetValue(out int port) && port is > 1024 and < 65536) _store.SetPort(port);
                    break;
                case "found":
                    var found = new List<WebTunnelFound>();
                    if (message["tunnels"] is JsonArray list)
                        foreach (var item in list.OfType<JsonObject>())
                            if (WebTunnels.Of(Str(item["key"])) is { Vendor: false } && Str(item["path"]) is { } path && Path.IsPathFullyQualified(path))
                                found.Add(new WebTunnelFound(Str(item["key"]), path));
                    bool first;
                    lock (_sync)
                    {
                        _found = found;
                        first = !_foundSinceStart;
                        _foundSinceStart = true;
                    }
                    // The ChatGPT tunnel picked with no copy kept, as after a
                    // fetch that failed: the helper's first word after a
                    // start fetches tunnel-client again.
                    if (first && _store.Tunnel == TunnelClient.Key && TunnelClientPath == null) ReadyTunnelClient();
                    Raise();
                    _ = SayStateAsync();
                    break;
                case "tunnel":
                    Tunnel = new WebTunnelStatus(Str(message["key"]), Str(message["state"]), WebAddress.Base(Str(message["address"])),
                        Str(message["words"]) is { } words ? ProgramDeviceDeclaration.Clean(words, 200) : null);
                    Raise();
                    break;
                case "ask":
                    _ = AnswerAsync(message);
                    break;
                case "tokens":
                    var grant = WebWire.FromJson(message["grant"] as JsonObject);
                    if (grant?.Id != null) _store.Tokens(grant with { LastUsed = _now() });
                    break;
                case "used":
                    if (Str(message["id"]) is { } id)
                    {
                        if (id.StartsWith(WebNetworkSide.UsedId(string.Empty), StringComparison.Ordinal))
                            _store.KeyUsed(id.Substring(WebNetworkSide.UsedId(string.Empty).Length), _now());
                        else _store.Used(id, _now());
                    }
                    break;
                case "protected":
                    // The runtime key's blob, which the helper made for the
                    // user it runs as (#600 DESIGN-2 N4). PadForge keeps it
                    // and never the key.
                    lock (_sync) _protecting = false;
                    if (Str(message["blob"]) is { } blob)
                    {
                        _store.SetRuntimeKey(blob);
                        RuntimeKeyWords = null;
                        _ = SayStateAsync();
                    }
                    // Windows did not encrypt it: the key is not kept.
                    else RuntimeKeyWords = PadForge.Resources.Strings.Strings.Instance.Web_ChatGpt_KeyNotEncrypted;
                    Raise();
                    break;
                case "who":
                    // The helper says it may listen, and whose it is. The
                    // reservation names the user the helper runs as,
                    // PadForge's own, and the helper's word is taken only
                    // when it names that user: a pipe message is no proof of
                    // whose a SID is.
                    string sid = Str(message["sid"]);
                    string own = HelperUserSeam?.Invoke();
                    if (!NetworkDoor.IsSid(sid) || !NetworkDoor.IsSid(own) || !string.Equals(sid, own, StringComparison.OrdinalIgnoreCase)) break;
                    lock (_sync) _helperSid = own;
                    if (_store.NetworkOn) ApplyNetwork(0);
                    break;
                case "net":
                    if (message["port"] is JsonValue np && np.TryGetValue(out int netPort))
                        NetworkState = new NetworkDoorState(Str(message["state"]), netPort);
                    Raise();
                    break;
            }
        }

        // ─────────────────────────────────────────────
        //  Reach PadForge From This Network (#600 item 53)
        // ─────────────────────────────────────────────

        /// <summary>The network listener's state as the helper reported it,
        /// or null before it said one.</summary>
        public NetworkDoorState NetworkState { get; private set; }

        /// <summary>Turns the network door on, after the user said yes: the
        /// port is picked the first time and kept, PadForge makes the
        /// reservation and the rule, and the helper starts or listens.</summary>
        public void TurnNetworkOn()
        {
            // The pick runs netsh, which blocks: it goes to the pool with the
            // other netsh runs, and the reservation follows it there.
            if (_store.NetworkPort == 0)
                RunNetsh(() =>
                {
                    int port = _network.PickPort();
                    if (port != 0 && _store.NetworkPort == 0) _store.SetNetworkPort(port);
                    _ = SayStateAsync();
                });
            _store.SetNetwork(true);
            lock (_sync) _failures = 0;
            ApplyNetwork(0);
            Start();
            _ = SayStateAsync();
        }

        /// <summary>Turns the network door off: the reservation and the rule
        /// go, every network key's connection closes, and the helper ends
        /// too unless the web door keeps it.</summary>
        public void TurnNetworkOff()
        {
            _store.SetNetwork(false);
            lock (_sync) _readyPort = 0;
            NetworkState = null;
            // The port is read on the chain, after a first pick that waits on
            // it, and only while the row is still off.
            RunNetsh(() => { if (!_store.NetworkOn) _network.Remove(_store.NetworkPort); });
            foreach (var key in _store.Keys) _host.Sessions.CloseWeb(NetKey(key.Id));
            if (_store.On) _ = SayStateAsync();
            else Stop(WebHelperState.Off, null);
            Raise();
        }

        /// <summary>Gives the network door another port: the old
        /// reservation and rule go, and the new ones are made while the row
        /// is on. False for a port outside 1024 to 49151.</summary>
        public bool ChangeNetworkPort(int port)
        {
            if (!NetworkDoor.IsPort(port)) return false;
            int before = _store.NetworkPort;
            if (before == port) return true;
            _store.SetNetworkPort(port);
            lock (_sync) _readyPort = 0;
            NetworkState = null;
            if (_store.NetworkOn) ApplyNetwork(before);
            else if (before != 0) RunNetsh(() => _network.Remove(before));
            _ = SayStateAsync();
            Raise();
            return true;
        }

        /// <summary>Makes the reservation and the rule for the kept port
        /// once the helper's user is known, off the caller's thread, then
        /// tells the helper it may listen.</summary>
        private void ApplyNetwork(int before)
        {
            // Read on the netsh chain, after a pick that waits on it.
            RunNetsh(() =>
            {
                string sid;
                lock (_sync) sid = _helperSid;
                int port = _store.NetworkPort;
                // A row turned off since makes nothing: its own Remove
                // follows on the chain.
                if (sid == null || !NetworkDoor.IsPort(port) || !_store.NetworkOn)
                {
                    if (before != 0 && before != port) _network.Remove(before);
                    return;
                }
                _network.Apply(port, sid, before);
                lock (_sync) if (_store.NetworkOn && _store.NetworkPort == port) _readyPort = port;
                _ = SayStateAsync();
            });
        }

        /// <summary>netsh blocks: each run goes to the pool, one at a time,
        /// in the order asked.</summary>
        private Task _netshChain = Task.CompletedTask;

        private void RunNetsh(Action work)
        {
            lock (_netshSync) _netshChain = _netshChain.ContinueWith(_ => { try { work(); } catch { } }, TaskScheduler.Default);
        }

        /// <summary>Waits for every netsh run asked so far, for tests.</summary>
        internal Task NetshDone()
        {
            lock (_netshSync) return _netshChain;
        }

        /// <summary>Makes a key with a name and a level, up to the user's
        /// level: its text, which is shown once, or null when no more are
        /// kept. Making it here is the user's consent for it.</summary>
        public string AddNetworkKey(string name, AutomationLevel level)
        {
            name = ProgramDeviceDeclaration.Clean(name ?? string.Empty, NetworkKeyNameLength);
            if (string.IsNullOrWhiteSpace(name)) return null;
            if (level > _host.Level) level = _host.Level;
            string text = NetworkDoor.NewKey();
            var key = new NetworkKey { Id = WebSecrets.New(12), Name = name, Level = level, Hash = WebSecrets.Hash(text), Made = _now() };
            if (!_store.AddKey(key)) return null;
            _ = SayStateAsync();
            return text;
        }

        /// <summary>The longest name a key takes.</summary>
        internal const int NetworkKeyNameLength = 40;

        /// <summary>Sets a web assistant's reach (#600 DESIGN-2 N3): its
        /// open connection works within it at once.</summary>
        public void SetGrantReach(string id, ProgramReach reach)
        {
            if (!_store.SetGrantReach(id, reach)) return;
            _host.Sessions.SetReach(WebKey(id), reach);
        }

        /// <summary>Sets a key's reach (#600 DESIGN-2 N3): its open
        /// connections work within it at once.</summary>
        public void SetKeyReach(string id, ProgramReach reach)
        {
            if (!_store.SetKeyReach(id, reach)) return;
            _host.Sessions.SetReach(NetKey(id), reach);
        }

        /// <summary>Revoke: the key stops working at its next call, its hash
        /// leaves PadForge.xml, and its connections close.</summary>
        public void RevokeNetworkKey(string id)
        {
            if (!_store.RevokeKey(id)) return;
            _host.Sessions.CloseWeb(NetKey(id));
            _ = SayStateAsync();
        }

        /// <summary>The consent key a network key's sessions carry.</summary>
        internal static string NetKey(string keyId) => "net:" + keyId;

        /// <summary>
        /// A sign-in waits: outside an armed window it is refused at once and
        /// nothing asks. Inside it, the question card asks "Allow claude.ai
        /// to work with PadForge from the web?", names it by the address its
        /// sign-in returns to and gives the name it calls itself as its
        /// claim, and shows the sign-in's code. Allow makes the grant, keeps
        /// it and ends the armed window.
        /// </summary>
        private async Task AnswerAsync(JsonObject message)
        {
            string sid = Str(message["sid"]);
            string grantId = null;
            try
            {
                var signIn = new WebSignIn(sid, Str(message["origin"]), Str(message["name"]), Str(message["code"]), Str(message["through"]),
                    message["loopback"] is JsonValue lv && lv.TryGetValue(out bool loop) && loop,
                    Str(message["clientId"]), Str(message["redirect"]), Str(message["resource"]));
                grantId = await AskAsync(signIn).ConfigureAwait(false);
            }
            finally
            {
                await SayAsync(new JsonObject { ["t"] = "answer", ["sid"] = sid, ["grant"] = grantId }).ConfigureAwait(false);
            }
        }

        /// <summary>Asks the user about a sign-in. The new grant's ID when
        /// allowed, else null.</summary>
        internal async Task<string> AskAsync(WebSignIn signIn)
        {
            if (signIn?.Origin == null || signIn.Code is not { Length: 6 } || !signIn.Code.All(char.IsAsciiDigit)) return null;
            if (!Armed) return null;
            // A client that signed in before signs in again in its own place,
            // with the reach the user gave it. Past the most kept, no card
            // asks for one that could not be kept.
            var before = _store.Grants.FirstOrDefault(g => g.ClientId == signIn.ClientId && g.RedirectUri == signIn.RedirectUri);
            if (before == null && _store.Grants.Count >= WebAccessStore.MostAssistants) return null;
            var s = PadForge.Resources.Strings.Strings.Instance;
            var culture = CultureInfo.CurrentCulture;
            string origin = ProgramDeviceDeclaration.Clean(signIn.Origin, 253);
            string from = string.Format(culture, s.Web_Ask_ReturnsTo_Format, origin)
                + (string.IsNullOrEmpty(signIn.Name) ? string.Empty : " " + string.Format(culture, s.Web_Ask_CallsItself_Format, ProgramDeviceDeclaration.Clean(signIn.Name, 64)));
            var detail = new List<string> { s.Web_Ask_CodeOnCard };
            if (signIn.Loopback) detail.Add(s.Web_Ask_LocalWarning);
            string levelName = LevelName(_host.Level);
            string after = string.Format(culture, s.Web_Ask_Through_Format, levelName, ProgramDeviceDeclaration.Clean(signIn.Through ?? string.Empty, 253));
            detail.Add(after);
            var request = new ApprovalRequest(new AutomationProgram(origin, 0, null),
                string.Format(culture, s.Web_Ask_Title_Format, origin), detail)
            {
                Kind = ApprovalKind.WebSignIn,
                From = from,
                Code = signIn.Code,
                CodeLead = s.Web_Ask_CodeLead,
                CodeAfter = signIn.Loopback ? s.Web_Ask_LocalWarning + " " + after : after,
            };
            ApprovalAnswer answer;
            try { answer = await _host.Approvals.AskAsync(request).ConfigureAwait(false); }
            catch (OperationCanceledException) { answer = ApprovalAnswer.TimedOut; }
            if (answer != ApprovalAnswer.Allowed) return null;
            // A window that ran out while the card showed still counts: the
            // user answered a card the armed window raised.
            var now = _now();
            before = _store.Grants.FirstOrDefault(g => g.ClientId == signIn.ClientId && g.RedirectUri == signIn.RedirectUri);
            var grant = new WebGrant
            {
                Id = WebSecrets.New(12),
                Origin = origin,
                Name = string.IsNullOrEmpty(signIn.Name) ? null : ProgramDeviceDeclaration.Clean(signIn.Name, 64),
                ClientId = signIn.ClientId,
                RedirectUri = signIn.RedirectUri,
                Resource = signIn.Resource,
                Allowed = now,
                Reach = before?.Reach,
            };
            if (before != null)
            {
                _store.Revoke(before.Id);
                _host.Sessions.CloseWeb(WebKey(before.Id));
            }
            if (!_store.Add(grant)) return null;
            Disarm();
            await SayStateAsync().ConfigureAwait(false);
            return grant.Id;
        }

        internal static string LevelName(AutomationLevel level)
        {
            var s = PadForge.Resources.Strings.Strings.Instance;
            return level switch
            {
                AutomationLevel.Commands => s.Extras_Automation_Level_Commands,
                AutomationLevel.Read => s.Extras_Automation_Level_Read,
                AutomationLevel.SendInputs => s.Extras_Automation_Level_SendInputs,
                _ => s.Extras_Automation_Level_ChangeSettings,
            };
        }

        // ─────────────────────────────────────────────
        //  What the user does on the page
        // ─────────────────────────────────────────────

        /// <summary>Accept a New Web Assistant: arms the door for five
        /// minutes.</summary>
        public void Arm()
        {
            lock (_sync) _armedUntil = _now() + ArmedFor;
            Raise();
            _ = SayStateAsync();
        }

        /// <summary>Stop Accepting, or an allowed sign-in.</summary>
        public void Disarm()
        {
            lock (_sync) _armedUntil = DateTimeOffset.MinValue;
            Raise();
            _ = SayStateAsync();
        }

        /// <summary>Revoke: the web assistant's tokens stop working at once,
        /// its hashes leave PadForge.xml, and its connection closes.</summary>
        public void Revoke(string grantId)
        {
            if (!_store.Revoke(grantId)) return;
            _host.Sessions.CloseWeb(WebKey(grantId));
            _ = SayStateAsync();
        }

        /// <summary>The tunnel picked: a tunnel program's key, "paste" with
        /// an address, or null for none.</summary>
        public void PickTunnel(string key, string address = null)
        {
            if (key != null && key != "paste" && WebTunnels.Of(key) == null) key = null;
            lock (_sync) _tunnelRun++;
            _store.SetTunnel(key, key == "paste" ? address?.Trim() : _store.Address);
            Tunnel = null;
            if (key == TunnelClient.Key) ReadyTunnelClient();
            Raise();
            _ = SayStateAsync();
        }

        // ─────────────────────────────────────────────
        //  The ChatGPT Secure MCP Tunnel (#600 DESIGN-2 N4)
        // ─────────────────────────────────────────────

        /// <summary>Fetches tunnel-client, in a test.</summary>
        internal Func<CancellationToken, Task<(string Exe, string Why)>> DownloadSeam { get; set; }

        /// <summary>Where tunnel-client's fetch stands: null, "downloading",
        /// or why it failed.</summary>
        public string DownloadState { get; private set; }

        /// <summary>Why the runtime key the user pasted was not kept, or
        /// null.</summary>
        public string RuntimeKeyWords { get; private set; }

        /// <summary>tunnel-client's path: the copy PadForge fetched and
        /// checked into the temp folder (TunnelClient.Folder), or null. A copy
        /// on the PATH is never used. The kept copy is looked for once,
        /// outside the door's lock, and a fetch that ends sets it.</summary>
        internal string TunnelClientPath
        {
            get
            {
                lock (_sync) if (_tunnelClient != null || _keptLooked) return _tunnelClient;
                string kept = KeptSeam?.Invoke();
                lock (_sync)
                {
                    if (!_keptLooked)
                    {
                        _keptLooked = true;
                        _tunnelClient ??= kept;
                    }
                    return _tunnelClient;
                }
            }
        }

        private bool _keptLooked;

        /// <summary>A copy fetched before. A test gives none.</summary>
        internal Func<string> KeptSeam { get; set; } = TunnelClient.Kept;

        /// <summary>The ChatGPT tunnel is picked: tunnel-client is fetched
        /// when there is none, and its stdio copy of PadForge is allowed, as
        /// Add on an assistant's row allows that assistant.</summary>
        private void ReadyTunnelClient()
        {
            string path = TunnelClientPath;
            if (path != null)
            {
                (_host.Sessions.Consent ?? AutomationConsent.Shared).AllowAssistant(path, "ChatGPT");
                return;
            }
            lock (_sync)
            {
                if (_download != null && !_download.IsCompleted) return;
                DownloadState = "downloading";
                var fetch = DownloadSeam ?? TunnelClient.DownloadAsync;
                _download = Task.Run(async () =>
                {
                    var (exe, why) = await fetch(CancellationToken.None).ConfigureAwait(false);
                    lock (_sync)
                    {
                        if (exe != null) _tunnelClient = exe;
                        DownloadState = exe == null ? why ?? "?" : null;
                    }
                    if (exe != null) (_host.Sessions.Consent ?? AutomationConsent.Shared).AllowAssistant(exe, "ChatGPT");
                    Raise();
                    await SayStateAsync().ConfigureAwait(false);
                });
            }
            Raise();
        }

        /// <summary>Waits for a fetch of tunnel-client, for tests.</summary>
        internal Task DownloadDone()
        {
            lock (_sync) return _download ?? Task.CompletedTask;
        }

        /// <summary>The Runtime Key box: a key is sent to the helper once, to
        /// be encrypted there for the user it runs as, and its blob comes
        /// back to be kept. PadForge holds no key. An empty box forgets it.
        /// False when no helper is connected to take it.</summary>
        public bool SetRuntimeKey(string key)
        {
            key = key?.Trim();
            if (string.IsNullOrEmpty(key))
            {
                _store.SetRuntimeKey(null);
                RuntimeKeyWords = null;
                _ = SayStateAsync();
                return true;
            }
            Stream link;
            lock (_sync) link = _link;
            if (link == null)
            {
                RuntimeKeyWords = PadForge.Resources.Strings.Strings.Instance.Web_ChatGpt_KeyNotKept;
                lock (_sync) _wordsSayNoHelper = true;
                Raise();
                return false;
            }
            lock (_sync) _protecting = true;
            _ = SayAsync(new JsonObject { ["t"] = "protect", ["key"] = key });
            return true;
        }

        /// <summary>Whether a key went to the helper and its answer has not
        /// come back. A helper that ends meanwhile kept nothing.</summary>
        private bool _protecting;

        /// <summary>Under the lock: a key sent to a helper that ended or
        /// stopped before its answer is said not kept.</summary>
        private void KeyNotKeptLocked()
        {
            if (!_protecting) return;
            _protecting = false;
            RuntimeKeyWords = PadForge.Resources.Strings.Strings.Instance.Web_ChatGpt_KeyHelperEnded;
            _wordsSayNoHelper = false;
        }

        /// <summary>Whether RuntimeKeyWords says no helper runs, which a
        /// helper that connects makes false.</summary>
        private bool _wordsSayNoHelper;

        /// <summary>Asks the helper to look for tunnel programs again, as
        /// when the page shows.</summary>
        public void LookForTunnels() => _ = SayAsync(new JsonObject { ["t"] = "find" });

        /// <summary>The Tunnel ID box.</summary>
        public void SetTunnelId(string id)
        {
            _store.SetTunnelId(id?.Trim());
            _ = SayStateAsync();
        }

        /// <summary>The consent key a web assistant's sessions carry.</summary>
        internal static string WebKey(string grantId) => "web:" + grantId;

        // ─────────────────────────────────────────────

        private void OnStoreChanged(object sender, EventArgs e)
        {
            Remember();
            Raise();
        }

        private void Raise()
        {
            try { Changed?.Invoke(this, EventArgs.Empty); } catch { /* the page's own */ }
        }

        /// <summary>What the helper is told: the armed window, the grants, the
        /// tunnel and address, the port and the language.</summary>
        internal JsonObject State()
        {
            string tunnel = _store.Tunnel;
            string path = null;
            if (tunnel == TunnelClient.Key) path = TunnelClientPath;
            else
                lock (_sync)
                {
                    if (tunnel != null && tunnel != "paste") path = _found.FirstOrDefault(f => f.Key == tunnel)?.Path;
                }
            int readyPort;
            lock (_sync) readyPort = _readyPort;
            return new JsonObject
            {
                ["t"] = "state",
                ["web"] = _store.On,
                ["network"] = new JsonObject
                {
                    ["on"] = _store.NetworkOn,
                    ["port"] = _store.NetworkPort,
                    ["ready"] = _store.NetworkOn && readyPort == _store.NetworkPort && readyPort != 0,
                    ["keys"] = new JsonArray(_store.Keys.Select(k => (JsonNode)new JsonObject { ["id"] = k.Id, ["hash"] = k.Hash }).ToArray()),
                },
                ["armedUntil"] = ArmedUntil == DateTimeOffset.MinValue ? 0 : ArmedUntil.ToUnixTimeMilliseconds(),
                ["grants"] = new JsonArray(_store.Grants.Select(g => (JsonNode)WebWire.ToJson(g)).ToArray()),
                ["pasted"] = tunnel == "paste" ? _store.Address : null,
                ["tunnel"] = tunnel == "paste" ? null : tunnel,
                ["tunnelPath"] = path,
                ["tunnelRun"] = _tunnelRun,
                // The ChatGPT tunnel's key as its blob, which only the
                // helper can read, and its ID (#600 DESIGN-2 N4).
                ["tunnelKeyBlob"] = tunnel == TunnelClient.Key ? _store.RuntimeKeyBlob : null,
                ["tunnelId"] = tunnel == TunnelClient.Key ? _store.TunnelId : null,
                ["port"] = _store.Port,
                ["language"] = CultureInfo.CurrentUICulture.Name,
                // The pages' words in that language: the helper reads none of
                // PadForge's strings (WebPages).
                ["words"] = new JsonObject(WebPages.WordKeys.Select(k => KeyValuePair.Create(k, (JsonNode)JsonValue.Create(PadForge.Resources.Strings.Strings.Get(k))))),
            };
        }

        internal Task SayStateAsync() => SayAsync(State());

        private async Task SayAsync(JsonObject message)
        {
            Stream link;
            lock (_sync) link = _link;
            if (link == null) return;
            byte[] bytes = Encoding.UTF8.GetBytes(message.ToJsonString() + "\n");
            await _write.WaitAsync().ConfigureAwait(false);
            try
            {
                await link.WriteAsync(bytes).ConfigureAwait(false);
                await link.FlushAsync().ConfigureAwait(false);
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException) { }
            finally { _write.Release(); }
        }

        private static string Str(JsonNode node) => node is JsonValue v && v.TryGetValue(out string s) && !string.IsNullOrEmpty(s) ? s : null;

        public void Dispose()
        {
            lock (_sync) _disposed = true;
            _store.Changed -= OnStoreChanged;
            _store.Loaded -= OnStoreLoaded;
            _host.Changed -= OnHostChanged;
            Stop(WebHelperState.Off, null);
            Doors.Remove(_host);
        }
    }
}
