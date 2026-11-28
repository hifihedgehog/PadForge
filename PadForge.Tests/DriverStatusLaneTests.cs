using System;
using System.Collections.Generic;
using System.IO;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The 5 s driver status timer read every driver the Settings page's
    /// Drivers card shows while the window sat hidden in the tray, where
    /// nothing draws the card. A hidden pass now runs the duties alone, and
    /// the reads it skipped are made at the show and before each reader that
    /// can run while the window is hidden.
    /// </summary>
    [Collection("RecordingFolderStatics")]
    public class DriverStatusLaneTests
    {
        private sealed class Counts
        {
            public int Reads, HiddenDuties, Duties;
        }

        private static DriverStatusLane Lane(Counts c, Func<bool> hidden)
            => new(hidden, () => c.Reads++, () => c.HiddenDuties++, () => c.Duties++);

        [Fact]
        public void AHiddenPass_ReadsNoDriver_AndRunsTheDuties()
        {
            var c = new Counts();
            var lane = Lane(c, () => true);
            lane.Tick();
            lane.Tick();
            Assert.Equal(0, c.Reads);
            Assert.Equal(2, c.HiddenDuties);
            Assert.Equal(2, c.Duties);
            Assert.True(lane.Owed);
        }

        [Fact]
        public void AShownPass_ReadsEveryDriver_AndOwesNothing()
        {
            var c = new Counts();
            var lane = Lane(c, () => false);
            lane.Tick();
            Assert.Equal(1, c.Reads);
            Assert.Equal(0, c.HiddenDuties);
            Assert.Equal(1, c.Duties);
            Assert.False(lane.Owed);
            Assert.False(lane.EnsureCurrent());
            Assert.Equal(1, c.Reads);
        }

        /// <summary>The show, or a reader while hidden, makes the owed reads
        /// once.</summary>
        [Fact]
        public void TheOwedReads_AreMadeOnce_WhenAskedFor()
        {
            var c = new Counts();
            bool hidden = true;
            var lane = Lane(c, () => hidden);
            lane.Tick();
            Assert.True(lane.EnsureCurrent());
            Assert.Equal(1, c.Reads);
            Assert.False(lane.Owed);
            Assert.False(lane.EnsureCurrent());
            Assert.Equal(1, c.Reads);
            hidden = false;
            lane.Tick();
            Assert.Equal(2, c.Reads);
        }

        /// <summary>A recording made while the cards are owed reads the two
        /// drivers itself, on whatever thread starts it.</summary>
        [Fact]
        public void ARecordingWhileTheCardsAreOwed_ReadsTheDriversItself()
        {
            var before = (RecorderHost.Main, RecorderHost.DriverCardsOwed, RecorderHost.ReadHIDMaestroNow, RecorderHost.ReadHidHideNow);
            var main = new MainViewModel();
            main.Settings.IsHIDMaestroInstalled = false;
            main.Settings.IsHidHideInstalled = true;
            main.Settings.HidHideVersion = "1.0.0";
            RecorderHost.Main = main;
            RecorderHost.ReadHIDMaestroNow = () => (true, "9.8.7");
            RecorderHost.ReadHidHideNow = () => (false, string.Empty);
            try
            {
                RecorderHost.DriverCardsOwed = () => false;
                var lines = new List<string>();
                new RecorderHost().FactLines(lines);
                Assert.Contains("Virtual controller driver: HIDMaestro not installed", lines);
                Assert.Contains("HidHide: 1.0.0", lines);

                RecorderHost.DriverCardsOwed = () => true;
                lines.Clear();
                new RecorderHost().FactLines(lines);
                Assert.Contains("Virtual controller driver: HIDMaestro 9.8.7", lines);
                Assert.Contains("HidHide: not installed", lines);
            }
            finally
            {
                (RecorderHost.Main, RecorderHost.DriverCardsOwed, RecorderHost.ReadHIDMaestroNow, RecorderHost.ReadHidHideNow) = before;
            }
        }

        private static string Source(params string[] parts)
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "PadForge.sln")))
                d = d.Parent;
            Assert.NotNull(d);
            var path = new List<string> { d.FullName, "PadForge.App" };
            path.AddRange(parts);
            return File.ReadAllText(Path.Combine(path.ToArray()));
        }

        private static string Body(string src, string signature)
        {
            int start = src.IndexOf(signature, StringComparison.Ordinal);
            Assert.True(start >= 0, signature);
            int open = src.IndexOf('{', start);
            int depth = 0;
            for (int i = open; i < src.Length; i++)
            {
                if (src[i] == '{') depth++;
                else if (src[i] == '}' && --depth == 0) return src.Substring(open, i - open + 1);
            }
            throw new InvalidOperationException(signature);
        }

        /// <summary>The timer runs the lane, the show makes the owed reads,
        /// and every reader of the cards' answers that can run while the
        /// window is hidden asks for them first.</summary>
        [Fact]
        public void TheShowAndEveryHiddenReader_MakeTheOwedReads()
        {
            string window = Source("MainWindow.xaml.cs");
            string start = Body(window, "private void StartDriverStatusTimer()");
            Assert.Contains("_driverStatusTimer.Tick += (s, ev) => _driverStatus.Tick();", start);
            Assert.Contains("if (!PadForge.Common.AmbientMotionProbe.Instance.IsWindowHidden) EnsureDriverStatusCurrent();", start);
            Assert.Contains("Services.RecorderHost.DriverCardsOwed = () => _driverStatus.Owed;", start);
            Assert.Contains("EnsureDriverStatusCurrent();", Body(window, "private void ChangeSlotType(int padIndex, VirtualControllerType type)"));
            Assert.Contains("EnsureDriverStatusCurrent();", Body(window, "private void AddRetypeButtons("));
            string assistant = Source("MainWindow.Assistant.cs");
            Assert.Contains("_w.EnsureDriverStatusCurrent();", Body(assistant, "public AssistantSystemResult ReadSystem()"));
            Assert.Contains("_w.EnsureDriverStatusCurrent();", Body(assistant, "private void CheckTypeAvailable(VirtualControllerType type)"));
        }
    }
}
