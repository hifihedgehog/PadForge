using System.Collections.Generic;
using System.Linq;
using System.Net;
using PadForge.Engine.RemoteLink;

namespace PadForge.Services
{
    /// <summary>
    /// How often a paired PC that was heard on the network is called by itself.
    /// Each address has its own pause of five seconds. Any PC can send a beacon
    /// with a paired one's fingerprint, and with one pause for the fingerprint a
    /// call to the wrong address would use up the turn of the right one. Four
    /// addresses at most are called for a PC in that time.
    ///
    /// <para>One PC can be heard on two networks at once, and two PCs can carry
    /// one portable identity. So each further address waits a second more, time
    /// enough for the call before it to bring the link.</para>
    /// </summary>
    internal sealed class ReconnectPause
    {
        internal const long PauseMs = 5000;
        internal const int LaterAddressMs = 1000;
        private const int MostAddresses = 4;
        private readonly Dictionary<(string Fingerprint, IPAddress Address), long> _calls = new();

        /// <summary>The milliseconds until the PC is called at this address, or
        /// null for no call. With a call the address's pause begins.</summary>
        internal int? Begin(string fingerprint, IPAddress address, long now)
        {
            lock (_calls)
            {
                foreach (var over in _calls.Where(call => now - call.Value >= PauseMs).Select(call => call.Key).ToList()) _calls.Remove(over);
                int called = _calls.Keys.Count(call => call.Fingerprint == fingerprint);
                if (called >= MostAddresses || !_calls.TryAdd((fingerprint, address), now)) return null;
                return called * LaterAddressMs;
            }
        }

        /// <summary>The addresses to call a PC at, four at most, in the order they
        /// were heard in, so the address on its row comes first. No PC shares more
        /// than four networks with this one. More addresses are made up, and any
        /// that came before the PC would take its turns for good, so then the last
        /// one heard comes first.</summary>
        internal static IEnumerable<DiscoveredPeer> InTurn(IReadOnlyList<DiscoveredPeer> heard)
            => heard.Count > MostAddresses ? heard.Reverse().Take(MostAddresses) : heard;
    }
}
