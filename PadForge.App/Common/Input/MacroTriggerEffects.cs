using System;
using PadForge.ViewModels;

namespace PadForge.Common.Input
{
    /// <summary>
    /// One slot's adaptive trigger programs played by Adaptive Trigger Effect
    /// macro actions (issue #531): an 11-byte block per side, with when it
    /// ends. Step 4b writes it on the poll thread. The effect dispatcher reads
    /// it on its own thread for the Sony pass, and the poll thread reads it
    /// for the Xbox pads that translate trigger vibrations, so every access
    /// takes the lock.
    ///
    /// <para>An effect ends at its time, when the macro that owns it lets its
    /// trigger go (the until-release hold), at a Stop Adaptive Trigger Effect,
    /// with its controller, or with the engine, which drops the whole store,
    /// the macro rumble's rule. One with no time also ends once the slot runs
    /// its macro no more.</para>
    /// </summary>
    public sealed class MacroTriggerEffectState
    {
        private sealed class Entry
        {
            public byte[] Block;
            /// <summary>Environment.TickCount64 at which it ends, long.MaxValue
            /// for the until-release and until-stopped holds.</summary>
            public long UntilMs;
            /// <summary>The macro whose trigger release ends it, or null.</summary>
            public object Owner;
            /// <summary>The macro that plays it, or null when none is
            /// named.</summary>
            public object Holder;
            /// <summary>Its place in the order in which the effects of all
            /// slots began. The last one has the highest.</summary>
            public long Began;
        }

        private static long s_began;
        private readonly object _lock = new();
        private volatile int _slot;
        private Entry _left, _right;
        private volatile bool _any;
        private volatile bool _owned;
        private volatile bool _timed;

        public MacroTriggerEffectState(int slot) => _slot = slot;

        /// <summary>Raised after every change, with the slot. The engine points
        /// it at the dispatcher's wake-up.</summary>
        internal static Action<int> Changed;

        /// <summary>True while either side holds an effect.</summary>
        public bool Any => _any;

        /// <summary>True while an effect waits on its macro's trigger.</summary>
        public bool AnyOwned => _owned;

        /// <summary>True while an effect ends at a time, which keeps the
        /// dispatcher's writer running to write its end.</summary>
        public bool AnyTimed => _timed;

        /// <summary>Plays a block on one side or both. <paramref name="untilMs"/>
        /// is long.MaxValue for a hold with no time. <paramref name="owner"/>
        /// is the macro for the until-release hold. <paramref name="holder"/>
        /// is the macro that plays it, whatever ends it.</summary>
        public void Play(byte[] block, MacroTriggerEffectSide side, long untilMs, object owner, object holder = null)
        {
            if (block == null || block.Length < 11) return;
            bool changed = false;
            lock (_lock)
            {
                // A macro that repeats while held plays the same program on
                // every poll. Only a different program wakes the dispatcher:
                // the firmware holds what was written.
                if (side != MacroTriggerEffectSide.Left)
                    changed |= Set(ref _right, block, untilMs, owner, holder);
                if (side != MacroTriggerEffectSide.Right)
                    changed |= Set(ref _left, block, untilMs, owner, holder);
                Recount();
            }
            if (changed) Changed?.Invoke(_slot);
        }

        // Caller holds the lock. True when the side's program changed, or when
        // what was held until stopped got a time.
        private static bool Set(ref Entry entry, byte[] block, long untilMs, object owner, object holder)
        {
            if (entry != null && entry.Owner == owner && block.AsSpan(0, 11).SequenceEqual(entry.Block.AsSpan(0, 11)))
            {
                // A hold that ends at a time now needs the writer awake for its
                // end.
                bool endsNow = entry.UntilMs == long.MaxValue && untilMs != long.MaxValue;
                entry.UntilMs = untilMs;
                entry.Holder = holder;
                return endsNow;
            }
            entry = new Entry { Block = (byte[])block.Clone(), UntilMs = untilMs, Owner = owner, Holder = holder };
            entry.Began = System.Threading.Interlocked.Increment(ref s_began);
            return true;
        }

        /// <summary>Ends what one side holds, or both.</summary>
        public void Stop(MacroTriggerEffectSide side)
        {
            bool changed;
            lock (_lock)
            {
                changed = (side != MacroTriggerEffectSide.Left && _right != null)
                          || (side != MacroTriggerEffectSide.Right && _left != null);
                if (side != MacroTriggerEffectSide.Left) _right = null;
                if (side != MacroTriggerEffectSide.Right) _left = null;
                Recount();
            }
            if (changed) Changed?.Invoke(_slot);
        }

