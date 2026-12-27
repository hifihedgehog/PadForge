using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using PadForge.Engine;
using PadForge.Engine.Data;

namespace PadForge.Common.Input
{
    /// <summary>
    /// The wheels of the mice a recording listens to, looked at every 10 ms.
    /// A notch moves a wheel's axis for 25 ms (RelativeVelocityWindow), and a
    /// recorder looks every 30 or 33, so a notch can come and go between two
    /// of its looks. This keeps how far each wheel went until the recorder
    /// takes it. It runs while something records and at no other time, so it
    /// also tells the buttons that record what is listened to
    /// (<see cref="RecordedKeys"/>).
    /// </summary>
    internal sealed class RecordedWheel : IDisposable
    {
        /// <summary>The axis of a mouse that its wheel turns.</summary>
        internal const int Axis = 2;

        /// <summary><see cref="Axis"/> as an input names it.</summary>
        internal const string Descriptor = "Axis 2";

        /// <summary>How far a mouse's wheel turns, in percent of its axis' way
        /// from rest, before it is recorded, and before the input it is
        /// recorded on is pressed: a little over half a notch. A notch moves
        /// the axis 15,360, less than a recorder asks of a stick and less than
        /// the 50 percent an input starts with. A wheel at rest reads its
        /// middle exactly.</summary>
        internal const int Percent = 25;

        /// <summary><see cref="Percent"/> as a way from rest.</summary>
        internal const int Threshold = SdlMouseWrapper.AxisCenter * Percent / 100;

        private const int PeriodMs = 10;

        /// <summary>A wheel the recorder has not looked at yet. What it turned
        /// before that is not kept.</summary>
        private const int Unseen = int.MinValue;

        private static readonly List<RecordedWheel> s_running = new();
        private static Timer s_timer;
        private readonly UserDevice[] _mice;
        private readonly int[] _farthest;

        /// <param name="devices">The devices the recording listens to. Its
        /// mice are looked at.</param>
        /// <param name="hearsKeysOf">Whether the recording hears the keys of
        /// one of them. Left out, it hears those of every keyboard.</param>
        public RecordedWheel(IEnumerable<UserDevice> devices, Func<UserDevice, bool> hearsKeysOf = null)
        {
            var heard = devices.Where(device => device != null).ToArray();
            RecordedKeys.Start(this, hearsKeysOf == null ? heard : heard.Where(hearsKeysOf));
            _mice = Array.FindAll(heard, device => device.IsMouse);
            _farthest = new int[_mice.Length];
            Array.Fill(_farthest, Unseen);
            if (_mice.Length == 0) return;
            lock (s_running)
            {
                s_running.Add(this);
                s_timer ??= new Timer(_ => LookAll(), null, PeriodMs, PeriodMs);
            }
        }

        /// <summary>One look at the wheels of every recording.</summary>
        internal static void LookAll()
        {
            lock (s_running)
                foreach (var wheel in s_running) wheel.Look();
        }

        private void Look()
        {
            for (int i = 0; i < _mice.Length; i++)
            {
                var state = _mice[i].InputState;
                if (state == null || _farthest[i] == Unseen) continue;
                int way = Way(state);
                // The poll loop fills two states in turn. A place counts when
                // its state was the current one before and after the read.
                if (!ReferenceEquals(_mice[i].InputState, state) || Way(state) != way) continue;
                if (Math.Abs(way) > Math.Abs(_farthest[i])) _farthest[i] = way;
            }
        }

        /// <summary>How far a mouse's wheel is from rest in
        /// <paramref name="now"/>, or the farthest it was since the last call.
        /// Up is above 0.</summary>
        public int Take(Guid mouse, CustomInputState now)
        {
            int way = Way(now);
            lock (s_running)
            {
                int i = Array.FindIndex(_mice, device => device.InstanceGuid == mouse);
                if (i < 0) return way;
                int kept = _farthest[i];
                _farthest[i] = 0;
                return kept != Unseen && Math.Abs(kept) > Math.Abs(way) ? kept : way;
            }
        }

        /// <summary>A mouse that has not reported yet reads 0 on all of its
        /// axes, and its wheel is at rest.</summary>
        private static int Way(CustomInputState state)
            => state.Axis[Axis] == 0 && state.Axis[0] == 0 && state.Axis[1] == 0 ? 0 : state.Axis[Axis] - SdlMouseWrapper.AxisCenter;

        public void Dispose()
        {
            RecordedKeys.End(this);
            lock (s_running)
            {
                if (!s_running.Remove(this) || s_running.Count > 0) return;
                s_timer.Dispose();
                s_timer = null;
            }
        }
    }
}
