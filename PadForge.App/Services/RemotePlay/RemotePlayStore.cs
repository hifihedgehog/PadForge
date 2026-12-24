using System;
using System.Collections.Generic;
using System.Linq;
using PadForge.Engine.Privacy;
using PadForge.Services.Automation.Web;

namespace PadForge.Services.RemotePlay
{
    /// <summary>A device the user answered for, as the app holds it. A
    /// browser has a key's hash, a linked PC its fingerprint. Its ID also
    /// names its pad, so a phone keeps its controller whatever page or tab it
    /// opens.</summary>
    /// <param name="Input">Whether it may also control this PC, with touch,
    /// mouse and keyboard.</param>
    internal sealed record RemotePlayDevice(string Id, string Name, string KeyHash, string Peer,
        RemotePlayPermission Permission, DateTimeOffset Added, DateTimeOffset? LastWatched, RemotePlayView View, bool Input = false);

    /// <summary>
    /// The devices that may watch this PC, may ask to, or may not, kept in
    /// PadForge.xml. A device is here only after the user answered for it.
    /// <see cref="RemotePlaySessions"/> decides by it, and makes every change
    /// that a running picture has to follow.
    /// </summary>
    internal sealed class RemotePlayStore
    {
        /// <summary>The most devices kept. A new one past it takes the place
        /// of the one that has asked each time and was gone the
        /// longest.</summary>
        internal const int MostDevices = 32;

        private readonly object _sync = new object();
        private readonly List<RemotePlayDevice> _devices = new();
        private readonly TimeProvider _time;

        internal RemotePlayStore(TimeProvider time = null)
        {
            _time = time ?? TimeProvider.System;
        }

        /// <summary>Raised when the list changes, which PadForge.xml
        /// keeps.</summary>
        internal event EventHandler Changed;

        /// <summary>Raised when the list was read anew, from PadForge.xml or
        /// empty.</summary>
        internal event EventHandler Loaded;

        internal IReadOnlyList<RemotePlayDevice> Devices { get { lock (_sync) return _devices.ToArray(); } }

