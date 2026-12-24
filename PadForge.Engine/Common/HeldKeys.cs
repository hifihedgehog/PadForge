using System;

namespace PadForge.Engine.Common
{
    /// <summary>
    /// What the keys that are down went down as, by their place on the keyboard.
    /// Windows may call a key something else by the time it repeats or comes up.
    /// Ctrl makes Break of Pause and of Scroll Lock, and Pause of Num Lock. Shift
    /// and Num Lock make arrows of the digits of the number pad
    /// (<see cref="NumberPad"/>). Another keyboard layout has other letters. The
    /// up was then that of a key that had not gone down, and the mapping of the
    /// one that had stayed pressed. So a key keeps its first name until it is up.
    /// </summary>
    internal sealed class HeldKeys
    {
        // By place (InputCapture.PlaceOf). 0 where nothing is down.
        private readonly byte[] _as = new byte[InputCapture.Places];

        /// <summary>The index (<see cref="RawInputListener.KeyIndex"/>) that what
        /// is down at a place went down with, or 0.</summary>
        internal int At(int place) => _as[place];

        /// <summary>An event of the key at a place. The answer is the index that
        /// it went down with. When nothing is down there, that is
        /// <paramref name="name"/>.</summary>
        internal int Take(int place, int name, bool isDown)
        {
            int key = At(place) != 0 ? At(place) : name;
            Put(place, isDown ? key : 0);
            return key;
        }

        /// <summary>A key without a place is known by its name alone.</summary>
        internal void Put(int place, int key)
        {
            if (place != 0) _as[place] = (byte)key;
        }

        internal void Clear() => Array.Clear(_as);

        /// <summary>Forgets what is not down any more.</summary>
        internal void Keep(bool[] down)
        {
            for (int place = 0; place < _as.Length; place++)
                if (!down[_as[place]]) _as[place] = 0;
        }
    }
}
