using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace PadForge.Common.Input.Peripherals
{
    /// <summary>
    /// Whether Windows Dynamic Lighting lights a HID LampArray collection
    /// (#494). While it does, Windows repaints the device, so a direct
    /// path to it is closed: the LampArray worker stands down, and the
    /// linker withdraws a Logitech device's HID++ lighting path too
    /// (<see cref="PeripheralLinker.ChooseLighting"/>).
    ///
    /// <para>Windows keeps the switches in the registry, under
    /// Software\Microsoft\Lighting of the signed-in user: one value,
    /// AmbientLightingEnabled, for every device, and one of the same name
    /// under Devices\&lt;interface path&gt; for a device the user set on its
    /// own. Both names were read on the bench and are strings in
    /// Windows.Devices.Lights.dll and SettingsHandlers_Lighting.dll. The
    /// device's value decides where it is there, since "those settings
    /// override the global settings for that specific device" (Microsoft
    /// Support, Control Dynamic Lighting Devices in Windows). A device with
    /// no value follows the global one, and Windows turns Dynamic Lighting
    /// on by itself (ASUS FAQ 1051416: from build 22621.2361 "Windows
    /// enables the Dynamic Lighting automatically"), so a switch nobody
    /// touched reads as on. Each doubt is settled toward lit: standing down
    /// for nothing costs a color, and writing beside Windows makes two
    /// writers fight over the device.</para>
    ///
    /// <para>On a Windows without the controller that lights devices in
    /// the background nothing does, and the path is open: before build
    /// 22621, or with no SettingsHandlers_Lighting.dll.</para>
    ///
    /// <para>The app runs elevated. When a standard user elevates with
    /// another account's credentials, HKEY_CURRENT_USER is that account's
    /// hive and holds the wrong switches. The switches that count are the
    /// ones of the user whose desktop this is, so the user is taken from
    /// the token of the shell's process and the key is opened under that
    /// user's SID in HKEY_USERS. With no shell window, the process's own
    /// hive is read. The values are read and never written: writing one
    /// would take a device from Windows without the user's hand, in a
    /// store Microsoft documents only through Settings.</para>
    /// </summary>
    internal sealed class WindowsLightingState
    {
        internal const string LightingKey = @"Software\Microsoft\Lighting";
        internal const string DevicesKey = "Devices";
        internal const string EnabledValue = "AmbientLightingEnabled";

        /// <summary>The first Windows 11 build with Dynamic Lighting, and
        /// the Settings handler that comes with it.</summary>
        internal const int FirstBuild = 22621;
        internal const string SettingsHandler = "SettingsHandlers_Lighting.dll";

        private static readonly Lazy<bool> s_hasController = new(() =>
        {
            try
            {
                return Environment.OSVersion.Version.Build >= FirstBuild
                       && File.Exists(Path.Combine(Environment.SystemDirectory, SettingsHandler));
            }
            catch
            {
                return true;
            }
        });

        private readonly Func<bool> _hasController;
        private readonly Func<string, int?> _read;

        public WindowsLightingState()
            : this(null, null) { }

        /// <summary>Test seam: whether this Windows lights devices in the
        /// background at all, and the read of AmbientLightingEnabled under
        /// the shell user's lighting key, for every device when handed
        /// null and else for the device whose key name it is handed. A
        /// value that is not there answers null.</summary>
        internal WindowsLightingState(Func<bool> hasController, Func<string, int?> read)
        {
            _hasController = hasController ?? (() => s_hasController.Value);
            _read = read ?? ReadShellUser;
        }

        /// <summary>Whether Windows lights the collection at this interface
        /// path now. Read from the registry on every call.</summary>
        public bool Lights(string interfacePath)
        {
            try
            {
                if (!_hasController()) return false;
                string key = DeviceKey(interfacePath);
                int? device = key == null ? null : _read(key);
                // The global value is read only for a device with none of
                // its own.
                return Lit(true, device.HasValue ? null : _read(null), device);
            }
            catch
            {
                return true;
            }
        }

        /// <summary>The rule: the device's own switch where it has one,
        /// else the global one, else on.</summary>
        internal static bool Lit(bool hasController, int? global, int? device)
        {
            if (!hasController) return false;
            if (device.HasValue) return device.Value != 0;
            return !global.HasValue || global.Value != 0;
        }

        /// <summary>The name of a collection's key under Devices: its
        /// interface path without the leading "\\?\". The registry compares
        /// key names without regard to case, so the path is used as it
        /// comes. Null for a path that is no interface path.</summary>
        internal static string DeviceKey(string interfacePath)
        {
            if (string.IsNullOrEmpty(interfacePath)) return null;
            string key = interfacePath.StartsWith(@"\\?\", StringComparison.Ordinal)
                         || interfacePath.StartsWith(@"\\.\", StringComparison.Ordinal)
                ? interfacePath.Substring(4)
                : interfacePath;
            // A key name holds no backslash. An interface path has none
            // past its prefix.
            return key.Length == 0 || key.Contains('\\') ? null : key;
        }

        /// <summary>AmbientLightingEnabled under the lighting key of the
        /// user whose desktop this is: the global value for null, else the
        /// value of the device with that key name. Null when the key or
        /// the value is not there, or holds no number.</summary>
        internal static int? ReadShellUser(string deviceKey)
            => ReadFor(ShellUserSid(), deviceKey, ReadHive);

        /// <summary>One read of AmbientLightingEnabled in one user's hive:
        /// the user's SID, or null for the hive of the account this process
        /// runs as, and the key under it. <c>HiveThere</c> is false when no
        /// hive of that SID is loaded. A value that is not there is
        /// null.</summary>
        internal delegate (bool HiveThere, int? Value) HiveRead(string sid, string subKey);

        /// <summary>
        /// Whose hive answers, apart from the registry behind it. The
        /// shell user's does where there is a shell and that user's hive
        /// is loaded, and what it holds stands, a value that is not there
        /// included: the other account's value says nothing about this
        /// desktop. With no shell, or no hive loaded for its user, the
        /// process's own hive is read.
        /// </summary>
        internal static int? ReadFor(string shellSid, string deviceKey, HiveRead read)
        {
            string subKey = deviceKey == null ? LightingKey : LightingKey + @"\" + DevicesKey + @"\" + deviceKey;
            try
            {
                if (shellSid != null)
                {
                    var (hiveThere, value) = read(shellSid, subKey);
                    if (hiveThere) return value;
                }
                return read(null, subKey).Value;
            }
            catch
            {
                return null;
            }
        }

        private static (bool HiveThere, int? Value) ReadHive(string sid, string subKey)
        {
            if (sid == null)
            {
                using var own = Registry.CurrentUser.OpenSubKey(subKey);
                return (true, own?.GetValue(EnabledValue) is int ownValue ? ownValue : null);
            }
            using var hive = Registry.Users.OpenSubKey(sid);
            if (hive == null) return (false, null);
            using var key = hive.OpenSubKey(subKey);
            return (true, key?.GetValue(EnabledValue) is int value ? value : null);
        }

        /// <summary>The SID of the user the shell runs as, from the token
        /// of the process that owns the shell's window, or null when there
        /// is no shell window or its token cannot be read.</summary>
        internal static string ShellUserSid()
        {
            try
            {
                IntPtr shell = GetShellWindow();
                if (shell == IntPtr.Zero) return null;
                if (GetWindowThreadProcessId(shell, out uint processId) == 0 || processId == 0) return null;
                IntPtr process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
                if (process == IntPtr.Zero) return null;
                try
                {
                    if (!OpenProcessToken(process, TOKEN_QUERY, out IntPtr token)) return null;
                    try
                    {
                        return PadForge.Services.Automation.AutomationClientIdentity.ReadUser(token);
                    }
                    finally
                    {
                        CloseHandle(token);
                    }
                }
                finally
                {
                    CloseHandle(process);
                }
            }
            catch
            {
                return null;
            }
        }

        // winnt.h (Windows SDK 10.0.26100.0): the right to ask a process
        // for its token and no more, and the right to read a token.
        private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        private const uint TOKEN_QUERY = 0x0008;

        [DllImport("user32.dll")]
        private static extern IntPtr GetShellWindow();

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr OpenProcess(uint access, bool inheritHandle, uint processId);

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);
    }

    /// <summary>Says when Windows' lighting switches may have changed
    /// (<see cref="WindowsLightingWatch"/>). Called on the LampArray
    /// worker's thread only.</summary>
    internal interface ILightingWatch : IDisposable
    {
        /// <summary>Whether a watch stands, so a change is heard. False
        /// while nothing can be watched, when the caller reads the switches
        /// on its own clock.</summary>
        bool Watching { get; }

        /// <summary>True when the switches are to be read now: a change was
        /// heard since the last call, or, with <paramref name="retry"/> and
        /// no watch standing, a watch was tried. The watch is set again
        /// before this returns, so a change made during the read is heard
        /// too.</summary>
        bool TakeChange(bool retry);
    }

    /// <summary>
    /// A watch on the lighting key of the user whose desktop this is
    /// (<see cref="WindowsLightingState.ShellUserSid"/>), with
    /// RegNotifyChangeKeyValue over the key and every key under it, for a
    /// key added or deleted and a value set, as
    /// <see cref="PadForge.Common.UninstallRegistry"/> watches its keys. A
    /// change wakes the worker through the action it was given. Where the
    /// lighting key is not there, its parent is watched for a key added
    /// right under it, and the lighting key is opened once one is. With no
    /// shell window, or with neither key open, nothing is watched. The
    /// keys are opened for reading and nothing is written.
    /// </summary>
    internal sealed class WindowsLightingWatch : ILightingWatch
    {
        internal const string ParentKey = @"Software\Microsoft";

        // winreg.h (Windows SDK 10.0.26100.0).
        private const int REG_NOTIFY_CHANGE_NAME = 0x1;
        private const int REG_NOTIFY_CHANGE_LAST_SET = 0x4;
        private const int REG_NOTIFY_THREAD_AGNOSTIC = 0x10000000;

        [DllImport("advapi32.dll")]
        private static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key, bool watchSubtree,
            int notifyFilter, SafeWaitHandle changed, bool asynchronous);

        private readonly Action _changed;
        private readonly Func<string, RegistryKey> _open;
        private readonly AutoResetEvent _signal = new(false);
        private RegisteredWaitHandle _wait;
        private RegistryKey _key;
        private bool _onParent;
        private int _heard;

        public WindowsLightingWatch(Action changed)
            : this(changed, null) { }

        /// <summary>Test seam: the opener of a key under the user's hive by
        /// its path, null for a key that is not there.</summary>
        internal WindowsLightingWatch(Action changed, Func<string, RegistryKey> open)
        {
            _changed = changed;
            _open = open ?? OpenShellUser;
        }

        public bool Watching => _key != null;

        /// <summary>Whether the watch stands on the parent key, waiting for
        /// the lighting key to appear.</summary>
        internal bool OnParent => _onParent;

        public bool TakeChange(bool retry)
        {
            if (_key == null)
            {
                if (!retry) return false;
                Open();
                return true;
            }
            if (Interlocked.Exchange(ref _heard, 0) == 0) return false;
            if (_onParent)
            {
                // A key came or went under the parent: the lighting key may
                // be there now.
                Close();
                Open();
            }
            else if (!Arm())
            {
                // The lighting key was deleted. The switches are read on the
                // clock until a watch stands again.
                Close();
            }
            return true;
        }

        private void Open()
        {
            Interlocked.Exchange(ref _heard, 0);
            try
            {
                _key = _open(WindowsLightingState.LightingKey);
                if (_key == null)
                {
                    _key = _open(ParentKey);
                    _onParent = _key != null;
                }
                if (_key == null) return;
                _wait ??= ThreadPool.RegisterWaitForSingleObject(_signal, (_, _) => Heard(), null, Timeout.Infinite, executeOnlyOnce: false);
                if (!Arm()) Close();
            }
            catch
            {
                Close();
            }
        }

        private void Heard()
        {
            Interlocked.Exchange(ref _heard, 1);
            try { _changed?.Invoke(); } catch { }
        }

        private bool Arm()
        {
            try
            {
                int filter = _onParent
                    ? REG_NOTIFY_CHANGE_NAME | REG_NOTIFY_THREAD_AGNOSTIC
                    : REG_NOTIFY_CHANGE_NAME | REG_NOTIFY_CHANGE_LAST_SET | REG_NOTIFY_THREAD_AGNOSTIC;
                return RegNotifyChangeKeyValue(_key.Handle, !_onParent, filter, _signal.SafeWaitHandle, true) == 0;
            }
            catch
            {
                return false;
            }
        }

        private void Close()
        {
            try { _key?.Dispose(); } catch { }
            _key = null;
            _onParent = false;
        }

        public void Dispose()
        {
            try { _wait?.Unregister(null); } catch { }
            _wait = null;
            Close();
            _signal.Dispose();
        }

        /// <summary>A key under the hive of the user whose desktop this is,
        /// opened for reading. Null with no shell window, or when the key or
        /// that user's hive is not there.</summary>
        private static RegistryKey OpenShellUser(string path)
        {
            string sid = WindowsLightingState.ShellUserSid();
            if (sid == null) return null;
            return Registry.Users.OpenSubKey(sid + @"\" + path);
        }
    }
}
