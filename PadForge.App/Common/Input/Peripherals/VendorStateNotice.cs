using System;
using System.Collections.Generic;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace PadForge.Common.Input.Peripherals
{
    /// <summary>
    /// Says when anything the presence read looks at may have changed
    /// (<see cref="PeripheralPresence.ReadInstalled"/> and
    /// <see cref="VendorProgramWatch"/>), so the link host reads the presence
    /// then and sleeps otherwise, and every reader of the vendor rows and of
    /// the links sees them as soon as at a read every 5 s.
    ///
    /// <para>What the read looks at, and the notice for each:</para>
    /// <list type="bullet">
    /// <item>HKLM's Uninstall keys, both views (SteelSeries GG's entry, and
    /// every installer's): a registry watch on each, subtree.</item>
    /// <item>HKLM\SOFTWARE's own subkeys (Razer Chroma SDK, InterHaptics,
    /// Razer): a watch on their names, a watch on the names under
    /// InterHaptics and Razer while they exist, and one on each key Sensa's
    /// InstallDir is read from (InterHaptics\Razer, Razer\InterHaptics)
    /// while it exists.</item>
    /// <item>COM registrations under Classes\CLSID, HKLM both views and HKCU
    /// both views: a watch on each CLSID key's names, and one on each of the
    /// two classes the read opens under it (the LED SDK's, whose
    /// ServerBinary names its engine, and Aura's), subtree, while it
    /// exists.</item>
    /// <item>The services key: a watch on its names, and one on MSI's
    /// Mystic_Light_Service key (its ImagePath) while it exists.</item>
    /// <item>HKLM's Run key (iCUE 5's value): a watch on its values.</item>
    /// <item>Files and folders (System32's RzChromaSDK64.dll, Program
    /// Files\SteelSeries\GG, iCUE's iCUE.exe, the LED SDK engine the
    /// ServerBinary value names, Sensa's RzInterHaptics.dll in its
    /// InstallDir): a FileSystemWatcher on the deepest folder of each path
    /// that exists, for the next name on the path, planned again after
    /// every notice.</item>
    /// <item>Vendor programs starting and exiting: WMI's
    /// Win32_ProcessStartTrace and Win32_ProcessStopTrace, filtered on the
    /// vendor programs' image names (<see cref="ProcessQuery"/>).</item>
    /// </list>
    ///
    /// <para>A registry watch fires once per arming (RegNotifyChangeKeyValue),
    /// so each has its own handle and is armed again by
    /// <see cref="Fired"/>. The files and the processes share the last
    /// handle. A source that could not be watched, or a process trace that
    /// ended (<see cref="TracesStopped"/>), leaves <see cref="Complete"/>
    /// false, and the host then reads the presence every 5 s, as before it
    /// could sleep.</para>
    /// </summary>
    internal sealed class VendorStateNotice : IDisposable
    {
        /// <summary>Test seam: set by the test assembly for the life of its
        /// process. Nothing is watched and no WMI query is made. False in
        /// production, where nothing sets it.</summary>
        internal static bool OffLimitsForTest;

        private const int REG_NOTIFY_CHANGE_NAME = 0x1;
        private const int REG_NOTIFY_CHANGE_LAST_SET = 0x4;
        private const int REG_NOTIFY_THREAD_AGNOSTIC = 0x10000000;

        [DllImport("advapi32.dll")]
        private static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key, bool watchSubtree,
            int notifyFilter, SafeWaitHandle changed, bool asynchronous);

        private readonly record struct KeySpec(RegistryHive Hive, RegistryView View, string Path, bool Subtree, bool Optional);

        /// <summary>The classes the presence read opens under each CLSID key:
        /// the LED SDK's, whose ServerBinary subkey names its engine
        /// (<see cref="PadForge.Services.LogiLedEngineNative.ServerBinaryKey"/>),
        /// and Aura's (<see cref="AuraSdkNative.Registered"/>).</summary>
        internal static readonly string[] ClassKeys =
        {
            PadForge.Services.LogiLedEngineNative.ServerBinaryKey.Split('\\')[3],
            "{" + AuraSdkNative.AuraSdkClsid.ToString("D").ToUpperInvariant() + "}",
        };

        // A key whose other subkeys nothing reads (Services, CLSID, Razer,
        // InterHaptics) is watched for its names alone, and the key the read
        // opens under it on its own, while it exists: a subtree watch on
        // Services woke the link pass for every service's write.
        private static readonly KeySpec[] s_keys = Keys();

        private static KeySpec[] Keys()
        {
            var keys = new List<KeySpec>
            {
                new(RegistryHive.LocalMachine, RegistryView.Registry64, UninstallRegistry.UninstallPath, true, false),
                new(RegistryHive.LocalMachine, RegistryView.Registry32, UninstallRegistry.UninstallPath, true, false),
                new(RegistryHive.LocalMachine, RegistryView.Registry64, "SOFTWARE", false, false),
                new(RegistryHive.LocalMachine, RegistryView.Registry64, @"SYSTEM\CurrentControlSet\Services", false, false),
                new(RegistryHive.LocalMachine, RegistryView.Registry64, MysticLightNative.ServiceKey, false, true),
                new(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", false, false),
                new(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\InterHaptics", false, true),
                new(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Razer", false, true),
            };
            foreach (string runtimeKey in PadForge.Services.SensaHapticsService.RuntimeKeys)
                keys.Add(new(RegistryHive.LocalMachine, RegistryView.Registry64, runtimeKey, false, true));
            foreach (var (hive, clsid) in new[]
            {
                (RegistryHive.LocalMachine, @"SOFTWARE\Classes\CLSID"),
                (RegistryHive.CurrentUser, @"Software\Classes\CLSID"),
            })
            {
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    keys.Add(new(hive, view, clsid, false, hive == RegistryHive.CurrentUser));
                    foreach (string classKey in ClassKeys)
                        keys.Add(new(hive, view, clsid + "\\" + classKey, true, true));
                }
            }
            return keys.ToArray();
        }

        private readonly RegistryKey[] _keys = new RegistryKey[s_keys.Length];
        private readonly bool[] _armed = new bool[s_keys.Length];
        private readonly AutoResetEvent[] _handles;
        private readonly AutoResetEvent _other = new(false);
        private readonly object _gate = new();
        private readonly List<FileSystemWatcher> _files = new();
        private readonly List<ManagementEventWatcher> _processes = new();
        private bool _filesOk, _processesOk;
        // Set once a process trace has ended. Under _gate.
        private bool _tracesStopped;
        private int _disposed;

        private VendorStateNotice()
        {
            _handles = new AutoResetEvent[s_keys.Length + 1];
            for (int i = 0; i < s_keys.Length; i++) _handles[i] = new AutoResetEvent(false);
            _handles[s_keys.Length] = _other;
        }

        /// <summary>One handle per registry watch, then the files' and the
        /// processes' handle.</summary>
        internal WaitHandle[] Handles => _handles;

        /// <summary>Whether every source is watched: each registry key that
        /// exists, the files and the process traces.</summary>
        internal bool Complete
        {
            get
            {
                lock (_gate)
                {
                    if (!_filesOk || !_processesOk) return false;
                    for (int i = 0; i < s_keys.Length; i++)
                        if (!_armed[i] && !(s_keys[i].Optional && _keys[i] == null)) return false;
                    return true;
                }
            }
        }

        /// <summary>A notice of every source it could watch, or null in the
        /// test host.</summary>
        internal static VendorStateNotice Start()
        {
            if (OffLimitsForTest) return null;
            var notice = new VendorStateNotice();
            lock (notice._gate)
            {
                for (int i = 0; i < s_keys.Length; i++) notice.ArmLocked(i);
                notice.PlanFilesLocked();
            }
            // A WMI subscription can take a long time or never answer, as
            // the service is busy or refuses, so it starts on a worker and
            // the notice reads as incomplete, with the presence read on its
            // 5 s timer, until both traces run.
            System.Threading.Tasks.Task.Run(notice.StartProcesses);
            return notice;
        }

        /// <summary>The handle at <paramref name="index"/> fired: its
        /// registry watch is armed again, a key that came into being is
        /// opened and watched, and the file watches are planned again, since
        /// a path the presence read follows can move with a value.</summary>
        internal void Fired(int index)
        {
            lock (_gate)
            {
                if (Volatile.Read(ref _disposed) != 0) return;
                if (index >= 0 && index < s_keys.Length) _armed[index] = false;
                for (int i = 0; i < s_keys.Length; i++)
                    if (!_armed[i]) ArmLocked(i);
                PlanFilesLocked();
            }
        }

        private void ArmLocked(int i)
        {
            var spec = s_keys[i];
            try
            {
                if (_keys[i] == null)
                {
                    using var root = RegistryKey.OpenBaseKey(spec.Hive, spec.View);
                    _keys[i] = root.OpenSubKey(spec.Path, false);
                }
                if (_keys[i] == null) { _armed[i] = false; return; }
                _armed[i] = RegNotifyChangeKeyValue(_keys[i].Handle, spec.Subtree,
                    REG_NOTIFY_CHANGE_NAME | REG_NOTIFY_CHANGE_LAST_SET | REG_NOTIFY_THREAD_AGNOSTIC,
                    _handles[i].SafeWaitHandle, true) == 0;
            }
            catch { _armed[i] = false; }
            if (!_armed[i] && _keys[i] != null)
            {
                // A key removed under its watch is opened again from its
                // path at the next notice.
                try { _keys[i].Dispose(); } catch { }
                _keys[i] = null;
            }
        }

        /// <summary>The files and folders the presence read checks, the
        /// registry's paths read now.</summary>
        internal static List<string> FileTargets()
        {
            var targets = new List<string>();
            try { targets.Add(Path.Combine(Environment.SystemDirectory, PeripheralPresence.ChromaRuntimeDll)); } catch { }
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrEmpty(programFiles)) targets.Add(Path.Combine(programFiles, "SteelSeries", "GG"));
            try { targets.AddRange(PadForge.Services.IcueSdkNative.ProgramPaths()); } catch { }
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(PadForge.Services.LogiLedEngineNative.ServerBinaryKey);
                if (key?.GetValue(null)?.ToString() is string engine && !string.IsNullOrWhiteSpace(engine))
                    targets.Add(engine);
            }
            catch { }
            foreach (string runtimeKey in PadForge.Services.SensaHapticsService.RuntimeKeys)
            {
                try
                {
                    using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                    using var sub = root.OpenSubKey(runtimeKey);
                    if (sub?.GetValue("InstallDir") is string folder && !string.IsNullOrWhiteSpace(folder))
                        targets.Add(Path.Combine(folder, PadForge.Services.SensaHapticsService.RuntimeName));
                }
                catch { }
            }
            return targets;
        }

        /// <summary>Where to watch for <paramref name="target"/>: the deepest
        /// folder on its path that exists, and the next name on the path
        /// after it. Null when no folder on it exists.</summary>
        internal static (string Folder, string Name)? WatchPoint(string target, Func<string, bool> folderExists)
        {
            if (string.IsNullOrWhiteSpace(target)) return null;
            string full;
            try { full = Path.GetFullPath(target); }
            catch { return null; }
            string child = full;
            string parent = Path.GetDirectoryName(full);
            while (parent != null && !folderExists(parent))
            {
                child = parent;
                parent = Path.GetDirectoryName(parent);
            }
            if (parent == null) return null;
            return (parent, Path.GetFileName(child));
        }

        private void PlanFilesLocked()
        {
            foreach (var watcher in _files)
                try { watcher.Dispose(); } catch { }
            _files.Clear();
            bool ok = true;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string target in FileTargets())
            {
                var point = WatchPoint(target, Directory.Exists);
                if (point == null) { ok = false; continue; }
                if (!seen.Add(point.Value.Folder + "|" + point.Value.Name)) continue;
                try
                {
                    var watcher = new FileSystemWatcher(point.Value.Folder, point.Value.Name)
                    {
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName,
                        IncludeSubdirectories = false,
                    };
                    FileSystemEventHandler changed = (_, _) => SetOther();
                    watcher.Created += changed;
                    watcher.Deleted += changed;
                    watcher.Renamed += (_, _) => SetOther();
                    watcher.Error += (_, _) => SetOther();
                    watcher.EnableRaisingEvents = true;
                    _files.Add(watcher);
                }
                catch { ok = false; }
            }
            _filesOk = ok;
        }

        /// <summary>The image names the presence read matches, whole names
        /// and prefixes, as WQL tests on a trace's ProcessName. A prefix is a
        /// range, at or after the prefix and before <see cref="PrefixEnd"/>.
        /// A LIKE test on a process trace leaves the subscription's start
        /// unanswered while the WMI service's memory grows without bound,
        /// about 0.3 GB a second on Windows 11 build 26200, where = and a
        /// range start in milliseconds and cost the service nothing. WMI
        /// compares both without regard to case, as the presence read
        /// does.</summary>
        internal static string ProcessQuery(string traceClass)
        {
            var tests = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void Add(string name, bool whole)
            {
                if (string.IsNullOrWhiteSpace(name) || !seen.Add((whole ? "=" : "~") + name)) return;
                tests.Add(whole ? "ProcessName = '" + WqlString(name + ".exe") + "'"
                    : "(ProcessName >= '" + WqlString(name) + "' AND ProcessName < '" + WqlString(PrefixEnd(name)) + "')");
            }
            foreach (string name in PadForge.Services.LogiLedEngineNative.HostProcesses) Add(name, true);
            foreach (string name in PeripheralPresence.RazerHostProcesses) Add(name, true);
            foreach (string name in PeripheralPresence.SteelSeriesHostPrefixes) Add(name, false);
            foreach (var program in VendorPrograms.All)
                foreach (string name in program.Processes) Add(name, program.WholeNames);
            return "SELECT * FROM " + traceClass + " WHERE " + string.Join(" OR ", tests);
        }

        /// <summary>A WQL string literal's body: backslash and quote
        /// escaped.</summary>
        internal static string WqlString(string text)
            => text.Replace("\\", "\\\\").Replace("'", "\\'");

        /// <summary>The first text after every text that starts with
        /// <paramref name="prefix"/>: the prefix with its last character
        /// raised by one.</summary>
        internal static string PrefixEnd(string prefix)
            => prefix.Substring(0, prefix.Length - 1) + (char)(prefix[prefix.Length - 1] + 1);

        private void StartProcesses()
        {
            bool ok = true;
            var started = new List<ManagementEventWatcher>();
            foreach (string traceClass in new[] { "Win32_ProcessStartTrace", "Win32_ProcessStopTrace" })
            {
                if (Volatile.Read(ref _disposed) != 0) { ok = false; break; }
                try
                {
                    var watcher = new ManagementEventWatcher(new ManagementScope(@"root\CIMV2"),
                        new WqlEventQuery(ProcessQuery(traceClass)));
                    watcher.EventArrived += (_, _) => SetOther();
                    watcher.Stopped += (_, _) => TracesStopped();
                    watcher.Start();
                    started.Add(watcher);
                }
                catch { ok = false; }
            }
            bool keep;
            lock (_gate)
            {
                keep = Volatile.Read(ref _disposed) == 0;
                if (keep)
                {
                    _processes.AddRange(started);
                    _processesOk = ok && !_tracesStopped;
                }
            }
            if (!keep) StopProcesses(started);
            // A program that started while the traces were being set up is
            // read by the presence read this notice brings.
            else if (ok) SetOther();
        }

        /// <summary>Stops trace subscriptions on a worker: a stop can wait on
        /// the WMI service as a start can.</summary>
        private static void StopProcesses(List<ManagementEventWatcher> watchers)
        {
            if (watchers.Count == 0) return;
            System.Threading.Tasks.Task.Run(() =>
            {
                foreach (var watcher in watchers)
                {
                    try { watcher.Stop(); } catch { }
                    try { watcher.Dispose(); } catch { }
                }
            });
        }

        /// <summary>A process trace ended: WMI cancelled its subscription
        /// (the service restarting, its provider host ending), or the notice
        /// stopped it. Program starts and exits go unheard from then on, so
        /// the watch is incomplete, the presence read is due every 5 s again,
        /// and the host is woken to read it now. A trace that ends while the
        /// traces are still being started keeps them incomplete too.</summary>
        private void TracesStopped()
        {
            lock (_gate)
            {
                _tracesStopped = true;
                _processesOk = false;
            }
            SetOther();
        }

        private void SetOther()
        {
            try { _other.Set(); } catch (ObjectDisposedException) { }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (_gate)
            {
                StopProcesses(new List<ManagementEventWatcher>(_processes));
                _processes.Clear();
                foreach (var watcher in _files)
                    try { watcher.Dispose(); } catch { }
                _files.Clear();
                // Closing a key ends its watch.
                foreach (var key in _keys)
                    try { key?.Dispose(); } catch { }
            }
            foreach (var handle in _handles)
                try { handle.Dispose(); } catch { }
        }
    }
}
