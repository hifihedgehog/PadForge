using System;
using System.Threading;
using PadForge.Engine.RemoteLink;
using PadForge.Services.RemotePlay;

namespace PadForge.Services
{
    /// <summary>
    /// How often the PCs that call this one may have its user asked whether to
    /// pair. The question is a window over PadForge's own, and a PC that makes a
    /// new key for each call would bring the next one with every no. So the
    /// numbers of Remote Play's cards hold for it too: three questions at once,
    /// and a wait that doubles from 30 seconds to 32 minutes.
    ///
    /// <para>A card counts by the address that asked. Here all callers count as
    /// one, since a PC can take as many addresses and keys as it likes, and so
    /// the wait begins at the third no. A yes ends the count, and so does an hour
    /// without a no.</para>
    ///
    /// <para>A call the user makes on this PC always brings its question
    /// (<see cref="FromHere"/>), so two PCs can be paired while a third one goes
    /// on calling.</para>
    /// </summary>
    internal sealed class PairingQuestions
    {
        private static readonly AsyncLocal<bool> s_fromHere = new();

        private readonly object _sync = new();
        private readonly TimeProvider _time;
        private readonly long _made;
        private int _asking, _noes;
        private TimeSpan _until, _forget;

        internal PairingQuestions(TimeProvider time = null)
        {
            _time = time ?? TimeProvider.System;
            _made = _time.GetTimestamp();
        }

        private TimeSpan Now => _time.GetElapsedTime(_made);

        /// <summary>Begins a call that the user makes on this PC. The mark goes
        /// with the call to every thread that carries it on, and to anything else
        /// that is started in here.</summary>
        internal static void FromHere(Action call)
        {
            s_fromHere.Value = true;
            try { call(); }
            finally { s_fromHere.Value = false; }
        }

        /// <summary>Puts a question to the user, or declines for them while the
        /// PCs that call have asked too often. It runs on the caller's own socket
        /// thread, which waits for the answer.</summary>
        internal PairingApproval Ask(Func<PairingApproval> question)
        {
            if (s_fromHere.Value) return question();
            lock (_sync)
            {
                if (_asking >= RemotePlaySessions.MostQuestions || Now < _until) return false;
                _asking++;
            }
            bool yes = false;
            try
            {
                var answer = question();
                yes = answer?.Approved == true;
                return answer;
            }
            finally
            {
                lock (_sync)
                {
                    _asking--;
                    Count(yes);
                }
            }
        }

        private void Count(bool yes)
        {
            var now = Now;
            if (yes || now >= _forget) _noes = 0;
            if (yes) { _until = now; return; }
            int over = ++_noes - RemotePlaySessions.MostQuestions;
            _until = over < 0 ? now : now + RemotePlaySessions.FirstWait * (1 << Math.Min(over, RemotePlaySessions.MostDoublings));
            _forget = _until + RemotePlaySessions.NoLife;
        }
    }
}