        /// <summary>Ends the effects a macro holds until its trigger releases.</summary>
        public void ReleaseOwner(object owner)
        {
            if (owner == null || !_owned) return;
            bool changed = false;
            lock (_lock)
            {
                if (_right?.Owner == owner) { _right = null; changed = true; }
                if (_left?.Owner == owner) { _left = null; changed = true; }
                if (changed) Recount();
            }
            if (changed) Changed?.Invoke(_slot);
        }

        /// <summary>Ends the effects whose macro is no longer one the slot
        /// runs: deleted, turned off, or swapped out by a profile.</summary>
        public void ReleaseOwnersNotIn(Func<object, bool> stillRuns)
        {
            if (!_owned || stillRuns == null) return;
            bool changed = false;
            lock (_lock)
            {
                if (_right?.Owner != null && !stillRuns(_right.Owner)) { _right = null; changed = true; }
                if (_left?.Owner != null && !stillRuns(_left.Owner)) { _left = null; changed = true; }
                if (changed) Recount();
            }
            if (changed) Changed?.Invoke(_slot);
        }

        /// <summary>Ends the effects with no time whose macro is none of
        /// <paramref name="macros"/>, the ones the slot runs: the step or the
        /// release that ends one never comes then. An effect with a time runs
        /// it out.</summary>
        internal void EndHoldsNotOf(MacroItem[] macros)
        {
            if (!_any) return;
            bool changed = false;
            lock (_lock)
            {
                if (Gone(_right)) { _right = null; changed = true; }
                if (Gone(_left)) { _left = null; changed = true; }
                if (changed) Recount();
            }
            if (changed) Changed?.Invoke(_slot);

            bool Gone(Entry e) => e is { UntilMs: long.MaxValue, Holder: { } holder }
                && (macros == null || Array.IndexOf(macros, holder) < 0);
        }

        public void Clear() => Stop(MacroTriggerEffectSide.Both);

        /// <summary>Hands the effects over once their macros were made anew.
        /// <paramref name="anew"/> gives the new one of each, which plays its
        /// effect from now on.</summary>
        internal void HandOver(Func<object, object> anew)
        {
            lock (_lock)
            {
                if (_right != null) _right.Holder = anew(_right.Holder);
                if (_left != null) _left.Holder = anew(_left.Holder);
            }
        }

        /// <summary>Takes the number its controller has once the controllers
        /// close up. The writers of both numbers hear of what it
        /// holds.</summary>
        internal void MoveTo(int slot)
        {
            int was = _slot;
            _slot = slot;
            if (was == slot || !_any) return;
            Changed?.Invoke(was);
            Changed?.Invoke(slot);
        }

        /// <summary>Copies of the blocks live at <paramref name="nowMs"/>,
        /// null for a side with none. An effect past its time ends here.</summary>
        public void Read(long nowMs, out byte[] left, out byte[] right)
            => Read(nowMs, out left, out right, out _, out _);

        /// <summary>The same with the place of each in the order in which the
        /// effects of all slots began, 0 for a side with none.</summary>
        internal void Read(long nowMs, out byte[] left, out byte[] right, out long leftBegan, out long rightBegan)
        {
            left = right = null;
            leftBegan = rightBegan = 0;
            if (!_any) return;
            bool expired = false;
            lock (_lock)
            {
                if (_right != null && nowMs >= _right.UntilMs) { _right = null; expired = true; }
                if (_left != null && nowMs >= _left.UntilMs) { _left = null; expired = true; }
                if (expired) Recount();
                if (_right != null) (right, rightBegan) = ((byte[])_right.Block.Clone(), _right.Began);
                if (_left != null) (left, leftBegan) = ((byte[])_left.Block.Clone(), _left.Began);
            }
            if (expired) Changed?.Invoke(_slot);
        }

        // Caller holds the lock.
        private void Recount()
        {
            _any = _left != null || _right != null;
            _owned = _left?.Owner != null || _right?.Owner != null;
            _timed = (_left != null && _left.UntilMs != long.MaxValue)
                     || (_right != null && _right.UntilMs != long.MaxValue);
        }
    }
}
