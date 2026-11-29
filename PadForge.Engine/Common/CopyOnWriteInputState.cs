using System;
using System.Threading;

namespace PadForge.Engine
{
    /// <summary>
    /// The Touch Controller device's state (#599) as the touch windows'
    /// thread writes it and the poll thread reads it with no lock: the
    /// copy-on-write way a device that writes its own state keeps it, as
    /// <see cref="ProgramDevice"/> does in its own fields.
    ///
    /// <para>Every change takes <see cref="Gate"/>, clones the state it finds
    /// <see cref="Published"/>, edits the clone and publishes it with
    /// <see cref="PublishHeld"/>, one <c>Volatile.Write</c>. The device's
    /// surface is read and set under the same lock, so a change never lands
    /// on a surface it was not made for. A published state is never changed
    /// again, so the poll thread's one <c>Volatile.Read</c> sees a whole
    /// change or none of it, and copies it into a pooled buffer
    /// (<see cref="ReadPooled"/>) that lives one pass, as every device read
    /// does (<see cref="PooledInputStatePair"/>).</para>
    /// </summary>
    public sealed class CopyOnWriteInputState
    {
        // Not volatile: it is read and written with Volatile by reference,
        // which a volatile field refuses (CS0420), as ProgramDevice notes.
        private CustomInputState _state;
        private readonly object _gate = new object();

        // The poll thread's two buffers. One reader thread by contract.
        private PooledInputStatePair _pool;

        public CopyOnWriteInputState(CustomInputState initial)
        {
            Volatile.Write(ref _state, initial ?? new CustomInputState());
        }

        /// <summary>The lock every change takes.</summary>
        public object Gate => _gate;

        /// <summary>The state last published. Never changed after it was
        /// published: a change clones it first.</summary>
        public CustomInputState Published => Volatile.Read(ref _state);

        /// <summary>Publishes <paramref name="next"/>, the caller holding
        /// <see cref="Gate"/>.</summary>
        public void PublishHeld(CustomInputState next) => Volatile.Write(ref _state, next);

        /// <summary>The poll thread's read: the state last published, copied
        /// into a pooled buffer with no lock taken.</summary>
        public CustomInputState ReadPooled() => CopyPooled(Volatile.Read(ref _state));

        /// <summary>A state copied into the next pooled buffer. The poll
        /// thread only.</summary>
        private CustomInputState CopyPooled(CustomInputState source)
        {
            var dst = _pool.Next();
            source.CopyInto(dst);
            return dst;
        }
    }
}
