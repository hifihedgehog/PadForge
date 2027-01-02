using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using PadForge.Engine;

namespace PadForge.Common.Input
{
    /// <summary>
    /// Keeps Windows' own force feedback driver on a virtual controller whose
    /// vendor and product id the maker's driver is registered for.
    ///
    /// <para>DirectInput picks the driver of a controller's forces by vendor
    /// and product id alone. It is the class OEMForceFeedback names under
    /// Joystick\OEM\VID_xxxx&amp;PID_xxxx, and Windows' own (pid.dll) only
    /// where that key is missing or names it. Logitech's software registers a
    /// class of its own for the G27. A virtual G27 with force feedback got
    /// that one, which speaks the real wheel's protocol, and no force of a
    /// game arrived. The G25 and the G29 worked on the same PC, since nothing
    /// was registered for them.</para>
    ///
    /// <para>The key that counts is that of the user at the desktop, as whom
    /// the games run. PadForge can run as someone else: on a standard account
    /// it starts with an administrator's password, and HKEY_CURRENT_USER is
    /// the administrator's then. DirectInput fills the key from the
    /// machine's at every open and leaves what is there already
    /// (CopyRegKeyToCurrentUser in dinput8.dll and dinput.dll). A complete key
    /// of the user's gives the virtual controller Windows' driver, and taking
    /// it away brings the maker's back at the next open. The machine's key is
    /// never written. The user's is volatile, so Windows drops it at sign-out
    /// even where PadForge was killed or the PC lost power.</para>
    ///
    /// <para>A real controller with the same ids goes by the same key, and
    /// its forces need the maker's driver. So the key is held only while no
    /// real one needs it: none is connected, or it is hidden from games and
    /// PadForge plays its forces past DirectInput, as it does on the wheels it
    /// has a writer for.</para>
    /// </summary>
    internal sealed class ForceDriverKeys
    {
        internal const string OemPath = @"System\CurrentControlSet\Control\MediaProperties\PrivateProperties\Joystick\OEM";
        internal const string ForceKey = "OEMForceFeedback";

        /// <summary>The user's own key while PadForge's stands in its place. DirectInput knows no such name.</summary>
        internal const string AsideKey = "OEMForceFeedback.PadForge";

        /// <summary>The value that marks the key PadForge wrote.</summary>
        internal const string OursValue = "WrittenByPadForge";

        /// <summary>The class of pid.dll, which takes a game's forces to the controller as HID PID reports.</summary>
        internal const string WindowsClass = "{EEC6993A-B3FD-11D2-A916-00C04FB98638}";

        /// <summary>How often <see cref="Look"/> asks whether a real controller came, went or was hidden.</summary>
        internal const long LookEveryMs = 1000;

        private const int FileNotFound = 2;

        /// <summary>The DirectInput version pid.dll writes as CreatedBy. With any
        /// other value it takes the list of effects for an old one and deletes
        /// it first. Windows refuses that, since the key has keys under it, and
        /// the game gets "access denied" instead of its force.</summary>
        private static readonly byte[] s_createdBy = Dwords(0x0800);

        /// <summary>DIFFDEVICEATTRIBUTES as pid.dll writes it: no flags, one second for each time resolution.</summary>
        private static readonly byte[] s_deviceAttributes = Dwords(0, 1_000_000, 1_000_000);

        /// <summary>The effects of the force feedback block as pid.dll writes
        /// them: its usage is the id an effect is made by, so one left out
        /// here would keep the maker's id and fail.</summary>
        internal static readonly (string Guid, string Name, uint Id, uint Type, uint Parameters)[] Effects =
        {
            ("{13541C20-8E33-11D0-9AD0-00A0C9A06E35}", "GUID_ConstantForce", 0x000F0026, 0x8601, 0x3FD),
            ("{13541C21-8E33-11D0-9AD0-00A0C9A06E35}", "GUID_RampForce",     0x000F0027, 0x8602, 0x3FD),
            ("{13541C22-8E33-11D0-9AD0-00A0C9A06E35}", "GUID_Square",        0x000F0030, 0x8603, 0x3FD),
            ("{13541C23-8E33-11D0-9AD0-00A0C9A06E35}", "GUID_Sine",          0x000F0031, 0x8603, 0x3FD),
            ("{13541C24-8E33-11D0-9AD0-00A0C9A06E35}", "GUID_Triangle",      0x000F0032, 0x8603, 0x3FD),
            ("{13541C25-8E33-11D0-9AD0-00A0C9A06E35}", "GUID_SawtoothUp",    0x000F0033, 0x8603, 0x3FD),
            ("{13541C26-8E33-11D0-9AD0-00A0C9A06E35}", "GUID_SawtoothDown",  0x000F0034, 0x8603, 0x3FD),
            ("{13541C27-8E33-11D0-9AD0-00A0C9A06E35}", "GUID_Spring",        0x000F0040, 0xC804, 0x365),
            ("{13541C28-8E33-11D0-9AD0-00A0C9A06E35}", "GUID_Damper",        0x000F0041, 0xC804, 0x365),
            ("{13541C29-8E33-11D0-9AD0-00A0C9A06E35}", "GUID_Inertia",       0x000F0042, 0xC804, 0x365),
            ("{13541C2A-8E33-11D0-9AD0-00A0C9A06E35}", "GUID_Friction",      0x000F0043, 0xC804, 0x365),
        };

