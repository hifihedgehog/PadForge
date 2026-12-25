using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using HIDMaestro;
using PadForge.ViewModels;

namespace PadForge.Common.Input
{
    /// <summary>
    /// How long a device keeps the color and the player lights a game set,
    /// counted from the game's last output (#629): the lengths the Lighting
    /// card offers, which of them counts for a device as it is lit now, and
    /// when one has ended.
    ///
    /// <para>A set of lengths is one int with a bit per entry of
    /// <see cref="Steps"/>. The dispatcher's pass writes the set its slot's
    /// devices use, and the watcher that ends a hold reads it.</para>
    /// </summary>
    internal static class GameColorHold
    {
        /// <summary>The length nobody chose, and the one that counts while a
        /// device shows lighting of its own: the fifteen seconds an external
        /// claim lives (<c>UserEffectsDispatcher.ExternalClaimLapseMs</c>).</summary>
        internal const int DefaultSeconds = 15;

        /// <summary>The choice without a length: until the game closes.</summary>
        internal const int UntilGameCloses = -1;

        /// <summary>The shortest choice.</summary>
        internal const long ShortestMs = 1000;

        private const long DefaultMs = DefaultSeconds * 1000L;

        /// <summary>The choices in seconds, in the order the list has them.
        /// Nothing saves a set of them, so the order may change.</summary>
        private static readonly int[] s_steps =
            { 1, 2, 5, 10, DefaultSeconds, 30, 60, 120, 300, 600, 900, 1800, 3600, UntilGameCloses };

        internal static ReadOnlySpan<int> Steps => s_steps;

        /// <summary>The set that holds the default alone.</summary>
        internal static readonly int DefaultSet = SetOf(DefaultSeconds);

        /// <summary>The choices past the default.</summary>
        private static readonly int s_pastDefault = PastDefault();

        /// <summary>The choice nearest to a saved number, for a file edited by
        /// hand. A negative number is until the game closes.</summary>
        internal static int Snap(int seconds)
        {
            if (seconds < 0) return UntilGameCloses;
            int best = DefaultSeconds;
            foreach (int step in s_steps)
                if (step > 0 && Math.Abs((long)step - seconds) < Math.Abs((long)best - seconds)) best = step;
            return best;
        }

        /// <summary>Whether a device lit by <paramref name="cfg"/> keeps a
        /// game's color for the time chosen here: at Player Number with Input
        /// Reactive off. Everywhere else its own lighting returns 1.5 seconds
        /// after the game's last color, and on a DualSense that takes the
        /// game's frames from the pass-through lane, 15 seconds after
        /// it.</summary>
        internal static bool KeepsColor(DeviceSlotConfig cfg)
            => cfg != null && cfg.LightbarMode == LightbarMode.PlayerNumber && !cfg.IsInputReactiveActive;

        /// <summary>Whether a game's color reaches a device through a virtual
        /// controller with this profile. A DualSense or DualShock 4 takes it
        /// from a virtual DualSense, whose output the dispatcher repeats on
        /// the slot's pads, and a lit mouse, keyboard or lighting device takes
        /// it from every virtual controller a game can light.</summary>
        internal static bool Reaches(HMProfile profile, bool sonyPad, bool litDevice)
            => (sonyPad && HMaestroVirtualController.IsDualSense(profile))
            || (litDevice && HMaestroVirtualController.HasGameLight(profile));

        /// <summary>The choice that counts for a device lit by
        /// <paramref name="cfg"/>: its own while it keeps a game's color, the
        /// default otherwise.</summary>
        internal static int SecondsFor(DeviceSlotConfig cfg)
            => KeepsColor(cfg) ? cfg.GameColorHoldSeconds : DefaultSeconds;

        internal static int SetOf(int seconds)
        {
            int i = Array.IndexOf(s_steps, seconds);
            return 1 << (i >= 0 ? i : Array.IndexOf(s_steps, DefaultSeconds));
        }

        /// <summary>The set a slot's devices use.</summary>
        internal static int SetOf(DeviceSlotConfig anchor, IReadOnlyDictionary<Guid, DeviceSlotConfig> configs)
        {
            int set = SetOf(SecondsFor(anchor));
            if (configs != null)
                foreach (var pair in configs) set |= SetOf(SecondsFor(pair.Value));
            return set;
        }

        /// <summary>Whether a set holds a length past the default. Only then
        /// does it matter which program the game is.</summary>
        internal static bool OutlastsDefault(int set) => (set & s_pastDefault) != 0;

        private static int PastDefault()
        {
            int set = 0;
            foreach (int step in s_steps)
                if (step == UntilGameCloses || step > DefaultSeconds) set |= SetOf(step);
            return set;
        }

        /// <summary>Whether the silence has ended a hold. Until the game
        /// closes has no end while the game is known to run and is the default
        /// otherwise, so a long silence of a running game never ends
        /// it.</summary>
        internal static bool Over(int seconds, in GameQuiet quiet, long now, bool gameRuns)
            => seconds == UntilGameCloses
                ? (gameRuns ? quiet.PastUnknownMs : quiet.UnknownMs(now)) >= DefaultMs
                : quiet.Ms(now) >= seconds * 1000L;

