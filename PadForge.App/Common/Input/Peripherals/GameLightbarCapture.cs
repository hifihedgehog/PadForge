using System;
using System.Threading;

namespace PadForge.Common.Input.Peripherals
{
    /// <summary>
    /// The lightbar color a game writes to one virtual PlayStation controller
    /// (#494), owned by that controller so the color moves with it when a
    /// slot reorder retargets it to another pad index, the way its inbound
    /// rumble pack does. Written from the controller's output reader thread
    /// only, read lock-free by the effects dispatchers and the phase watcher.
    ///
    /// <para>Every Sony virtual feeds it, the DualShock 4 included. The
    /// DualSense's per-subsystem mirror in <see cref="UserEffectsDispatcher"/>
    /// parses the DualSense report alone, so a game on a DualShock 4 slot
    /// reached the old Chroma and LIGHTSYNC mirrors and nothing else. Here
    /// the profile codec's decoded <c>lightbar</c> field is read, which
    /// carries the same three bytes for both families. Only frames the trust
    /// gate accepts reach it: the declared report length and a valid
    /// checksum.</para>
    /// </summary>
    internal sealed class GameLightbar
    {
        /// <summary>The last lightbar write: its tick shifted left 24 bits,
        /// then the color, so one atomic read gives a matching pair. Zero
        /// before any write.</summary>
        private long _lightbar;

        /// <summary>The game's silence since that write, over its trusted
        /// frames of any kind, and the same for the player lights it set,
        /// which a DualSense shows as long.</summary>
        private GameQuiet _quiet;
        private GameQuiet _playerQuiet;

        /// <summary>The holds of the slot's devices (#629), a set of
        /// <see cref="GameColorHold"/>.</summary>
        private int _holds = GameColorHold.DefaultSet;

        /// <summary>Which program the game is, for a hold past the
        /// default.</summary>
        private readonly GameProgramWatch _program = new(GameLightbarCapture.ArmWatch);

        /// <summary>What the watcher last reported. Written by the watcher
        /// and read by ArmWatch, each under s_watchLock.</summary>
        internal GameLightState Reported;

        /// <summary>Whether the game is known and still runs.</summary>
        internal bool GameRuns => _program.Runs;

        /// <summary>A trusted frame of any kind, before the color it may
        /// carry goes to <see cref="Capture"/>. The game is still there, so
        /// what it set earlier keeps its claim. A claim that a silence ended
        /// stays ended, so a second game that never writes the bar does not
        /// bring back the first game's color, and a frame of a program that
        /// is not the game renews nothing (#629). Another game's first light
        /// ends what the closed one left.</summary>
        public GameFrame NoteFrame(long now, bool setsColor = false, bool setsPlayerLights = false)
        {
            bool ran = GameRuns;
            int holds = Volatile.Read(ref _holds);
            var whose = GameColorHold.OutlastsDefault(holds)
                ? _program.NoteOutput(now, setsColor || setsPlayerLights)
                : GameOutput.TheGame;
            if (whose == GameOutput.AnotherGame) Clear();
            else if (whose == GameOutput.TheGame)
            {
                _quiet.Output(now, ran);
                _playerQuiet.Output(now, ran);
            }
            if (setsPlayerLights)
            {
                bool starts = GameColorHold.AnyOver(holds, _playerQuiet, now, GameRuns);
                _playerQuiet.Wrote(now);
                if (starts) GameLightbarCapture.ArmWatch();
            }
            return new GameFrame(whose, ran, now);
        }

        /// <summary>A trusted frame's lightbar write. True when what a device
        /// shows changes: a new color, a write after the grace window had
        /// closed, or one after a silence that ended a device's
        /// hold.</summary>
        public bool Capture(byte r, byte g, byte b, long now)
        {
            int rgb = (r << 16) | (g << 8) | b;
            bool starts = GameColorHold.AnyOver(Volatile.Read(ref _holds), _quiet, now, GameRuns);
            // The silence starts over before the color is there, so no reader
            // meets the new color with the old silence and takes it for over.
            _quiet.Wrote(now);
            long previous = Interlocked.Exchange(ref _lightbar, Pack(now, rgb));
            if (previous == 0) return true;
            Unpack(previous, out long tick, out int old);
            return old != rgb || now - tick >= GameLightbarCapture.GraceMs || starts;
        }

        /// <summary>Drops the lights: the slot's devices changed, or another
        /// game started.</summary>
        public void Clear()
        {
            Interlocked.Exchange(ref _lightbar, 0);
            _playerQuiet.Forget();
        }

        /// <summary>The controller is gone, and with it the question which
        /// program its game is.</summary>
        internal void Stop() => _program.Stop();

