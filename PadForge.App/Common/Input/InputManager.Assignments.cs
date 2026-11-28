using System;
using System.Collections.Generic;
using System.Threading;
using PadForge.Engine.Data;

namespace PadForge.Common.Input
{
    public partial class InputManager
    {
        /// <summary>
        /// Raised on the poll thread, once, at the end of a pass in which a
        /// slot's devices, a device's assignment to a slot, an assigned or
        /// listed device's online state, a slot's creation or a slot's live
        /// virtual controller differs from the pass before. A thread that
        /// would otherwise poll those on a timer waits for this instead.
        /// Handlers run on the poll thread and must return at once (set a
        /// wake event and leave). The first pass of a run raises it.
        /// </summary>
        public event Action AssignmentsChanged;

        /// <summary>How many times <see cref="AssignmentsChanged"/> was
        /// raised. Any thread.</summary>
        public int AssignmentsVersion => Volatile.Read(ref _assignmentsVersion);

        private int _assignmentsVersion;

        // What the last pass saw, and this pass's, swapped on a change. Poll
        // thread only.
        private List<long> _assignmentsSeen = new(64), _assignmentsNow = new(64);
        private List<object> _assignmentRowsSeen = new(64), _assignmentRowsNow = new(64);

        /// <summary>The end of a pass: compares the assignments, the online
        /// states and the live controllers with the pass before's and raises
        /// <see cref="AssignmentsChanged"/> when any differs. Allocates
        /// nothing. A walk of the settings and the devices, both short.</summary>
        internal void NoteAssignments()
        {
            _assignmentsNow.Clear();
            _assignmentRowsNow.Clear();
            for (int slot = 0; slot < MaxPads; slot++)
            {
                var vc = _virtualControllers[slot];
                _assignmentsNow.Add((SettingsManager.SlotCreated[slot] ? 1 : 0)
                    | (vc != null ? 2 : 0) | (vc is { IsConnected: true } ? 4 : 0));
            }
            var settings = SettingsManager.UserSettings;
            if (settings != null)
            {
                lock (settings.SyncRoot)
                {
                    foreach (var us in settings.Items)
                    {
                        _assignmentRowsNow.Add(us);
                        _assignmentsNow.Add(us.MapTo);
                        AddGuid(us.InstanceGuid);
                    }
                }
            }
            var devices = SettingsManager.UserDevices;
            if (devices != null)
            {
                lock (devices.SyncRoot)
                {
                    foreach (var ud in devices.Items)
                    {
                        _assignmentRowsNow.Add(ud);
                        _assignmentRowsNow.Add(ud.Device);
                        _assignmentsNow.Add(ud.IsOnline ? 1 : 0);
                    }
                }
            }
            if (SameAssignments()) return;
            (_assignmentsSeen, _assignmentsNow) = (_assignmentsNow, _assignmentsSeen);
            (_assignmentRowsSeen, _assignmentRowsNow) = (_assignmentRowsNow, _assignmentRowsSeen);
            Interlocked.Increment(ref _assignmentsVersion);
            try { AssignmentsChanged?.Invoke(); }
            catch (Exception ex) { RaiseEngineError("Assignments changed", ex); }
        }

        private void AddGuid(Guid guid)
        {
            Span<long> halves = stackalloc long[2];
            System.Runtime.InteropServices.MemoryMarshal.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(halves), in guid);
            _assignmentsNow.Add(halves[0]);
            _assignmentsNow.Add(halves[1]);
        }

        private bool SameAssignments()
        {
            if (_assignmentsNow.Count != _assignmentsSeen.Count || _assignmentRowsNow.Count != _assignmentRowsSeen.Count)
                return false;
            for (int i = 0; i < _assignmentsNow.Count; i++)
                if (_assignmentsNow[i] != _assignmentsSeen[i]) return false;
            for (int i = 0; i < _assignmentRowsNow.Count; i++)
                if (!ReferenceEquals(_assignmentRowsNow[i], _assignmentRowsSeen[i])) return false;
            return true;
        }
    }
}
