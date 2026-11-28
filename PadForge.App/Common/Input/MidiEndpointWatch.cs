using System;
using System.Collections.Generic;

namespace PadForge.Common.Input
{
    /// <summary>
    /// A Windows MIDI Services backend's watch of the MIDI endpoints: the
    /// SDK's MidiEndpointDeviceWatcher (MidiEndpointDeviceWatcher.idl in
    /// microsoft/MIDI), whose Added, Removed and Updated events say the
    /// endpoint list may read differently. The watcher wraps a Windows device
    /// watcher over the selector and the property list
    /// MidiEndpointDeviceInformation.FindAll reads with
    /// (MidiEndpointDeviceWatcher.cpp Create, MidiEndpointDeviceInformation.cpp
    /// FindAll), so every endpoint the query lists and every property it reads
    /// is one the watcher reports on. The watch ends at the watcher's Stopped
    /// event, and at any read of its status that is neither Started nor
    /// EnumerationCompleted, which covers a watcher that aborts, since
    /// Microsoft's DeviceWatcher documentation does not say whether an abort
    /// raises Stopped. The next ask starts a new one.
    ///
    /// <para>The watch only says when to query again. The query stays the
    /// reader. A backend that stops closes its watch, and a closed watch
    /// starts no other.</para>
    /// </summary>
    internal sealed class MidiEndpointWatch
    {
        /// <summary>One started watcher's run. Its events reach only it, so a
        /// late event of a watcher already let go cannot end its
        /// successor.</summary>
        internal sealed class Run
        {
            private readonly Action _changed;
            private volatile bool _ended;

            internal Run(Action changed) => _changed = changed;

            /// <summary>The watcher's status read, set by the start: true
            /// while the status reports. Null reads as reporting.</summary>
            internal Func<bool> Reporting { get; set; }

            /// <summary>The ids of the normal message endpoints in the
            /// watcher's own list, set by the start.</summary>
            internal Func<List<string>> NormalIds { get; set; }

            /// <summary>Whether the watcher stopped, aborted or has a status
            /// that does not report.</summary>
            internal bool Ended
            {
                get
                {
                    if (_ended) return true;
                    var reporting = Reporting;
                    if (reporting == null) return false;
                    bool now;
                    try { now = reporting(); }
                    catch { now = false; }
                    if (!now) _ended = true;
                    return _ended;
                }
            }

            /// <summary>An endpoint was added, removed or changed.</summary>
            internal void Changed()
            {
                try { _changed?.Invoke(); } catch { }
            }

            /// <summary>The watcher stopped or aborted: no more events come
            /// from it, and the list is queried again.</summary>
            internal void End()
            {
                _ended = true;
                Changed();
            }
        }

        /// <summary>The App SDK watcher's filter: every endpoint kind, so an
        /// endpoint whose kind changes after it was added still reports.
        /// FindAll keeps the standard ones, and the query keeps the normal
        /// message endpoints among them.</summary>
        internal const Microsoft.Windows.Devices.Midi2.MidiEndpointDeviceInformationFilters EveryAppSdkEndpoint =
            Microsoft.Windows.Devices.Midi2.MidiEndpointDeviceInformationFilters.AllStandardEndpoints
            | Microsoft.Windows.Devices.Midi2.MidiEndpointDeviceInformationFilters.VirtualDeviceResponder
            | Microsoft.Windows.Devices.Midi2.MidiEndpointDeviceInformationFilters.DiagnosticLoopback
            | Microsoft.Windows.Devices.Midi2.MidiEndpointDeviceInformationFilters.DiagnosticPing;

        /// <summary>The in-box watcher's filter, the same kinds.</summary>
        internal const global::Windows.Devices.Midi2.Enumeration.MidiEndpointDeviceInformationFilters EveryInBoxEndpoint =
            global::Windows.Devices.Midi2.Enumeration.MidiEndpointDeviceInformationFilters.AllStandardEndpoints
            | global::Windows.Devices.Midi2.Enumeration.MidiEndpointDeviceInformationFilters.VirtualDeviceResponder
            | global::Windows.Devices.Midi2.Enumeration.MidiEndpointDeviceInformationFilters.DiagnosticLoopback
            | global::Windows.Devices.Midi2.Enumeration.MidiEndpointDeviceInformationFilters.DiagnosticPing;

        /// <summary>Whether a started watcher's status is one that reports.</summary>
        internal static bool Reporting(global::Windows.Devices.Enumeration.DeviceWatcherStatus status)
            => status is global::Windows.Devices.Enumeration.DeviceWatcherStatus.Started
                or global::Windows.Devices.Enumeration.DeviceWatcherStatus.EnumerationCompleted;

        private readonly object _lock = new();
        private volatile Run _run;
        private Action _stopRun;
        private bool _closed;

        /// <summary>Whether a started watcher is reporting now.</summary>
        internal bool Watching => _run is { Ended: false };

        /// <summary>Starts a watcher unless one is reporting, and says whether
        /// one is. <paramref name="start"/> creates and starts the watcher
        /// with its events on the run it is handed, and gives back the call
        /// that unhooks and stops it, or null when the watcher could not
        /// start. <paramref name="changed"/> hears every event. False once
        /// the watch is closed.</summary>
        internal bool Ensure(Func<Run, Action> start, Action changed)
        {
            lock (_lock)
            {
                if (_closed) return false;
                if (Watching) return true;
                StopRunLocked();
                var run = new Run(changed);
                Action stop = null;
                try { stop = start(run); }
                catch { stop = null; }
                if (stop == null) return false;
                _stopRun = stop;
                _run = run;
                return !run.Ended;
            }
        }

        /// <summary>The ids of the normal message endpoints the reporting
        /// watcher lists, or null with no watch reporting. The watcher fills
        /// its list from its own thread, so a read that meets a change throws,
        /// and the caller takes a throw as a list that disagrees.</summary>
        internal List<string> WatchedNormalIds()
        {
            var run = _run;
            if (run == null || run.Ended) return null;
            return run.NormalIds?.Invoke();
        }

        /// <summary>Stops the watcher and starts no other: the backend that
        /// owns the watch stopped.</summary>
        internal void Close()
        {
            lock (_lock)
            {
                _closed = true;
                StopRunLocked();
            }
        }

        private void StopRunLocked()
        {
            var stop = _stopRun;
            _stopRun = null;
            _run = null;
            try { stop?.Invoke(); } catch { }
        }
    }
}