        /// <summary>How many holds of a set the silence has not
        /// ended.</summary>
        internal static int LeftCount(int set, in GameQuiet quiet, long now, bool gameRuns)
        {
            int left = 0;
            for (int i = 0; i < s_steps.Length; i++)
                if ((set & (1 << i)) != 0 && !Over(s_steps[i], quiet, now, gameRuns)) left++;
            return left;
        }

        /// <summary>Whether the silence has ended every hold of a set.</summary>
        internal static bool AllOver(int set, in GameQuiet quiet, long now, bool gameRuns)
            => LeftCount(set, quiet, now, gameRuns) == 0;

        /// <summary>Whether the silence has ended a hold of a set.</summary>
        internal static bool AnyOver(int set, in GameQuiet quiet, long now, bool gameRuns)
            => LeftCount(set, quiet, now, gameRuns) < BitOperations.PopCount((uint)set);

        /// <summary>When the next hold of a set ends with no output before
        /// then, or <see cref="long.MaxValue"/> with none that ends by
        /// time.</summary>
        internal static long NextEnd(int set, in GameQuiet quiet, long now, bool gameRuns)
        {
            long next = long.MaxValue;
            for (int i = 0; i < s_steps.Length; i++)
            {
                if ((set & (1 << i)) == 0 || Over(s_steps[i], quiet, now, gameRuns)) continue;
                if (s_steps[i] != UntilGameCloses) next = Math.Min(next, quiet.Last + s_steps[i] * 1000L);
                else if (!gameRuns) next = Math.Min(next, quiet.Last + DefaultMs);
            }
            return next;
        }
    }

    /// <summary>
    /// How long a game has been silent since it wrote a light: the longest
    /// time without output since that write, the one running now included.
    /// The longest counts, so a hold that a silence ended stays ended when
    /// the output goes on, and only another write starts the next.
    ///
    /// <para>The silences while the game was not known to run are kept beside
    /// it, since only those can end Until the Game Closes.</para>
    ///
    /// <para>One thread writes it, the controller's output reader, and any
    /// thread may read it, or end it, without a lock.</para>
    /// </summary>
    internal struct GameQuiet
    {
        private long _last;
        private long _longest;
        private long _longestUnknown;

        /// <summary>The game wrote the light.</summary>
        internal void Wrote(long now)
        {
            Volatile.Write(ref _last, Math.Max(now, 1));
            Volatile.Write(ref _longest, 0);
            Volatile.Write(ref _longestUnknown, 0);
        }

        /// <summary>Output of any kind from the game, after a silence in which
        /// it was known to run or not.</summary>
        internal void Output(long now, bool gameRan)
        {
            long last = Volatile.Read(ref _last);
            if (last == 0) return;
            long silence = now - last;
            if (silence > Volatile.Read(ref _longest)) Volatile.Write(ref _longest, silence);
            if (!gameRan && silence > Volatile.Read(ref _longestUnknown)) Volatile.Write(ref _longestUnknown, silence);
            Volatile.Write(ref _last, now);
        }

        /// <summary>No write is known.</summary>
        internal void Forget() => Volatile.Write(ref _last, 0);

        /// <summary>Ends every hold for good. Only another write starts
        /// the next.</summary>
        internal void End()
        {
            Volatile.Write(ref _longest, long.MaxValue);
            Volatile.Write(ref _longestUnknown, long.MaxValue);
        }

        /// <summary>The last output, or 0 before any write.</summary>
        internal readonly long Last => Volatile.Read(in _last);

        /// <summary>The silence in milliseconds, without an end before any
        /// write.</summary>
        internal readonly long Ms(long now)
        {
            long last = Volatile.Read(in _last);
            return last == 0 ? long.MaxValue : Math.Max(Volatile.Read(in _longest), now - last);
        }

        /// <summary>The silence of a game not known to run, the one running
        /// now included.</summary>
        internal readonly long UnknownMs(long now)
        {
            long last = Volatile.Read(in _last);
            return last == 0 ? long.MaxValue : Math.Max(Volatile.Read(in _longestUnknown), now - last);
        }

        /// <summary>The longest of those that an output has ended.</summary>
        internal readonly long PastUnknownMs
            => Volatile.Read(in _last) == 0 ? long.MaxValue : Volatile.Read(in _longestUnknown);
    }

    /// <summary>What one frame of a game's output says to the lights that
    /// game set earlier.</summary>
    /// <param name="Whose">Whether the frame is the game's.</param>
    /// <param name="GameRan">Whether the game was known to run in the silence
    /// before it.</param>
    /// <param name="At">When it came, or 0 for now.</param>
    /// <param name="Source">The light of the controller it came to, which
    /// tells the slot that controller has now
    /// (<see cref="Peripherals.GameLightbarCapture.SlotOf"/>), or null when it
    /// is not known.</param>
    internal readonly record struct GameFrame(GameOutput Whose, bool GameRan, long At, Peripherals.GameLightbar Source = null);
}