        /// <summary>The one the app uses. It writes nothing until a virtual controller holds it.</summary>
        internal static readonly ForceDriverKeys Current = new(Peripherals.WindowsLightingState.ShellUserSid, Registry.Users,
            Registry.CurrentUser, Registry.LocalMachine, RealOneNeedsIt);

        private readonly Func<string> _shellUserSid;
        private readonly RegistryKey _users, _machine;
        private RegistryKey _user;
        private bool _isTheDesktops;
        private readonly Func<ushort, ushort, bool?> _realOneNeedsIt;
        private readonly object _gate = new();
        private readonly Dictionary<object, uint> _holders = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<uint> _written = new(), _refused = new();
        private int _held, _looking;
        private long _nextLookMs;

        /// <param name="shellUserSid">The SID of the user at the desktop, null
        /// while Windows shows none.</param>
        /// <param name="users">The hives of all users, HKEY_USERS.</param>
        /// <param name="own">The hive of the account PadForge runs as,
        /// HKEY_CURRENT_USER.</param>
        /// <param name="machine">The hive of the machine, only read.</param>
        /// <param name="realOneNeedsIt">Whether a real controller with these
        /// ids needs its maker's driver. Null where that cannot be told now,
        /// and then the key stays as it is.</param>
        internal ForceDriverKeys(Func<string> shellUserSid, RegistryKey users, RegistryKey own, RegistryKey machine,
            Func<ushort, ushort, bool?> realOneNeedsIt)
        {
            _shellUserSid = shellUserSid;
            _users = users;
            _user = own;
            _machine = machine;
            _realOneNeedsIt = realOneNeedsIt;
        }

        /// <summary>A virtual controller with force feedback and these ids is
        /// about to be made. Called before its device exists, since a game
        /// can open it the moment it does.</summary>
        internal void Hold(object owner, ushort vendorId, ushort productId)
        {
            if (owner == null) return;
            uint ids = ((uint)vendorId << 16) | productId;
            bool? needed = _realOneNeedsIt(vendorId, productId);
            lock (_gate)
            {
                _holders[owner] = ids;
                Volatile.Write(ref _held, _holders.Count);
                if (needed != null) Settle(ids, needed.Value);
            }
        }

        /// <summary>The virtual controller is gone. The key goes with the last one of its ids.</summary>
        internal void Drop(object owner)
        {
            if (owner == null) return;
            lock (_gate)
            {
                if (!_holders.Remove(owner, out uint ids)) return;
                Volatile.Write(ref _held, _holders.Count);
                if (!_holders.ContainsValue(ids)) Settle(ids, needed: true);
            }
        }

        /// <summary>Takes every key away, for a crash and an exit past the
        /// window's close. The virtual controllers end with the process.</summary>
        internal void LetGo()
        {
            if (!Monitor.TryEnter(_gate, 250)) return;
            try
            {
                _holders.Clear();
                Volatile.Write(ref _held, 0);
                foreach (uint ids in _written.ToArray()) Settle(ids, needed: true);
            }
            finally { Monitor.Exit(_gate); }
        }

        /// <summary>Follows a real controller that was connected, hidden or
        /// shown since. Called every polling pass. It costs one read while no
        /// virtual controller with force feedback is on, and starts one
        /// <see cref="LookNow"/> a second on another thread otherwise, since
        /// that asks HidHide's driver.</summary>
        internal void Look(long nowMs)
        {
            if (Volatile.Read(ref _held) == 0 || nowMs < Volatile.Read(ref _nextLookMs)
                || Interlocked.Exchange(ref _looking, 1) != 0) return;
            Volatile.Write(ref _nextLookMs, nowMs + LookEveryMs);
            System.Threading.Tasks.Task.Run(() =>
            {
                try { LookNow(); }
                catch (Exception ex) { SdlDiagLog.WriteLine($"FFDRIVER the look at the real controllers failed ({ex.Message})"); }
                finally { Volatile.Write(ref _looking, 0); }
            });
        }