        /// <summary>The slot's devices use other holds. True when they
        /// changed. A light whose last hold is over goes first, so a longer
        /// choice made afterward does not bring it back.</summary>
        internal bool SetHolds(int set, long now)
        {
            int was = Volatile.Read(ref _holds);
            if (was == set) return false;
            bool runs = GameRuns;
            long packed = Volatile.Read(ref _lightbar);
            if (packed != 0 && GameColorHold.AllOver(was, _quiet, now, runs))
                Interlocked.CompareExchange(ref _lightbar, 0, packed);
            if (GameColorHold.AllOver(was, _playerQuiet, now, runs)) _playerQuiet.Forget();
            Volatile.Write(ref _holds, set);
            if (!GameColorHold.OutlastsDefault(set)) _program.Forget();
            return true;
        }

        /// <summary>The watcher's own look at the program in front, for a
        /// game that set its lights before it had a window, or behind its
        /// launcher, and has been silent since.</summary>
        internal void LookForGame(long now)
        {
            if (Looks(Volatile.Read(ref _holds), Volatile.Read(ref _lightbar), now)) _program.Look(now);
        }

        /// <summary>Whether the game is still to be found while it is silent:
        /// for as long as its lights stand without it, and until a second of
        /// output has shown it.</summary>
        private bool Looks(int holds, long packed, long now)
            => GameColorHold.OutlastsDefault(holds)
            && ((packed != 0 && !GameColorHold.Over(GameColorHold.UntilGameCloses, _quiet, now, gameRuns: false))
                || !GameColorHold.Over(GameColorHold.UntilGameCloses, _playerQuiet, now, gameRuns: false))
            && _program.LooksOn;

        /// <summary>When the watcher is next due with no new frame: at the
        /// end of the grace window while the color is fresh, at the end of
        /// the next hold, at the next look for a game not yet found, and
        /// never with nothing held or with the game's close alone to wait
        /// for. A frame that comes first moves it later, never
        /// sooner.</summary>
        public long NextChangeAt(long now)
        {
            bool runs = GameRuns;
            int holds = Volatile.Read(ref _holds);
            long next = GameColorHold.NextEnd(holds, _playerQuiet, now, runs);
            long packed = Volatile.Read(ref _lightbar);
            if (Looks(holds, packed, now)) next = Math.Min(next, now + GameProgramWatch.LookMs);
            if (packed == 0 || GameColorHold.AllOver(holds, _quiet, now, runs)) return next;
            Unpack(packed, out long tick, out _);
            if (now - tick < GameLightbarCapture.GraceMs) next = Math.Min(next, tick + GameLightbarCapture.GraceMs);
            return Math.Min(next, GameColorHold.NextEnd(holds, _quiet, now, runs));
        }

        /// <summary>What the slot's devices show of the game's lights
        /// now.</summary>
        internal GameLightState State(long now)
        {
            bool runs = GameRuns;
            int holds = Volatile.Read(ref _holds);
            int players = GameColorHold.LeftCount(holds, _playerQuiet, now, runs);
            long packed = Volatile.Read(ref _lightbar);
            int colors = packed == 0 ? 0 : GameColorHold.LeftCount(holds, _quiet, now, runs);
            if (colors == 0) return new GameLightState(GameLightbarPhase.None, 0, players);
            Unpack(packed, out long tick, out _);
            return new GameLightState(
                now - tick < GameLightbarCapture.GraceMs ? GameLightbarPhase.Fresh : GameLightbarPhase.Held,
                colors, players);
        }

        /// <summary>The game's color right now, if it wrote within the grace
        /// window, and the last color it wrote, while a device that keeps it
        /// for <paramref name="holdSeconds"/> still shows it. Colors are
        /// 0x00RRGGBB.</summary>
        public void Read(long now, int holdSeconds, out int? fresh, out int? last)
        {
            fresh = null;
            last = null;
            long packed = Volatile.Read(ref _lightbar);
            if (packed == 0 || GameColorHold.Over(holdSeconds, _quiet, now, GameRuns)) return;
            Unpack(packed, out long tick, out int rgb);
            last = rgb;
            if (now - tick < GameLightbarCapture.GraceMs) fresh = rgb;
        }

        private static long Pack(long tick, int rgb) => (Math.Max(tick, 1) << 24) | (long)(rgb & 0xFFFFFF);

        private static void Unpack(long packed, out long tick, out int rgb)
        {
            tick = packed >> 24;
            rgb = (int)(packed & 0xFFFFFF);
        }
    }

    internal enum GameLightbarPhase
    {
        /// <summary>No game color: never written, cleared, or lapsed.</summary>
        None,
        /// <summary>Written within the grace window: the game's color wins.</summary>
        Fresh,
        /// <summary>Past the grace window with the game still there.</summary>
        Held,
    }

