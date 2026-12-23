using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace PadForge.Services
{
    /// <summary>Where the profile, controller, device and shift-layer
    /// overlays show (#623). Saved as its number. The Menu Overlay is a
    /// picture and always shows in PadForge's window.</summary>
    public enum OverlayOutput
    {
        /// <summary>PadForge's own window at the bottom of the screen.</summary>
        Window = 0,
        /// <summary>RivaTuner Statistics Server's on-screen display, which
        /// draws inside a game in exclusive fullscreen.</summary>
        RivaTuner = 1,
        /// <summary>Both at once.</summary>
        Both = 2,
    }

    /// <summary>One line handed to RivaTuner: its words, and its color as
    /// 0xRRGGBB, or null for RivaTuner's own color.</summary>
    internal readonly record struct RtssLine(string Text, int? Rgb = null);

    /// <summary>
    /// Writes PadForge's overlays into RivaTuner Statistics Server's
    /// on-screen display (#610, #623), for a game in exclusive fullscreen
    /// where PadForge's own window cannot show. RivaTuner keeps its display's
    /// text in the shared memory <c>RTSSSharedMemoryV2</c>, an array of
    /// entries each client claims by its owner name. The layout and the
    /// protocol are the RivaTuner SDK's (<c>RTSSSharedMemory.h</c>, v2.20 as
    /// CapFrameX carries it), written as CapFrameX's RTSSCoreControl.cpp
    /// (UpdateOSD, ReleaseOSD) and RTSSSharedMemoryNET's OSD.cpp (Update,
    /// the finalizer) write it. HandheldCompanion and steam-deck-tools drive
    /// RivaTuner the same way through RTSSSharedMemoryNET.
    ///
    /// <para>Each write opens the mapping, writes and lets it go, as both do,
    /// so nothing stays open while no overlay shows. A write that finds no
    /// RivaTuner, or a header that is not RivaTuner's, does nothing. Nothing
    /// polls, except that while a shift layer set to stay shows through
    /// RivaTuner, its entry is read once a second and the line written again
    /// when the entry does not hold it (ShiftLayerFlyout.KeepAlive).</para>
    /// </summary>
    internal sealed unsafe class RtssOverlay
    {
        /// <summary>The mapping RivaTuner makes when it starts.</summary>
        internal const string MappingName = "RTSSSharedMemoryV2";

        /// <summary>The owner name of PadForge's entry.</summary>
        internal const string Owner = "PadForge";

        /// <summary>The header's signature while RivaTuner's memory is
        /// valid: the multi-character constant 'RTSS' as MSVC packs it, which
        /// reads "SSTR" byte by byte. RivaTuner writes 0xDEAD there when it
        /// exits, and the section outlives it while a process it hooked still
        /// maps it (RTSSCoreControl.cpp, IsSharedMemoryAvailable).</summary>
        internal const uint Signature = 0x52545353;

        /// <summary>The first version of the v2 layout.</summary>
        internal const uint Version2 = 0x00020000;

        /// <summary>v2.7: the 4,096-byte text field szOSDEx.</summary>
        internal const uint VersionTextEx = 0x00020007;

        /// <summary>v2.11: format tags such as &lt;C=RRGGBB&gt;.</summary>
        internal const uint VersionTags = 0x0002000B;

        /// <summary>v2.14: the dwBusy lock.</summary>
        internal const uint VersionBusy = 0x0002000E;

        /// <summary>v2.20: the 32,768-byte text field szOSDEx2.</summary>
        internal const uint VersionTextEx2 = 0x00020014;

        // The header, RTSS_SHARED_MEMORY: dwSignature, dwVersion, the
        // application array's three fields, then the OSD array's.
        internal const int SignatureAt = 0;
        internal const int VersionAt = 4;
        internal const int EntrySizeAt = 20;
        internal const int ArrayAt = 24;
        internal const int ArraySizeAt = 28;
        internal const int FrameAt = 32;
        internal const int BusyAt = 36;
        internal const int HeaderBytes = 40;

        // One entry, RTSS_SHARED_MEMORY_OSD_ENTRY. The offsets CapFrameX
        // pins with static_assert (RTSSCoreControl.cpp:37-42).
        internal const int TextAt = 0, TextBytes = 256;
        internal const int OwnerAt = 256, OwnerBytes = 256;
        internal const int TextExAt = 512, TextExBytes = 4096;
        internal const int TextEx2At = 266752, TextEx2Bytes = 32768;

        /// <summary>How long a write waits for RivaTuner's renderer to let
        /// go of the lock. CapFrameX skips a write while the lock is held,
        /// because it writes again a moment later. PadForge writes once for
        /// each overlay, so it tries again for a few milliseconds, on the
        /// interface's thread.</summary>
        internal const int BusyWaitMs = 8;

        private readonly string _mappingName;

        internal RtssOverlay(string mappingName = MappingName) => _mappingName = mappingName;

        /// <summary>The wait for the lock, <see cref="BusyWaitMs"/> but in a
        /// test that lets the lock go on its own clock.</summary>
        internal int WaitMs { get; init; } = BusyWaitMs;

        /// <summary>The test host never reaches RivaTuner's own memory: the
        /// vendor gate refuses that name, and a test hands a name of its
        /// own.</summary>
        private bool Refused => PadForge.Engine.Common.VendorProgramGate.Refuses && _mappingName == MappingName;

        /// <summary>Whether RivaTuner runs: its memory is there with a valid
        /// header.</summary>
        internal bool IsRunning()
        {
            if (Refused) return false;
            try
            {
                using var map = MemoryMappedFile.OpenExisting(_mappingName, MemoryMappedFileRights.Read);
                using var view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
                return view.Capacity >= HeaderBytes
                    && view.ReadUInt32(SignatureAt) == Signature
                    && view.ReadUInt32(VersionAt) >= Version2;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return false;
            }
        }

        /// <summary>Writes the lines into PadForge's entry, claiming one
        /// first if it has none. False when RivaTuner does not run, its
        /// header is not valid, every entry is taken, or its renderer held
        /// the lock for the whole wait.</summary>
        internal bool Show(IReadOnlyList<RtssLine> lines)
        {
            if (lines == null || lines.Count == 0) return Clear();
            return Use((p, header) =>
            {
                byte[] text = Encode(Format(lines, header.Version));
                return WriteEntry(p, header, text, WaitMs);
            });
        }

        /// <summary>Reads whether PadForge's entry holds these lines now and
        /// writes them when it does not, in one open of the mapping. A
        /// RivaTuner that started again since the last write has an empty
        /// array, and its entry is claimed again. False as for
        /// <see cref="Show"/>.</summary>
        internal bool Ensure(IReadOnlyList<RtssLine> lines)
            => Use((p, header) =>
            {
                byte[] text = Encode(Format(lines, header.Version));
                return HeldBy(p, header, text) || WriteEntry(p, header, text, WaitMs);
            });

        /// <summary>Whether the entry PadForge owns holds the text as
        /// <see cref="WriteString"/> leaves it.</summary>
        private static bool HeldBy(byte* p, Header header, byte[] text)
        {
            var (at, bytes) = TextField(header.Version, header.EntrySize);
            int n = Math.Min(text.Length, bytes - 1);
            for (int i = 1; i < header.Count; i++)
            {
                byte* entry = p + header.Array + (long)i * header.EntrySize;
                if (!OwnedBy(entry, Owner)) continue;
                return new ReadOnlySpan<byte>(entry + at, n).SequenceEqual(new ReadOnlySpan<byte>(text, 0, n))
                    && entry[at + n] == 0;
            }
            return false;
        }

        /// <summary>Empties every entry PadForge owns, as ReleaseOSD and
        /// OSD's finalizer do: the whole entry zeroed, which gives it back,
        /// and the frame counter moved so RivaTuner draws again. Also clears
        /// an entry a crash of PadForge left behind.</summary>
        internal bool Clear()
            => Use((p, header) =>
            {
                bool any = false;
                for (int i = 1; i < header.Count; i++)
                {
                    byte* entry = p + header.Array + (long)i * header.EntrySize;
                    if (!OwnedBy(entry, Owner)) continue;
                    new Span<byte>(entry, header.EntrySize).Clear();
                    Interlocked.Increment(ref *(int*)(p + FrameAt));
                    any = true;
                }
                return any;
            });

        /// <summary>What the header says, read once a write.</summary>
        private readonly struct Header
        {
            public Header(uint version, int entrySize, long array, int count)
            {
                Version = version;
                EntrySize = entrySize;
                Array = array;
                Count = count;
            }

            public uint Version { get; }
            public int EntrySize { get; }
            public long Array { get; }
            public int Count { get; }
        }

        private delegate bool Work(byte* p, Header header);

        /// <summary>Opens the mapping, checks the header and the array lie
        /// inside it, runs the work and lets the mapping go.</summary>
        private bool Use(Work work)
        {
            if (Refused) return false;
            MemoryMappedFile map;
            try
            {
                map = MemoryMappedFile.OpenExisting(_mappingName, MemoryMappedFileRights.ReadWrite);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return false;
            }
            using (map)
            {
                MemoryMappedViewAccessor view;
                try
                {
                    view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.ReadWrite);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    return false;
                }
                using (view)
                {
                    var handle = view.SafeMemoryMappedViewHandle;
                    byte* p = null;
                    handle.AcquirePointer(ref p);
                    try
                    {
                        p += view.PointerOffset;
                        if (!ReadHeader(p, view.Capacity, out var header)) return false;
                        return work(p, header);
                    }
                    finally
                    {
                        handle.ReleasePointer();
                    }
                }
            }
        }

        /// <summary>The header, when it is RivaTuner's v2 layout and every
        /// entry lies inside the mapping. An entry shorter than the owner
        /// field is no layout PadForge writes.</summary>
        private static bool ReadHeader(byte* p, long capacity, out Header header)
        {
            header = default;
            if (capacity < HeaderBytes) return false;
            if (*(uint*)(p + SignatureAt) != Signature) return false;
            uint version = *(uint*)(p + VersionAt);
            if (version < Version2) return false;
            uint entrySize = *(uint*)(p + EntrySizeAt);
            uint array = *(uint*)(p + ArrayAt);
            uint count = *(uint*)(p + ArraySizeAt);
            if (entrySize < OwnerAt + OwnerBytes || entrySize > int.MaxValue) return false;
            if (array < HeaderBytes || (long)array + (long)count * entrySize > capacity) return false;
            header = new Header(version, (int)entrySize, array, (int)Math.Min(count, (uint)int.MaxValue));
            return true;
        }

        /// <summary>The text field a server offers: the largest its version
        /// has and its entries hold (RTSSCoreControl.cpp, GetOSDTextSlot).
        /// The version alone is not enough, since the stride is the running
        /// server's own and a field past it would write into the next
        /// entry.</summary>
        internal static (int At, int Bytes) TextField(uint version, int entrySize)
        {
            if (version >= VersionTextEx2 && entrySize >= TextEx2At + TextEx2Bytes) return (TextEx2At, TextEx2Bytes);
            if (version >= VersionTextEx && entrySize >= TextExAt + TextExBytes) return (TextExAt, TextExBytes);
            return (TextAt, TextBytes);
        }

        /// <summary>The two passes of UpdateOSD and OSD.Update, from entry 1,
        /// since entry 0 belongs to the primary client (MSI Afterburner): the
        /// entry PadForge owns, else the first empty one, claimed. Then the
        /// text, under the lock from v2.14, and the frame counter
        /// moved.</summary>
        private static bool WriteEntry(byte* p, Header header, byte[] text, int waitMs)
        {
            byte* entry = null;
            for (int pass = 0; pass < 2 && entry == null; pass++)
            {
                for (int i = 1; i < header.Count; i++)
                {
                    byte* candidate = p + header.Array + (long)i * header.EntrySize;
                    if (pass == 1 && candidate[OwnerAt] == 0)
                        WriteString(candidate + OwnerAt, OwnerBytes, Encoding.ASCII.GetBytes(Owner));
                    if (OwnedBy(candidate, Owner))
                    {
                        entry = candidate;
                        break;
                    }
                }
            }
            if (entry == null) return false;

            var (at, bytes) = TextField(header.Version, header.EntrySize);
            if (header.Version >= VersionBusy)
            {
                // Bit 0 of dwBusy, taken with one atomic test and set
                // (_interlockedbittestandset in UpdateOSD) and given back
                // after the write.
                ref int busy = ref *(int*)(p + BusyAt);
                var wait = Stopwatch.StartNew();
                while ((Interlocked.Or(ref busy, 1) & 1) != 0)
                {
                    if (wait.ElapsedMilliseconds >= waitMs) return false;
                    Thread.SpinWait(64);
                }
                try
                {
                    WriteString(entry + at, bytes, text);
                }
                finally
                {
                    Interlocked.And(ref busy, ~1);
                }
            }
            else
            {
                WriteString(entry + at, bytes, text);
            }
            Interlocked.Increment(ref *(int*)(p + FrameAt));
            return true;
        }

        /// <summary>strncpy_s(field, size, text, size - 1): at most one byte
        /// less than the field, then the terminating zero.</summary>
        private static void WriteString(byte* field, int size, byte[] text)
        {
            int n = Math.Min(text.Length, size - 1);
            new ReadOnlySpan<byte>(text, 0, n).CopyTo(new Span<byte>(field, n));
            field[n] = 0;
        }

        /// <summary>Whether an entry's owner reads the name exactly.</summary>
        private static bool OwnedBy(byte* entry, string owner)
        {
            for (int i = 0; i < owner.Length; i++)
                if (entry[OwnerAt + i] != (byte)owner[i]) return false;
            return entry[OwnerAt + owner.Length] == 0;
        }

        /// <summary>The entry's text: one line under the next, each in its
        /// color from v2.11 (&lt;C=RRGGBB&gt;, back to RivaTuner's own with
        /// &lt;C&gt;, as RTSSCoreControl.cpp writes a colored value). A
        /// &lt; or &gt; in a name is left out, so RivaTuner never reads a
        /// device's or a profile's name as a tag.</summary>
        internal static string Format(IReadOnlyList<RtssLine> lines, uint version)
        {
            var sb = new StringBuilder();
            bool tags = version >= VersionTags;
            foreach (var line in lines)
            {
                if (string.IsNullOrEmpty(line.Text)) continue;
                string words = line.Text.Replace("<", string.Empty).Replace(">", string.Empty)
                    .Replace('\r', ' ').Replace('\n', ' ');
                if (sb.Length > 0) sb.Append('\n');
                if (tags && line.Rgb is int rgb)
                    sb.Append("<C=").Append((rgb & 0xFFFFFF).ToString("X6")).Append('>').Append(words).Append("<C>");
                else
                    sb.Append(words);
            }
            return sb.ToString();
        }

        /// <summary>The text in the system's ANSI code page, the encoding the
        /// SDK's char fields take, through the call RTSSSharedMemoryNET makes
        /// (Marshal::StringToHGlobalAnsi). A letter the code page lacks
        /// becomes a question mark.</summary>
        internal static byte[] Encode(string text)
        {
            IntPtr ansi = Marshal.StringToHGlobalAnsi(text ?? string.Empty);
            try
            {
                int n = 0;
                while (Marshal.ReadByte(ansi, n) != 0) n++;
                var bytes = new byte[n];
                Marshal.Copy(ansi, bytes, 0, n);
                return bytes;
            }
            finally
            {
                Marshal.FreeHGlobal(ansi);
            }
        }
    }

    /// <summary>
    /// The one RivaTuner entry PadForge's two overlay windows share (#623):
    /// the profile window's line (a profile, the controllers turned on or
    /// off, a device, who watches this PC) and the shift layer's, which a
    /// layer set to stay can keep up beside it. Each window hands its line
    /// here, and the entry holds both, the layer's under the other, and is
    /// cleared once both are gone. Lives on the interface's thread.
    /// </summary>
    internal sealed class RtssLines
    {
        private readonly RtssOverlay _writer;
        private RtssLine? _flyout;
        private RtssLine? _layer;
        private bool _holds;
        private bool _tried;

        internal RtssLines(RtssOverlay writer) => _writer = writer;

        /// <summary>Whether the entry holds a line of PadForge's.</summary>
        internal bool Holds => _holds;

        /// <summary>The profile window's line, or null when it has
        /// gone.</summary>
        internal void SetFlyout(RtssLine? line)
        {
            if (Nullable.Equals(_flyout, line) && (line == null || _holds)) return;
            _flyout = line;
            Push();
        }

        /// <summary>The shift layer's line, or null when it has gone.</summary>
        internal void SetLayer(RtssLine? line)
        {
            if (Nullable.Equals(_layer, line) && (line == null || _holds)) return;
            _layer = line;
            Push();
        }

        /// <summary>Reads RivaTuner's entry and writes the lines again
        /// when it does not hold them, as after RivaTuner starts again or
        /// after a write that found no RivaTuner. Does nothing with no
        /// line.</summary>
        internal void Recheck()
        {
            var lines = new List<RtssLine>(2);
            if (_flyout is RtssLine flyout) lines.Add(flyout);
            if (_layer is RtssLine layer) lines.Add(layer);
            if (lines.Count == 0) return;
            _tried = true;
            _holds = _writer.Ensure(lines);
        }

        /// <summary>Both lines gone and the entry cleared: the engine
        /// stopped, the output left RivaTuner, PadForge closes.</summary>
        internal void ClearAll()
        {
            _flyout = null;
            _layer = null;
            _writer.Clear();
            _holds = false;
            _tried = false;
        }

        private void Push()
        {
            var lines = new List<RtssLine>(2);
            if (_flyout is RtssLine flyout) lines.Add(flyout);
            if (_layer is RtssLine layer) lines.Add(layer);
            if (lines.Count == 0)
            {
                // A write that timed out on the lock has still claimed its
                // entry, as UpdateOSD claims before it locks, so any write
                // since the last clear is cleared.
                if (_tried) _writer.Clear();
                _holds = false;
                _tried = false;
                return;
            }
            _tried = true;
            _holds = _writer.Show(lines);
        }
    }
}