        internal void Load(RemotePlayDeviceData[] data)
        {
            lock (_sync)
            {
                _devices.Clear();
                foreach (var d in data ?? Array.Empty<RemotePlayDeviceData>())
                {
                    if (_devices.Count >= MostDevices) break;
                    if (string.IsNullOrEmpty(d?.Id) || _devices.Exists(k => k.Id == d.Id)) continue;
                    string hash = IsHash(d.KeyHash) ? d.KeyHash : null;
                    string peer = string.IsNullOrWhiteSpace(d.Peer) ? null : d.Peer.Trim();
                    if ((hash == null) == (peer == null)) continue;
                    _devices.Add(new RemotePlayDevice(d.Id, WebAnswer.CleanName(d.Name), hash, peer,
                        Enum.IsDefined(d.Permission) ? d.Permission : RemotePlayPermission.Ask,
                        Utc(d.Added), d.LastWatched == default ? null : Utc(d.LastWatched),
                        (d.View ?? new RemotePlayView()).Normalize(), d.Input));
                }
            }
            Loaded?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>What goes into PadForge.xml, or null when there is no
        /// device.</summary>
        internal RemotePlayDeviceData[] Save()
        {
            lock (_sync)
            {
                if (_devices.Count == 0) return null;
                return _devices.Select(d => new RemotePlayDeviceData
                {
                    Id = d.Id, Name = d.Name, KeyHash = d.KeyHash, Peer = d.Peer, Permission = d.Permission, Input = d.Input,
                    Added = d.Added.UtcDateTime, LastWatched = d.LastWatched?.UtcDateTime ?? default, View = d.View.Clone(),
                }).ToArray();
            }
        }

        /// <summary>The device a browser's key or a linked PC's fingerprint
        /// names, or null. Every kept hash is compared in fixed
        /// time.</summary>
        internal RemotePlayDevice Find(string key, string peer)
        {
            RemotePlayDevice found = null;
            lock (_sync)
                foreach (var d in _devices)
                    if (d.KeyHash != null ? WebSecrets.Matches(key, d.KeyHash)
                        : peer != null && string.Equals(d.Peer, peer, StringComparison.OrdinalIgnoreCase))
                        found = d;
            return found;
        }

        /// <summary>Keeps the user's answer for a device, in the entry it has
        /// or a new one. Null for a device with neither a key nor a
        /// fingerprint, which cannot be known again, and for a new one while the
        /// list is full of devices the user decided for.</summary>
        /// <param name="permission">What it may do from now on, or null to
        /// leave that as it is: a new entry then asks each time.</param>
        /// <param name="input">Whether it may control this PC, or null to leave
        /// that as it is: a new entry then may not.</param>
        internal RemotePlayDevice Keep(string key, string peer, string name, RemotePlayPermission? permission, RemotePlayView view, bool? input = null)
        {
            if (string.IsNullOrEmpty(key) && string.IsNullOrEmpty(peer)) return null;
            RemotePlayDevice kept;
            lock (_sync)
            {
                kept = Find(key, peer);
                if (kept != null)
                {
                    var next = kept with { Permission = permission ?? kept.Permission, Input = input ?? kept.Input };
                    if (next == kept) return kept;
                    _devices[_devices.IndexOf(kept)] = next;
                    kept = next;
                }
                else
                {
                    if (_devices.Count >= MostDevices && !DropOldest()) return null;
                    bool browser = !string.IsNullOrEmpty(key);
                    kept = new RemotePlayDevice(WebSecrets.New(9), WebAnswer.CleanName(name),
                        browser ? WebSecrets.Hash(key) : null, browser ? null : peer,
                        permission ?? RemotePlayPermission.Ask, _time.GetUtcNow(), null, (view ?? new RemotePlayView()).Clone().Normalize(), input ?? false);
                    _devices.Add(kept);
                }
            }
            Changed?.Invoke(this, EventArgs.Empty);
            return kept;
        }

        internal bool SetPermission(string id, RemotePlayPermission permission)
            => Set(id, d => d.Permission == permission ? d : d with { Permission = permission });

        internal bool SetInput(string id, bool on)
            => Set(id, d => d.Input == on ? d : d with { Input = on });

        internal bool SetName(string id, string name)
            => Set(id, d => d.Name == name ? d : d with { Name = name });

        internal bool SetView(string id, RemotePlayView view)
            => Set(id, d => d with { View = view.Clone().Normalize() });

        /// <summary>Notes that a device's picture started.</summary>
        internal bool Watched(string id) => Set(id, d => d with { LastWatched = _time.GetUtcNow() });

        internal bool Remove(string id)
        {
            bool removed;
            lock (_sync) removed = _devices.RemoveAll(d => d.Id == id) > 0;
            if (removed) Changed?.Invoke(this, EventArgs.Empty);
            return removed;
        }

        /// <summary>The values a read and a recording must never carry: each
        /// device's key hash or fingerprint, and its name.</summary>
        internal void PrivateValues(List<(PrivateKind Kind, string Value)> into)
        {
            lock (_sync)
                foreach (var d in _devices)
                {
                    into.Add(d.KeyHash != null ? (PrivateKind.Key, d.KeyHash) : (PrivateKind.Peer, d.Peer));
                    into.Add((PrivateKind.DeviceName, d.Name));
                }
        }

        private bool Set(string id, Func<RemotePlayDevice, RemotePlayDevice> change)
        {
            lock (_sync)
            {
                int i = _devices.FindIndex(d => d.Id == id);
                if (i < 0) return false;
                var next = change(_devices[i]);
                if (ReferenceEquals(next, _devices[i])) return true;
                _devices[i] = next;
            }
            Changed?.Invoke(this, EventArgs.Empty);
            return true;
        }

        /// <summary>Makes room. A device the user decided for, always or
        /// never, stays.</summary>
        private bool DropOldest()
        {
            var oldest = _devices.Where(d => d.Permission == RemotePlayPermission.Ask)
                .OrderBy(d => d.LastWatched ?? d.Added).FirstOrDefault();
            return oldest != null && _devices.Remove(oldest);
        }

        private static DateTimeOffset Utc(DateTime when)
            => when == default ? DateTimeOffset.MinValue : new DateTimeOffset(DateTime.SpecifyKind(when, DateTimeKind.Utc));

        private static bool IsHash(string hash)
        {
            if (hash?.Length != 64) return false;
            foreach (char c in hash)
                if (!(c is >= '0' and <= '9' or >= 'a' and <= 'f')) return false;
            return true;
        }
    }
}