    /// <summary>What a slot's devices show of a game's lights.</summary>
    /// <param name="Phase">The color's phase.</param>
    /// <param name="ColorHolds">How many of the slot's holds still keep the
    /// color.</param>
    /// <param name="PlayerHolds">How many still keep the game's player
    /// lights.</param>
    internal readonly record struct GameLightState(GameLightbarPhase Phase, int ColorHolds, int PlayerHolds);

    /// <summary>
    /// Which virtual controller's game color each slot shows (#494), for the
    /// mice, keyboards and lighting rows assigned to it.
    ///
    /// <para>The DualSense's rules, applied per slot: a write counts as the
    /// game's for <see cref="GraceMs"/>, after which a device left at the
    /// player-number default keeps the game's last color for as long as its
    /// Keep the Game's Color choice says (#629), counted over the silence
    /// between the game's valid frames. The default is
    /// <see cref="LapseMs"/>.</para>
    ///
    /// <para>A dispatcher computes colors only when it runs, and a slot whose
    /// devices are not animated may not run again for a long time. So a new
    /// color asks that slot's dispatcher for a pass over them
    /// (<see cref="UserEffectsDispatcher.RequestPeripheralRefresh"/>) on the
    /// output reader thread. The end of the grace window and the end of each
    /// hold ask for the slot's Sony pads too
    /// (<see cref="UserEffectsDispatcher.RequestFullRefresh"/>), whose player
    /// color comes back by itself then, from a watcher that looks when one is
    /// due and sleeps while no slot holds a game's light. The watcher looked
    /// every 250 ms while any controller was registered, a game or
    /// not.</para>
    /// </summary>
    internal static class GameLightbarCapture
    {
        /// <summary>How long a write counts as the game's: the DualSense
        /// mirror's <c>ExternalSubsystemGraceMs</c>.</summary>
        internal const long GraceMs = 1500;

        /// <summary>How long a color nobody chose a length for outlasts the
        /// game's last valid frame.</summary>
        internal const long LapseMs = GameColorHold.DefaultSeconds * 1000L;

        private static int s_looks;

        /// <summary>The watcher's looks so far, for the tests.</summary>
        internal static int Looks => Volatile.Read(ref s_looks);

        private static readonly GameLightbar[] s_bySlot = new GameLightbar[InputManager.MaxPads];
        private static readonly object s_watchLock = new();
        private static Timer s_watch;
        private static int s_watchBusy;

        /// <summary>A controller took this slot: created there, or moved
        /// there by a reorder.</summary>
        public static void Publish(int padIndex, GameLightbar source)
        {
            if ((uint)padIndex >= (uint)s_bySlot.Length || source == null) return;
            Volatile.Write(ref s_bySlot[padIndex], source);
            ArmWatch();
        }

        /// <summary>A controller left this slot. A controller that already
        /// took its place in a swap keeps it.</summary>
        public static void Withdraw(int padIndex, GameLightbar source)
        {
            if ((uint)padIndex >= (uint)s_bySlot.Length || source == null) return;
            if (Interlocked.CompareExchange(ref s_bySlot[padIndex], null, source) != source) return;
            UserEffectsDispatcher.RequestPeripheralRefresh(padIndex);
            lock (s_watchLock)
            {
                for (int i = 0; i < s_bySlot.Length; i++)
                    if (Volatile.Read(ref s_bySlot[i]) != null) return;
                s_watch?.Dispose();
                s_watch = null;
            }
        }

        /// <summary>A controller went away for good: every slot it still fed
        /// lets it go.</summary>
        public static void WithdrawEverywhere(GameLightbar source)
        {
            if (source == null) return;
            for (int pad = 0; pad < s_bySlot.Length; pad++)
                if (Volatile.Read(ref s_bySlot[pad]) == source) Withdraw(pad, source);
            source.Stop();
        }

        /// <summary>The slot's devices changed, so the next color is a fresh
        /// claim, the DualSense mirror's rule for an assignment change.</summary>
        public static void Forget(int padIndex)
        {
            if ((uint)padIndex >= (uint)s_bySlot.Length) return;
            Volatile.Read(ref s_bySlot[padIndex])?.Clear();
            ArmWatch();
        }

        /// <summary>The slot's game color for a device that keeps it for
        /// <paramref name="holdSeconds"/>.</summary>
        public static void Read(int padIndex, long nowMs, int holdSeconds, out int? fresh, out int? last)
        {
            fresh = null;
            last = null;
            if ((uint)padIndex >= (uint)s_bySlot.Length) return;
            Volatile.Read(ref s_bySlot[padIndex])?.Read(nowMs, holdSeconds, out fresh, out last);
        }