        internal void LookNow()
        {
            uint[] all;
            lock (_gate) all = _holders.Values.Distinct().ToArray();
            foreach (uint ids in all)
            {
                bool? needed = _realOneNeedsIt((ushort)(ids >> 16), (ushort)ids);
                lock (_gate)
                    if (needed != null && _holders.ContainsValue(ids)) Settle(ids, needed.Value);
            }
        }

        /// <summary>Takes away what a run that ended without its cleanup left
        /// in the user's hive. Called at the start, before any virtual
        /// controller is made.</summary>
        internal int TakeAwayLeftovers()
        {
            int taken = 0;
            lock (_gate)
            {
                FindUser();
                using RegistryKey oem = _user.OpenSubKey(OemPath);
                if (oem == null) return 0;
                foreach (string name in oem.GetSubKeyNames())
                {
                    try
                    {
                        using (RegistryKey type = oem.OpenSubKey(name))
                        using (RegistryKey force = type?.OpenSubKey(ForceKey))
                        using (RegistryKey aside = type?.OpenSubKey(AsideKey))
                            if (aside == null && force?.GetValue(OursValue) == null) continue;
                        if (_written.Any(ids => string.Equals(TypeName(ids), name, StringComparison.OrdinalIgnoreCase))) continue;
                        TakeAway(name);
                        taken++;
                    }
                    catch (Exception ex) when (IsRegistryRefusal(ex))
                    {
                        SdlDiagLog.WriteLine($"FFDRIVER {name}: a leftover key could not be taken away ({ex.Message})");
                    }
                }
            }
            return taken;
        }

        /// <summary>Takes the hive of the user at the desktop. Without a
        /// desktop, or with its user's hive not loaded, it stays at PadForge's
        /// own and is asked again the next time. Windows starts PadForge in
        /// the session of the user who turned that on, where both are one. A
        /// key goes from the hive it was written to, so nothing changes while
        /// one stands.</summary>
        private void FindUser()
        {
            if (_isTheDesktops || _written.Count > 0) return;
            if (_shellUserSid() is not { } sid || _users.OpenSubKey(sid, writable: true) is not { } hive) return;
            (_user, _isTheDesktops) = (hive, true);
        }

        private void Settle(uint ids, bool needed)
        {
            if (!needed == _written.Contains(ids)) return;
            string name = TypeName(ids);
            try
            {
                if (needed)
                {
                    TakeAway(name);
                    _written.Remove(ids);
                    SdlDiagLog.WriteLine($"FFDRIVER {name}: the maker's driver is back");
                }
                else if (Write(name, out string makers))
                {
                    _written.Add(ids);
                    SdlDiagLog.WriteLine($"FFDRIVER {name}: Windows' own driver instead of {makers} while the virtual controller is on");
                }
                _refused.Remove(ids);
            }
            catch (Exception ex) when (IsRegistryRefusal(ex))
            {
                // The controller works without the key, as before, with its
                // forces at the maker's driver. The next look tries again.
                if (_refused.Add(ids))
                    SdlDiagLog.WriteLine($"FFDRIVER {name}: the key could not be {(needed ? "taken away" : "written")} ({ex.Message})");
                if (needed) return;
                // DirectInput would fill what is missing in a key cut short from the maker's.
                try { TakeAway(name); }
                catch (Exception again) when (IsRegistryRefusal(again)) { /* TakeAwayLeftovers does at the next start */ }
            }
        }

