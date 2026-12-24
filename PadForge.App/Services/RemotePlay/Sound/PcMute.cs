using PadForge.Engine;

namespace PadForge.Services.RemotePlay.Sound
{
    /// <summary>The outputs PadForge muted and has not turned on again, by
    /// their Windows IDs. The settings file keeps them, so that the next start
    /// turns on what a crash or a power cut left mute.</summary>
    internal sealed class MutedOutputs
    {
        private readonly object _gate = new();
        private readonly Action _changed;
        private string[] _ids = [];

        /// <param name="changed">The settings file has one too many.</param>
        internal MutedOutputs(Action changed) => _changed = changed;

        internal string[] Ids { get { lock (_gate) return _ids; } }

        internal void Add(params string[] ids)
        {
            lock (_gate) _ids = [.. _ids.Union(ids ?? [])];
        }

        internal void Remove(string id)
        {
            lock (_gate) _ids = [.. _ids.Where(i => i != id)];
            _changed();
        }
    }

    /// <summary>
    /// Mute This PC While Streaming. While somebody watches, the output this PC
    /// plays on is mute, and after that it is as the user had it. One that was
    /// mute before is the user's, and so is one whose sound they turn on
    /// meanwhile.
    ///
    /// <para>Each piece of news brings a turn. It looks at the outputs as they
    /// are now and makes them as they should be. The turns run one after the
    /// other and off the interface's thread, since Windows takes its time with
    /// an output that was just plugged in.</para>
    /// </summary>
    internal sealed class PcMute
    {
        /// <summary>An output that was just plugged in refuses for a moment, and
        /// one that still opens lets nobody past its mute. It is asked this often,
        /// so many milliseconds apart.</summary>
        private const int Tries = 5, Apart = 200;

        /// <summary>The most milliseconds that PadForge's end waits for the
        /// sound.</summary>
        private const int Farewell = 1500;

        private readonly Func<bool> _wanted, _save, _pass;
        private readonly MutedOutputs _muted;
        private readonly Func<Action, IPcOutputs> _open;
        private readonly object _gate = new();
        private Task _turns = Task.CompletedTask;
        private bool _queued;
        private volatile bool _ended;

        // The turns' own.
        private IPcOutputs _outputs;
        /// <summary>The outputs that are known to have been mute by PadForge's
        /// hand. When one of them is on, the user turned it on.</summary>
        private readonly HashSet<string> _ours = new();
        /// <summary>The outputs that stay as they are until nobody
        /// watches.</summary>
        private readonly HashSet<string> _left = new();

        /// <param name="wanted">Whether this PC is to be mute now.</param>
        /// <param name="save">Writes the settings file. False when that
        /// failed.</param>
        /// <param name="pass">Takes those who listen past the mute of an output
        /// that is silent for them too (<see cref="PcSound.PassMute"/>). False
        /// when there is no way. It throws when there may be one a moment later,
        /// and is asked again as an output that refuses is.</param>
        /// <param name="open">Opens the outputs and tells their news.</param>
        internal PcMute(Func<bool> wanted, MutedOutputs muted, Func<bool> save, Func<bool> pass, Func<Action, IPcOutputs> open)
            => (_wanted, _muted, _save, _pass, _open) = (wanted, muted, save, pass, open);

        /// <summary>Something happened: somebody watches or stopped, the setting
        /// was turned, or Windows says something about an output. Never waits.
        /// The task is over when this news has had its turn.</summary>
        internal Task Follow()
        {
            lock (_gate)
            {
                // A turn that has not begun sees this news too.
                if (_queued) return _turns;
                _queued = true;
                // On a thread of its own, which the end need not wait for when the pool is busy.
                return _turns = _turns.ContinueWith(_ => Turn(), default, TaskContinuationOptions.LongRunning, TaskScheduler.Default);
            }
        }

        /// <summary>PadForge ends. Nothing is muted from here on, and what is
        /// mute has its sound again when this returns.</summary>
        internal void End()
        {
            _ended = true;
            if (_muted.Ids.Length > 0) Follow().Wait(Farewell);
        }

        private void Turn()
        {
            lock (_gate) _queued = false;
            for (int tries = 1; !Look() && tries < Tries; tries++) Thread.Sleep(Apart);
        }

        /// <summary>False when an output refused, or the way past its mute did
        /// not come in time.</summary>
        private bool Look()
        {
            bool wanted = !_ended && _wanted(), all = true;
            void Step(Action step)
            {
                try { step(); }
                catch (Exception e)
                {
                    all = false;
                    SdlDiagLog.WriteLine("REMOTE PLAY mute: " + e.Message);
                }
            }

            if (!wanted) _left.Clear();
            var former = _outputs;
            _outputs = null;
            if (wanted || _muted.Ids.Length > 0) Step(() =>
            {
                _outputs = _open(() => Follow());
                string now = _outputs.Default;
                foreach (string id in _muted.Ids) Step(() => Review(id, wanted, now));
                if (wanted && now != null && !_left.Contains(now) && !_muted.Ids.Contains(now)) Mute(now);
            });
            // The new ones have the news from here on.
            Step(() => former?.Dispose());
            if (!wanted && _muted.Ids.Length == 0)
            {
                Step(() => _outputs?.Dispose());
                _outputs = null;
            }
            return all;
        }

        /// <summary>An output that PadForge muted gets its sound back, unless it
        /// is the one to be mute. One that is not there gets it when it is
        /// back.</summary>
        private void Review(string id, bool wanted, string now)
        {
            bool? mute = _outputs.IsMute(id);
            if (mute == true && wanted && id == now)
            {
                _ours.Add(id);
                return;
            }
            // One that comes back with its sound on, or that PadForge turns on, was not turned on by the user.
            bool ours = _ours.Remove(id);
            if (mute == null) return;
            if (mute.Value) _outputs.SetMute(id, false);
            // The user did it, or the output only said that it is mute.
            else if (wanted && ours) _left.Add(id);
            _muted.Remove(id);
        }

        /// <summary>Mutes the output the PC plays on. It is in the settings file
        /// before that. Without the file, nothing would turn it on after a
        /// crash.</summary>
        private void Mute(string id)
        {
            bool? mute = _outputs.IsMute(id);
            if (mute == null) return;
            // The user muted it, or there is no way past its mute. Both are asked once in a visit.
            if (mute.Value || (!_outputs.MutesItself(id) && !_pass()))
            {
                // Past the mute of one that went meanwhile there is no way either. Its return is news, and it is asked again.
                if (_outputs.Default == id) _left.Add(id);
                return;
            }

            _muted.Add(id);
            try
            {
                if (!_save()) throw new InvalidOperationException("the settings are not saved");
                if (_ended) return;
                _outputs.SetMute(id, true);
                _ours.Add(id);
            }
            finally
            {
                // One that refused may be mute all the same.
                if (!_ours.Contains(id) && _outputs.IsMute(id) == false) _muted.Remove(id);
            }
        }
    }
}