        /// <summary>The holds the slot's devices use, from the pass that read
        /// their settings. The controller keeps them when it moves to another
        /// slot, whose first pass tells it the ones there.</summary>
        internal static void SetHolds(int padIndex, int set)
        {
            if ((uint)padIndex >= (uint)s_bySlot.Length) return;
            var source = Volatile.Read(ref s_bySlot[padIndex]);
            if (source != null && source.SetHolds(set, Environment.TickCount64)) ArmWatch();
        }

        /// <summary>Whether the slot's game is known and still runs.</summary>
        internal static bool GameRuns(int padIndex)
            => (uint)padIndex < (uint)s_bySlot.Length && Volatile.Read(ref s_bySlot[padIndex])?.GameRuns == true;

        /// <summary>A new game color on this slot. Called from the output
        /// reader thread, which only queues the dispatcher's pass.</summary>
        public static void NotifyChanged(int padIndex)
        {
            UserEffectsDispatcher.RequestPeripheralRefresh(padIndex);
            ArmWatch();
        }

        /// <summary>How long until the watcher must look: at once while what
        /// a slot shows differs from what was last reported, else at the
        /// soonest change any slot's lights are due, and never while no slot
        /// holds a game's light.</summary>
        internal static int NextWatchMs(long now)
        {
            long next = long.MaxValue;
            for (int pad = 0; pad < s_bySlot.Length; pad++)
            {
                var source = Volatile.Read(ref s_bySlot[pad]);
                if (source == null) continue;
                if (source.State(now) != source.Reported) return 1;
                next = Math.Min(next, source.NextChangeAt(now));
            }
            return next == long.MaxValue ? Timeout.Infinite : (int)Math.Clamp(next - now, 1, int.MaxValue);
        }

        /// <summary>Arms the watcher's one tick for <see cref="NextWatchMs"/>,
        /// under the lock, so the last arm reads the newest colors. A game's
        /// close arms it too, on the thread pool.</summary>
        internal static void ArmWatch()
        {
            lock (s_watchLock)
            {
                int due = NextWatchMs(Environment.TickCount64);
                if (due == Timeout.Infinite)
                {
                    s_watch?.Change(Timeout.Infinite, Timeout.Infinite);
                    return;
                }
                s_watch ??= new Timer(_ => Watch(), null, Timeout.Infinite, Timeout.Infinite);
                s_watch.Change(due, Timeout.Infinite);
            }
        }

        private static void Watch()
        {
            // Timer callbacks overlap when one runs long. What each
            // controller last reported belongs to one pass at a time.
            if (Interlocked.Exchange(ref s_watchBusy, 1) != 0) return;
            Interlocked.Increment(ref s_looks);
            try
            {
                long now = Environment.TickCount64;
                // The reports are written under the lock ArmWatch reads them
                // under, and the refreshes go out after it is let go. A bit
                // per slot, InputManager.MaxPads of them.
                int refresh = 0;
                lock (s_watchLock)
                {
                    for (int pad = 0; pad < s_bySlot.Length; pad++)
                    {
                        var source = Volatile.Read(ref s_bySlot[pad]);
                        if (source == null) continue;
                        source.LookForGame(now);
                        var state = source.State(now);
                        var was = source.Reported;
                        if (state == was) continue;
                        // A color that is over stays where it is. The silence
                        // that ended it is remembered, so no later frame
                        // revives it, and a clear from here could erase one
                        // the game wrote between this read and the clear.
                        source.Reported = state;
                        // A fresh color is reported by the capture itself.
                        if ((state.Phase != was.Phase && state.Phase != GameLightbarPhase.Fresh)
                            || state.ColorHolds < was.ColorHolds
                            || state.PlayerHolds < was.PlayerHolds)
                            refresh |= 1 << pad;
                    }
                }
                for (int pad = 0; pad < s_bySlot.Length; pad++)
                    if ((refresh & (1 << pad)) != 0) UserEffectsDispatcher.RequestFullRefresh(pad);
            }
            catch
            {
                // A timer callback must never take the process down.
            }
            finally
            {
                Volatile.Write(ref s_watchBusy, 0);
            }
            ArmWatch();
        }

        /// <summary>Test seam: forgets every slot and stops the watcher.</summary>
        internal static void ResetForTest()
        {
            for (int i = 0; i < s_bySlot.Length; i++) Interlocked.Exchange(ref s_bySlot[i], null)?.Stop();
            lock (s_watchLock)
            {
                s_watch?.Dispose();
                s_watch = null;
            }
        }
    }
}