        /// <summary>Puts Windows' class and effects into the user's hive. False
        /// where DirectInput takes Windows' driver anyway.</summary>
        private bool Write(string name, out string makers)
        {
            FindUser();
            string path = OemPath + "\\" + name;
            string user = ClassOf(_user, path), machine = ClassOf(_machine, path);
            makers = IsAnothers(user) ? user : machine;
            if (!IsAnothers(makers)) return false;

            using RegistryKey type = _user.CreateSubKey(path);
            SetAside(type);
            using RegistryKey force = type.CreateSubKey(ForceKey, true, RegistryOptions.Volatile);
            force.SetValue(OursValue, 1, RegistryValueKind.DWord);
            force.SetValue("CreatedBy", s_createdBy, RegistryValueKind.Binary);
            force.SetValue("Attributes", s_deviceAttributes, RegistryValueKind.Binary);
            foreach (var effect in Effects)
            {
                using RegistryKey key = force.CreateSubKey(@"Effects\" + effect.Guid, true, RegistryOptions.Volatile);
                key.SetValue(null, effect.Name);
                key.SetValue("Attributes", Dwords(effect.Id, effect.Type, effect.Parameters, effect.Parameters, 0x20), RegistryValueKind.Binary);
            }
            force.SetValue("CLSID", WindowsClass);
            return true;
        }

        private static void SetAside(RegistryKey type)
        {
            using (RegistryKey old = type.OpenSubKey(ForceKey))
            {
                if (old == null) return;
                if (old.GetValue(OursValue) == null)
                {
                    old.Dispose();
                    type.DeleteSubKeyTree(AsideKey, false);
                    Rename(type, ForceKey, AsideKey);
                    return;
                }
            }
            type.DeleteSubKeyTree(ForceKey, false);
        }

        /// <summary>Takes PadForge's key out of the user's hive and puts the
        /// user's own back. A driver another program registered meanwhile
        /// stays.</summary>
        private void TakeAway(string name)
        {
            string path = OemPath + "\\" + name;
            using (RegistryKey type = _user.OpenSubKey(path, writable: true))
            {
                if (type == null) return;
                bool ours = false, there;
                using (RegistryKey force = type.OpenSubKey(ForceKey, writable: true))
                {
                    there = force != null;
                    if (force?.GetValue(OursValue) != null)
                    {
                        ours = !IsAnothers(force.GetValue("CLSID") as string);
                        if (!ours) force.DeleteValue(OursValue, false);
                    }
                }
                if (ours) type.DeleteSubKeyTree(ForceKey, false);

                string aside = null;
                bool kept;
                using (RegistryKey own = type.OpenSubKey(AsideKey))
                {
                    kept = own != null;
                    aside = own?.GetValue("CLSID") as string;
                }
                if (kept)
                {
                    // Windows' class over a maker's is what a virtual
                    // controller left there before the maker's driver was
                    // installed. It keeps a real wheel from its driver.
                    bool stale = !IsAnothers(aside) && IsAnothers(ClassOf(_machine, path));
                    if (stale || there && !ours) type.DeleteSubKeyTree(AsideKey, false);
                    else Rename(type, AsideKey, ForceKey);
                }
                if (type.SubKeyCount > 0 || type.ValueCount > 0) return;
            }
            _user.DeleteSubKey(path, false);
        }

        /// <summary>Whether a connected controller with these ids needs its
        /// maker's driver. Games do where HidHide does not hide it from them,
        /// and PadForge does where it has no writer of its own for its forces.
        /// Null while HidHide does not say what it hides.</summary>
        private static bool? RealOneNeedsIt(ushort vendorId, ushort productId)
        {
            var devices = SettingsManager.UserDevices;
            if (devices == null) return false;
            var real = new List<string>();
            lock (devices.SyncRoot)
                foreach (var ud in devices.Items)
                {
                    if (ud == null || !ud.IsOnline || ud.VendorId != vendorId || ud.ProdId != productId
                        || string.IsNullOrEmpty(ud.DevicePath)) continue;
                    // A controller of another PC or of a program has no device here that takes a driver.
                    string id = HidHideController.DevicePathToInstanceId(ud.DevicePath);
                    if (!HidHideController.IsDeviceNodeId(id)) continue;
                    if (!InputManager.HasOwnForceWriter(ud)) return true;
                    real.Add(id);
                }
            if (real.Count == 0) return false;
            if (!TryGetHidden(out var hidden)) return null;
            return real.Any(id => !hidden.Contains(id) && !HidHideController.ChainInstanceIds(id).Any(hidden.Contains));
        }

        /// <summary>What HidHide hides now, nothing where it is not installed.
        /// False where it is and does not answer, since its control device
        /// opens for one program at a time.</summary>
        private static bool TryGetHidden(out HashSet<string> hidden)
        {
            hidden = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!HidHideController.TryProbe(out int error)) return error == FileNotFound;
            if (!HidHideController.TryGetActive(out bool active)) return false;
            if (!active) return true;
            var list = HidHideController.GetBlacklist();
            if (list == null) return false;
            hidden.UnionWith(list);
            return true;
        }

        internal static string TypeName(uint ids)
            => string.Create(CultureInfo.InvariantCulture, $"VID_{ids >> 16:X4}&PID_{(ushort)ids:X4}");

        private static string ClassOf(RegistryKey hive, string typePath)
        {
            using RegistryKey force = hive.OpenSubKey(typePath + "\\" + ForceKey);
            return force?.GetValue("CLSID") as string;
        }

        private static bool IsAnothers(string driverClass)
            => !string.IsNullOrWhiteSpace(driverClass) && !string.Equals(driverClass.Trim(), WindowsClass, StringComparison.OrdinalIgnoreCase);

        private static bool IsRegistryRefusal(Exception ex)
            => ex is SecurityException or UnauthorizedAccessException or IOException or Win32Exception or ObjectDisposedException;

        private static byte[] Dwords(params uint[] values)
        {
            var bytes = new byte[values.Length * 4];
            Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
            return bytes;
        }

        private static void Rename(RegistryKey parent, string from, string to)
        {
            int error = RegRenameKey(parent.Handle, from, to);
            if (error != 0) throw new Win32Exception(error);
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern int RegRenameKey(SafeRegistryHandle key, string subKeyName, string newKeyName);
    }
}
