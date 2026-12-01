using System;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The RivaTuner writer (#623) against a mapping of the test's own name,
    /// laid out as RivaTuner lays out its own. The header the stand-in gets
    /// is the one RivaTuner 7.3.7 showed on the laptop on 2026-12-01, read
    /// without a write: signature bytes 53 53 54 52, version 2.21, entries of
    /// 299,520 bytes at offset 96, eight of them.
    /// </summary>
    public class RtssOverlayTests
    {
        private const uint V221 = 0x00020015;
        private const int Entry = 299_520;
        private const int ArrayAt = 96;

        /// <summary>A stand-in for RivaTuner's memory.</summary>
        internal sealed class FakeRtss : IDisposable
        {
            public readonly string Name;
            public readonly MemoryMappedFile Map;
            public readonly MemoryMappedViewAccessor View;
            public readonly int EntrySize;
            public readonly int Count;

            public FakeRtss(uint version = V221, int entrySize = Entry, int count = 8, uint signature = RtssOverlay.Signature,
                long? capacity = null, int? declaredCount = null, string name = null)
            {
                Name = name ?? "PadForgeTests.Rtss." + Guid.NewGuid().ToString("N");
                EntrySize = entrySize;
                Count = count;
                long size = capacity ?? ArrayAt + (long)entrySize * count;
                Map = MemoryMappedFile.CreateNew(Name, size);
                View = Map.CreateViewAccessor(0, size);
                View.Write(0, signature);
                View.Write(4, version);
                View.Write(20, entrySize);
                View.Write(24, ArrayAt);
                View.Write(28, declaredCount ?? count);
            }

            public RtssOverlay Writer() => new RtssOverlay(Name);

            public long EntryAt(int i) => ArrayAt + (long)i * EntrySize;

            public string Read(long at, int bytes)
            {
                var buffer = new byte[bytes];
                View.ReadArray(at, buffer, 0, bytes);
                int end = Array.IndexOf(buffer, (byte)0);
                return Encoding.ASCII.GetString(buffer, 0, end < 0 ? bytes : end);
            }

            public void Write(long at, string text)
            {
                var bytes = Encoding.ASCII.GetBytes(text + "\0");
                View.WriteArray(at, bytes, 0, bytes.Length);
            }

            public string OwnerOf(int i) => Read(EntryAt(i) + RtssOverlay.OwnerAt, RtssOverlay.OwnerBytes);

            public void SetOwner(int i, string owner) => Write(EntryAt(i) + RtssOverlay.OwnerAt, owner);

            public string TextEx2Of(int i) => Read(EntryAt(i) + RtssOverlay.TextEx2At, RtssOverlay.TextEx2Bytes);

            public int Frame => View.ReadInt32(RtssOverlay.FrameAt);

            public int Busy
            {
                get => View.ReadInt32(RtssOverlay.BusyAt);
                set => View.Write(RtssOverlay.BusyAt, value);
            }

            public void Dispose()
            {
                View.Dispose();
                Map.Dispose();
            }
        }

        private static readonly RtssLine[] Connected = { new RtssLine("DualSense Wireless Controller connected", 0x37C852) };

        [Fact]
        public void TheLayout_IsTheSdks()
        {
            Assert.Equal((0, 4, 20, 24, 28, 32, 36), (RtssOverlay.SignatureAt, RtssOverlay.VersionAt, RtssOverlay.EntrySizeAt,
                RtssOverlay.ArrayAt, RtssOverlay.ArraySizeAt, RtssOverlay.FrameAt, RtssOverlay.BusyAt));
            Assert.Equal((0, 256, 256, 256, 512, 4096, 266_752, 32_768), (RtssOverlay.TextAt, RtssOverlay.TextBytes,
                RtssOverlay.OwnerAt, RtssOverlay.OwnerBytes, RtssOverlay.TextExAt, RtssOverlay.TextExBytes,
                RtssOverlay.TextEx2At, RtssOverlay.TextEx2Bytes));
            // sizeof(RTSS_SHARED_MEMORY_OSD_ENTRY) in the v2.20 header, the
            // stride RivaTuner 7.3.7 reported.
            Assert.Equal(Entry, RtssOverlay.TextEx2At + RtssOverlay.TextEx2Bytes);
            Assert.Equal("SSTR", Encoding.ASCII.GetString(BitConverter.GetBytes(RtssOverlay.Signature)));
            Assert.Equal("RTSSSharedMemoryV2", RtssOverlay.MappingName);
        }

        [Fact]
        public void AFirstWrite_ClaimsTheFirstFreeEntryAfterTheFirst()
        {
            using var rtss = new FakeRtss();
            Assert.True(rtss.Writer().IsRunning());
            Assert.True(rtss.Writer().Show(Connected));
            Assert.Equal("", rtss.OwnerOf(0));
            Assert.Equal("PadForge", rtss.OwnerOf(1));
            Assert.Equal("<C=37C852>DualSense Wireless Controller connected<C>", rtss.TextEx2Of(1));
            // The smaller fields are left as they were, as the SDK's own
            // client and CapFrameX leave them.
            Assert.Equal("", rtss.Read(rtss.EntryAt(1) + RtssOverlay.TextAt, RtssOverlay.TextBytes));
            Assert.Equal("", rtss.Read(rtss.EntryAt(1) + RtssOverlay.TextExAt, RtssOverlay.TextExBytes));
            Assert.Equal(1, rtss.Frame);
            Assert.Equal(0, rtss.Busy);
        }

        [Fact]
        public void AWrite_FindsItsOwnEntryFirst_AndPassesOthers()
        {
            using var rtss = new FakeRtss();
            rtss.SetOwner(1, "Other");
            rtss.SetOwner(3, "PadForge");
            Assert.True(rtss.Writer().Show(Connected));
            Assert.Equal("", rtss.OwnerOf(2));
            Assert.Equal("", rtss.TextEx2Of(2));
            Assert.Equal("<C=37C852>DualSense Wireless Controller connected<C>", rtss.TextEx2Of(3));
            Assert.Equal("", rtss.TextEx2Of(1));

            Assert.True(rtss.Writer().Show(new[] { new RtssLine("Profile: Racing") }));
            Assert.Equal("Profile: Racing", rtss.TextEx2Of(3));
            Assert.Equal("", rtss.OwnerOf(2));
            Assert.Equal(2, rtss.Frame);
        }

        [Fact]
        public void EveryEntryTaken_WritesNothing()
        {
            using var rtss = new FakeRtss();
            for (int i = 1; i < rtss.Count; i++) rtss.SetOwner(i, "Other" + i);
            Assert.False(rtss.Writer().Show(Connected));
            Assert.Equal("", rtss.OwnerOf(0));
            Assert.Equal(0, rtss.Frame);
        }

        [Fact]
        public void TheLock_HeldPastTheWait_SkipsTheWrite_AndIsLeftToItsHolder()
        {
            using var rtss = new FakeRtss();
            rtss.Busy = 1;
            var started = System.Diagnostics.Stopwatch.StartNew();
            Assert.False(rtss.Writer().Show(Connected));
            Assert.True(started.ElapsedMilliseconds >= RtssOverlay.BusyWaitMs - 1);
            Assert.Equal(1, rtss.Busy);
            Assert.Equal("", rtss.TextEx2Of(1));
            Assert.Equal(0, rtss.Frame);
        }

        [Fact]
        public void TheLock_LetGoWithinTheWait_LetsTheWriteThrough()
        {
            using var rtss = new FakeRtss();
            rtss.Busy = 1;
            var release = new Thread(() =>
            {
                Thread.Sleep(30);
                rtss.Busy = 0;
            });
            var started = System.Diagnostics.Stopwatch.StartNew();
            release.Start();
            Assert.True(new RtssOverlay(rtss.Name) { WaitMs = 5000 }.Show(Connected));
            // It waited for the lock, took it, wrote and gave it back.
            Assert.True(started.ElapsedMilliseconds >= 25);
            release.Join();
            Assert.Equal(0, rtss.Busy);
            Assert.Equal("<C=37C852>DualSense Wireless Controller connected<C>", rtss.TextEx2Of(1));
            Assert.Equal(1, rtss.Frame);
        }
        [Fact]
        public void BeforeV214_TheLockIsNotTouched()
        {
            using var rtss = new FakeRtss(version: 0x0002000D);
            rtss.Busy = 1;
            Assert.True(rtss.Writer().Show(Connected));
            Assert.Equal(1, rtss.Busy);
            Assert.Equal(1, rtss.Frame);
        }

        [Theory]
        [InlineData(0x00020015u, Entry, RtssOverlay.TextEx2At)]
        [InlineData(0x00020014u, Entry, RtssOverlay.TextEx2At)]
        [InlineData(0x00020013u, Entry, RtssOverlay.TextExAt)]
        [InlineData(0x00020015u, Entry - 1, RtssOverlay.TextExAt)]
        [InlineData(0x00020015u, 4608, RtssOverlay.TextExAt)]
        [InlineData(0x00020007u, 4608, RtssOverlay.TextExAt)]
        [InlineData(0x00020007u, 4607, RtssOverlay.TextAt)]
        [InlineData(0x00020006u, Entry, RtssOverlay.TextAt)]
        public void TheTextField_FollowsTheVersionAndTheStride(uint version, int entrySize, int field)
            => Assert.Equal(field, RtssOverlay.TextField(version, entrySize).At);

        [Fact]
        public void AShortStride_WritesInsideItsEntry_AndNeverPastIt()
        {
            using var rtss = new FakeRtss(entrySize: 4608, count: 4);
            rtss.SetOwner(2, "Next");
            string longWords = new string('x', 5000);
            Assert.True(rtss.Writer().Show(new[] { new RtssLine(longWords) }));
            // szOSDEx takes 4,095 letters and its zero, and the next entry's
            // owner is where it was.
            Assert.Equal(new string('x', 4095), rtss.Read(rtss.EntryAt(1) + RtssOverlay.TextExAt, RtssOverlay.TextExBytes));
            Assert.Equal("Next", rtss.OwnerOf(2));
        }

        [Fact]
        public void Clear_ZeroesItsOwnEntries_AndNoOther()
        {
            using var rtss = new FakeRtss();
            rtss.SetOwner(1, "Other");
            rtss.Write(rtss.EntryAt(1) + RtssOverlay.TextEx2At, "theirs");
            // An entry a crash of PadForge left, with text in its buffer too.
            rtss.SetOwner(2, "PadForge");
            rtss.Write(rtss.EntryAt(2) + RtssOverlay.TextEx2At, "left behind");
            rtss.View.Write(rtss.EntryAt(2) + 5000, (byte)7);

            Assert.True(rtss.Writer().Clear());
            Assert.Equal("", rtss.OwnerOf(2));
            Assert.Equal("", rtss.TextEx2Of(2));
            Assert.Equal(0, rtss.View.ReadByte(rtss.EntryAt(2) + 5000));
            Assert.Equal("Other", rtss.OwnerOf(1));
            Assert.Equal("theirs", rtss.TextEx2Of(1));
            Assert.Equal(1, rtss.Frame);

            // Nothing of PadForge's left: nothing to do, and RivaTuner is not
            // asked to draw again.
            Assert.False(rtss.Writer().Clear());
            Assert.Equal(1, rtss.Frame);
        }

        [Theory]
        [InlineData(0xDEADu, 0x00020015u, 8, false)]
        [InlineData(RtssOverlay.Signature, 0x00010001u, 8, false)]
        [InlineData(RtssOverlay.Signature, 0x00020015u, 9, true)]
        public void AHeaderThatIsNotRivaTunersOrDoesNotFit_IsLeftAlone(uint signature, uint version, int declared, bool running)
        {
            // The first is RivaTuner's memory after it exits, the second a v1
            // layout, the third a header that says nine entries where eight
            // fit.
            using var rtss = new FakeRtss(signature: signature, version: version, declaredCount: declared);
            Assert.Equal(running, rtss.Writer().IsRunning());
            Assert.False(rtss.Writer().Show(Connected));
            Assert.False(rtss.Writer().Clear());
            Assert.Equal("", rtss.OwnerOf(1));
            Assert.Equal(0, rtss.Frame);
        }
        [Fact]
        public void NoMapping_IsNoRivaTuner()
        {
            var writer = new RtssOverlay("PadForgeTests.Rtss.None." + Guid.NewGuid().ToString("N"));
            Assert.False(writer.IsRunning());
            Assert.False(writer.Show(Connected));
            Assert.False(writer.Clear());
        }

        /// <summary>The test host never opens RivaTuner's own memory, though
        /// RivaTuner may run on the bench: the vendor gate refuses its
        /// name.</summary>
        [Fact]
        public void TheTestHost_NeverOpensRivaTunersOwnMemory()
        {
            var writer = new RtssOverlay();
            Assert.False(writer.IsRunning());
            Assert.False(writer.Show(Connected));
            Assert.False(writer.Clear());
        }

        [Fact]
        public void Format_ColorsEachLineFromV211_AndDropsTagLetters()
        {
            var lines = new[] { new RtssLine("Pad <1> connected", 0x37C852), new RtssLine("Profile: Racing") };
            Assert.Equal("<C=37C852>Pad 1 connected<C>\nProfile: Racing", RtssOverlay.Format(lines, 0x0002000B));
            Assert.Equal("Pad 1 connected\nProfile: Racing", RtssOverlay.Format(lines, 0x0002000A));
            Assert.Equal("<C=FFB900>A B<C>", RtssOverlay.Format(new[] { new RtssLine("A\nB", unchecked((int)0xFFFFB900)) }, V221));
            Assert.Equal("", RtssOverlay.Format(new[] { new RtssLine(null), new RtssLine("") }, V221));
        }

        [DllImport("kernel32.dll")]
        private static extern uint GetACP();

        [Fact]
        public void Encode_WritesTheSystemsAnsiCodePage()
        {
            Assert.Equal(Encoding.ASCII.GetBytes("Profile: Racing"), RtssOverlay.Encode("Profile: Racing"));
            if (GetACP() != 1252) return;
            // Windows-1252 writes an e with an acute accent as E9, and a
            // Cyrillic letter it lacks as a question mark.
            Assert.Equal(new byte[] { (byte)'P', (byte)'o', (byte)'k', 0xE9, (byte)' ', (byte)'?' }, RtssOverlay.Encode("Pok\u00E9 \u0416"));
        }

        [Fact]
        public void TheSharedEntry_HoldsBothWindowsLines_UntilBothAreGone()
        {
            using var rtss = new FakeRtss();
            var lines = new RtssLines(rtss.Writer());
            lines.SetFlyout(new RtssLine("Profile: Racing"));
            lines.SetLayer(new RtssLine("Layer: Aim", 0xFF6B2C));
            Assert.Equal("Profile: Racing\n<C=FF6B2C>Layer: Aim<C>", rtss.TextEx2Of(1));
            Assert.Equal(2, rtss.Frame);

            // The same line again writes nothing.
            lines.SetLayer(new RtssLine("Layer: Aim", 0xFF6B2C));
            Assert.Equal(2, rtss.Frame);

            lines.SetFlyout(null);
            Assert.Equal("<C=FF6B2C>Layer: Aim<C>", rtss.TextEx2Of(1));
            Assert.True(lines.Holds);

            lines.SetLayer(null);
            Assert.False(lines.Holds);
            Assert.Equal("", rtss.OwnerOf(1));
            Assert.Equal("", rtss.TextEx2Of(1));
        }

        [Fact]
        public void ClearAll_EmptiesTheEntry_AndALeftoverOne()
        {
            using var rtss = new FakeRtss();
            rtss.SetOwner(4, "PadForge");
            var lines = new RtssLines(rtss.Writer());
            lines.ClearAll();
            Assert.Equal("", rtss.OwnerOf(4));
            lines.SetFlyout(new RtssLine("Profile: Racing"));
            lines.ClearAll();
            Assert.False(lines.Holds);
            Assert.Equal("", rtss.OwnerOf(1));
        }

        /// <summary>UpdateOSD claims an entry before it takes the lock, so a
        /// write that timed out still owns one. The line's end gives it
        /// back.</summary>
        [Fact]
        public void ALineWhoseWriteTimedOut_StillGivesBackItsEntry()
        {
            using var rtss = new FakeRtss();
            rtss.Busy = 1;
            var lines = new RtssLines(new RtssOverlay(rtss.Name) { WaitMs = 1 });
            lines.SetFlyout(new RtssLine("Profile: Racing"));
            Assert.False(lines.Holds);
            Assert.Equal("PadForge", rtss.OwnerOf(1));
            lines.SetFlyout(null);
            Assert.Equal("", rtss.OwnerOf(1));
            Assert.Equal(1, rtss.Busy);
        }

        [Fact]
        public void ALineThatFoundNoRivaTuner_IsWrittenOnceItRuns()
        {
            string name = "PadForgeTests.Rtss.Late." + Guid.NewGuid().ToString("N");
            var lines = new RtssLines(new RtssOverlay(name));
            lines.SetFlyout(new RtssLine("Profile: Racing"));
            Assert.False(lines.Holds);
            using var rtss = new FakeRtss(name: name);
            lines.SetFlyout(new RtssLine("Profile: Racing"));
            Assert.True(lines.Holds);
            Assert.Equal("Profile: Racing", rtss.TextEx2Of(1));
        }
    }
}