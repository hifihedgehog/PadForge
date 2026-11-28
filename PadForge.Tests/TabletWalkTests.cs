using System;
using System.IO;
using System.Reflection;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The tablet reader walks the HID collections when a walk is owed, and
    /// does not open again a collection already found to be no tablet.
    ///
    /// <para>Its two-second timer walked every collection each time and
    /// opened every one that is not a tablet to read its descriptor again
    /// (measured 2026-11-16). A device change and a raw input change walk at
    /// once. A request that came during a walk, a capture's switch and a
    /// failed walk owe one, which the timer makes two seconds after the walk.
    /// A collection that could not be read is tried again thirty seconds
    /// after the walk, and with none of these the timer does not tick.</para>
    /// </summary>
    public class TabletWalkTests
    {
        /// <summary>A collection that could not be read is worth another
        /// try, and is not one known to be no tablet.</summary>
        [Fact]
        public void ACollectionThatCannotBeOpenedIsNotCalledNoTablet()
        {
            var open = typeof(PadForge.Engine.Tablets.WindowsTabletReader).Assembly
                .GetType("PadForge.Engine.Tablets.TabletReportDescriptor")
                .GetMethod("TryOpen", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.NotNull(open);
            var args = new object[] { @"\\?\hid#padforge_no_such_device#0#{4d1e55b2-f16f-11cf-88cb-001111000030}", "HID\\NONE\\0", null };
            Assert.Null(open.Invoke(null, args));
            Assert.False((bool)args[2]);
        }

        [Fact]
        public void TheTimerWalksOnlyWhenAWalkIsOwed()
        {
            string reader = File.ReadAllText(Path.Combine(RepoRoot(), "PadForge.Engine", "Common", "Tablets", "WindowsTabletReader.cs")).Replace("\r\n", "\n");
            Assert.Contains("internal const int FallbackWalkMs = 30000;", reader);
            Assert.Contains("timer = new Timer(_ => { LoopWakes.Mark(LoopWakes.Site.Tablet); ScheduleEnumeration(owe: false); }, null, Timeout.Infinite, Timeout.Infinite);\n            timer.Change(0, Timeout.Infinite);", reader);
            Assert.Contains("Interlocked.Exchange(ref enumerating, 0);\n                ArmTimer();", reader);
            Assert.Contains("try { timer?.Change(due, Timeout.Infinite); }", reader);
            Assert.Contains("Volatile.Write(ref retriesOwed, skips.HasUnreadable || Volatile.Read(ref keepsGoneRows));", reader);
            Assert.Contains("Volatile.Write(ref keepsGoneRows, candidates.Length > absent.Length);", reader);
            Assert.Contains("if (now - Volatile.Read(ref lastWalk) < FallbackWalkMs) return;", reader);
            Assert.Contains("if (!FallbackWalkDue(Volatile.Read(ref retriesOwed), HidSignature(), walkedSignature))", reader);
            Assert.Contains("walkedSignature = HidSignature();", reader);
            Assert.Contains("skips.BeginWalk(retry);", reader);
            Assert.Contains("if (skips.Skip(item.Path)) continue;", reader);
            Assert.Contains("if (notATablet) skips.NoteNotATablet(item.Path);\n                            else\n                            {\n                                skips.NoteUnreadable(item.Path);", reader);
            Assert.Contains("skips.KeepPresent(present);", reader);
            // A device change or a raw input change still walks at once.
            Assert.Contains("ScheduleEnumeration();\n            }\n        }\n        catch (Exception error) { SdlDiagLog.WriteLine($\"TABLET input failed", reader);
        }

        /// <summary>A collection that could not be read owes no walk. The
        /// timer's walks pass it by, and a device or raw input change, or
        /// the thirty-second walk, tries it again. It owed a walk on every
        /// walk, so one collection that never opened kept the full walk
        /// running every two seconds.</summary>
        [Fact]
        public void ACollectionThatCannotBeRead_IsTriedAgainOnlyOnAChangeOrTheSlowWalk()
        {
            const string unreadable = @"\\?\hid#unreadable#0", keyboard = @"\\?\hid#keyboard#0";
            var skips = new PadForge.Engine.Tablets.TabletWalkSkips();
            skips.BeginWalk(retryUnreadable: false);
            Assert.False(skips.Skip(unreadable));
            skips.NoteNotATablet(keyboard);
            skips.NoteUnreadable(unreadable);

            // A walk owed for another reason does not open it again.
            skips.BeginWalk(retryUnreadable: false);
            Assert.True(skips.Skip(unreadable));
            Assert.True(skips.Skip(keyboard));

            // A change tries it again, and still knows the keyboard.
            skips.BeginWalk(retryUnreadable: true);
            Assert.False(skips.Skip(unreadable));
            Assert.True(skips.Skip(keyboard));

            // A path that left is read again if it comes back.
            skips.NoteUnreadable(unreadable);
            skips.KeepPresent(new System.Collections.Generic.HashSet<string> { @"\\?\hid#other#0" });
            Assert.False(skips.Skip(unreadable));
            Assert.False(skips.Skip(keyboard));
        }

        /// <summary>The timer ticks at the thirty-second fallback whatever
        /// is owed, and that tick walks only when the HID interfaces moved or
        /// a retry is owed, so a tablet no message announced is found no
        /// later than the old thirty-second walk found it.</summary>
        [Fact]
        public void TheTimerTicksAtTheFallbackAndWalksOnlyWhenSomethingMoved()
        {
            const int fallback = PadForge.Engine.Tablets.WindowsTabletReader.FallbackWalkMs;
            Assert.Equal(fallback, PadForge.Engine.Tablets.WindowsTabletReader.NextTickMs(false, 0));
            Assert.Equal(fallback - 10000, PadForge.Engine.Tablets.WindowsTabletReader.NextTickMs(false, 10000));
            Assert.Equal(1, PadForge.Engine.Tablets.WindowsTabletReader.NextTickMs(false, 45000));
            Assert.Equal(PadForge.Engine.Tablets.WindowsTabletReader.OwedWalkMs, PadForge.Engine.Tablets.WindowsTabletReader.NextTickMs(true, 0));
            // The thirty-second tick walks as the old walk did when anything
            // moved, and when it cannot tell.
            Assert.False(PadForge.Engine.Tablets.WindowsTabletReader.FallbackWalkDue(false, 7, 7));
            Assert.True(PadForge.Engine.Tablets.WindowsTabletReader.FallbackWalkDue(false, 8, 7));
            Assert.True(PadForge.Engine.Tablets.WindowsTabletReader.FallbackWalkDue(false, null, 7));
            Assert.True(PadForge.Engine.Tablets.WindowsTabletReader.FallbackWalkDue(false, 7, null));
            Assert.True(PadForge.Engine.Tablets.WindowsTabletReader.FallbackWalkDue(true, 7, 7));
        }

        private static string RepoRoot()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "PadForge.sln")))
                d = d.Parent;
            Assert.NotNull(d);
            return d.FullName;
        }
    }
}
