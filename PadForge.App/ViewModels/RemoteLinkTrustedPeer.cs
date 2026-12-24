using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using S = PadForge.Resources.Strings.Strings;

namespace PadForge.ViewModels
{
    /// <summary>One trusted peer in the Settings paired-peer manager (issue #138). The
    /// name is editable (committed on focus loss → persisted to the trust store), and the
    /// online dot reflects a live session, refreshed in place so editing isn't disrupted.</summary>
    public sealed partial class RemoteLinkTrustedPeer : ObservableObject
    {
        private readonly Action<string, string> _onRename;
        private readonly string _hostName;
        private readonly Action<string, bool> _onAssignmentPermission;

        public RemoteLinkTrustedPeer(string name, string hostName, string fingerprintHex, string pairedUtc, bool gamepadOnly, bool isOnline,
            Action<string> onRevoke, Action<string, string> onRename, Action<string> onConnect,
            bool allowRemoteAssignments = false, Action<string, bool> onAssignmentPermission = null,
            Action<string> onAssignments = null, Action<string, string> onWatch = null)
        {
            _hostName = hostName ?? "";
            _name = ShownName(name, _hostName);
            FingerprintHex = fingerprintHex ?? "";
            PairedUtc = pairedUtc ?? "";
            GamepadOnly = gamepadOnly;
            _isOnline = isOnline;
            _onRename = onRename;
            _allowRemoteAssignments = allowRemoteAssignments;
            _onAssignmentPermission = onAssignmentPermission;
            AssignmentsCommand = new RelayCommand(() => onAssignments?.Invoke(FingerprintHex));
            WatchCommand = new RelayCommand(() => onWatch?.Invoke(FingerprintHex, Name));
            RevokeCommand = new RelayCommand(() => onRevoke?.Invoke(FingerprintHex));
            ConnectCommand = new RelayCommand(() => { if (!string.IsNullOrEmpty(_reachableHostPort)) onConnect?.Invoke(_reachableHostPort); });
        }

        private string _reachableHostPort;
        /// <summary>Where this peer is reachable right now (host:port from LAN discovery),
        /// or null when it isn't discovered. Drives the Connect button.</summary>
        public string ReachableHostPort
        {
            get => _reachableHostPort;
            set { if (SetProperty(ref _reachableHostPort, value)) OnPropertyChanged(nameof(CanConnect)); }
        }

        /// <summary>Show a Connect button when the peer is on the LAN but not connected.</summary>
        public bool CanConnect => !string.IsNullOrEmpty(_reachableHostPort) && !_isOnline;

        /// <summary>Reconnect to this already-trusted peer (no SAS prompt — the handshake
        /// auto-accepts a known key).</summary>
        public RelayCommand ConnectCommand { get; }

        private string _name;
        /// <summary>Friendly name. Setting it (e.g. on TextBox focus-loss) persists the
        /// rename to the trust store via the callback.</summary>
        public string Name
        {
            get => _name;
            set
            {
                string v = string.IsNullOrWhiteSpace(value) ? DefaultName(_hostName) : value.Trim();
                if (SetProperty(ref _name, v)) _onRename?.Invoke(FingerprintHex, v);
            }
        }

        /// <summary>The peer's machine (NetBIOS/host) name, shown next to the friendly name.</summary>
        public string HostName => _hostName;

        // The friendly-name default when the user hasn't set one: the machine name, or a
        // generic label until discovery learns it.
        private static string DefaultName(string hostName) =>
            !string.IsNullOrWhiteSpace(hostName) ? hostName : S.Instance.RemoteLink_DefaultPeerName;

        private static string ShownName(string name, string hostName) =>
            !string.IsNullOrWhiteSpace(name) ? name : DefaultName(hostName);

        /// <summary>Whether this row is what the entry of the trust store would
        /// make. Such a row stays when the list is read again, with what is
        /// being typed into its name.</summary>
        internal bool Shows(PadForge.Engine.RemoteLink.PeerTrust entry) =>
            string.Equals(FingerprintHex, entry.FingerprintHex, StringComparison.OrdinalIgnoreCase)
            && _hostName == (entry.HostName ?? "")
            && _name == ShownName(entry.Name, _hostName)
            && PairedUtc == (entry.PairedUtc ?? "")
            && GamepadOnly == entry.GamepadOnly
            && _allowRemoteAssignments == entry.AllowRemoteAssignments;

        private bool _isOnline;
        public bool IsOnline
        {
            get => _isOnline;
            set { if (SetProperty(ref _isOnline, value)) { OnPropertyChanged(nameof(StateText)); OnPropertyChanged(nameof(CanConnect)); } }
        }

        /// <summary>The line under the name on the Remote Link page (#574):
        /// connected or offline, and gamepad only when this PC limited
        /// it.</summary>
        public string StateText
        {
            get
            {
                string state = IsOnline ? S.Instance.RemoteLink_Connected : S.Instance.RemoteLink_Offline;
                return GamepadOnly ? $"{state}  ·  {S.Instance.RemoteLink_GamepadOnlySuffix}" : state;
            }
        }

        /// <summary>The language changed: the two lines built from the string
        /// table read again.</summary>
        internal void RefreshText()
        {
            OnPropertyChanged(nameof(StateText));
            OnPropertyChanged(nameof(FingerprintDisplay));
        }

        public string FingerprintHex { get; }
        public string PairedUtc { get; }
        public bool GamepadOnly { get; }

        /// <summary>The start of its fingerprint, which names its Watch
        /// buttons.</summary>
        public string ShortId => FingerprintHex[..Math.Min(8, FingerprintHex.Length)];

        private bool _canWatch;
        /// <summary>It is connected and can show its screen here (Remote Play).
        /// Its Watch buttons are there then.</summary>
        public bool CanWatch
        {
            get => _canWatch;
            internal set => SetProperty(ref _canWatch, value);
        }

        /// <summary>Shows its screen in a window here.</summary>
        public RelayCommand WatchCommand { get; }

        public RelayCommand AssignmentsCommand { get; }
        private bool _allowRemoteAssignments;
        public bool AllowRemoteAssignments
        {
            get => _allowRemoteAssignments;
            set
            {
                if (SetProperty(ref _allowRemoteAssignments, value))
                    _onAssignmentPermission?.Invoke(FingerprintHex, value);
            }
        }

        /// <summary>Short, grouped fingerprint for display.</summary>
        public string FingerprintDisplay
        {
            get
            {
                string head = FingerprintHex.Length > 16 ? FingerprintHex.Substring(0, 16) : FingerprintHex;
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < head.Length; i++)
                {
                    if (i > 0 && i % 4 == 0) sb.Append(' ');
                    sb.Append(head[i]);
                }
                string fp = sb.ToString();
                return GamepadOnly ? $"{fp}  ·  {S.Instance.RemoteLink_GamepadOnlySuffix}" : fp;
            }
        }

        public RelayCommand RevokeCommand { get; }
    }
}
