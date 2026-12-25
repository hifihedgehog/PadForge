using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Windows.Media;
using System.Windows.Threading;
using PadForge.Common;
using PadForge.Services;
using PadForge.Services.Catalog;
using PadForge.Services.RemotePlay;
using PadForge.Services.TouchController;
using PadForge.ViewModels;
using PadForge.Views;
using Strings = PadForge.Resources.Strings.Strings;

namespace PadForge.Tests
{
    /// <summary>
    /// What tells the person at this PC that somebody watches it: the title
    /// bar's mark, the tray icon with its hover text and its menu, and the
    /// lines that join them to Remote Play's page. In the statics' collection
    /// for the language, which other tests there change.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class RemotePlaySignsTests
    {
        private static Strings S => Strings.Instance;

        private static string Two => string.Format(S.Automation_Names_Two_Format, "Pixel 9", "iPad");

        // ─────────────────────────────────────────────
        //  The title bar
        // ─────────────────────────────────────────────

        /// <summary>The mark counts who watches and names them on hover. It
        /// hides where a tile or a card names them already: on Home and on
        /// Remote Play's own page. Home's first page has no tiles, so the mark
        /// stays there.</summary>
        [Fact]
        public void TheMark_CountsWhoWatches_WhereNoCardNamesThem()
        {
            var two = new[] { "Pixel 9", "iPad" };
            Assert.False(MainWindow.WatchedMarkState(null, "Devices", null).Shows);
            Assert.False(MainWindow.WatchedMarkState(Array.Empty<string>(), "Devices", null).Shows);

            var mark = MainWindow.WatchedMarkState(two, "Devices", null);
            Assert.Equal((true, 2, string.Format(S.Main_WatchedMark_Format, Two)), (mark.Shows, mark.Count, mark.Words));
            foreach (var (tag, extra, shows) in new[]
            {
                ("Home", null, false), ("Extras", "RemotePlay", false),
                ("Extras", "Automation", true), ("Extras", null, true), ("Settings", null, true), ("Pad1", null, true),
            })
                Assert.True(MainWindow.WatchedMarkState(two, tag, extra).Shows == shows, tag + " " + extra);
            Assert.True(MainWindow.WatchedMarkState(two, "Home", null, homeCards: false).Shows);
        }

        /// <summary>The mark stands between the connected mark and the
        /// window's buttons, in the look both share. It takes its own clicks
        /// in the title bar, and a click opens Remote Play's page.</summary>
        [Fact]
        public void TheMark_StandsAfterTheConnectedMark()
        {
            string window = ExtrasPageTests.RepoText("PadForge.App", "MainWindow.xaml");
            int connected = window.IndexOf("x:Name=\"ConnectedMark\"", StringComparison.Ordinal);
            int watched = window.IndexOf("x:Name=\"WatchedMark\"", StringComparison.Ordinal);
            int full = window.IndexOf("x:Name=\"FullScreenBtn\"", StringComparison.Ordinal);
            Assert.True(connected > 0 && watched > connected && full > watched);
            foreach (string markup in new[] { window[connected..watched], window[watched..full] })
            {
                Assert.Contains("Template=\"{StaticResource TitleMarkTemplate}\"", markup);
                Assert.Contains("Visibility=\"Collapsed\"", markup);
                Assert.Contains("WindowChrome.IsHitTestVisibleInChrome=\"True\"", markup);
                Assert.DoesNotContain("{Binding", markup);
            }
            Assert.Contains("Click=\"WatchedMark_Click\"", window[watched..full]);
            string code = ExtrasPageTests.RepoText("PadForge.App", "MainWindow.Automation.cs");
            Assert.Contains("private void WatchedMark_Click(object sender, RoutedEventArgs e) => OpenExtra(\"RemotePlay\");", code);
        }

        /// <summary>Everything the marks hang on puts them in step: the page
        /// shown, the extra shown, Home's first page left, the programs
        /// connected, and who watches. The page's news also reaches the tray
        /// icon and the note on the screen.</summary>
        [Fact]
        public void TheSigns_FollowThePageAndWhoWatches()
        {
            string marks = ExtrasPageTests.RepoText("PadForge.App", "MainWindow.Automation.cs");
            Assert.Contains("if (e.PropertyName == nameof(MainViewModel.SelectedNavTag)) ShowMarks();", marks);
            Assert.Contains("ExtrasPageView.ExtraShown += (s, e) => ShowMarks();", marks);
            Assert.Contains("else if (e.PropertyName == nameof(DashboardViewModel.IsFirstRun)) ShowMarks();", marks);
            string shows = ServiceBody(marks, "        private void ShowMarks()\n");
            Assert.Contains("bool homeCards = !_viewModel.Dashboard.IsFirstRun;", shows);
            Assert.Contains("WatchedMarkState(_viewModel.Dashboard.RemotePlay.Watchers, navTag, extra, homeCards)", shows);

            string play = ExtrasPageTests.RepoText("PadForge.App", "MainWindow.RemotePlay.cs");
            Assert.Contains("if (e.PropertyName == nameof(RemotePlayPage.IsWatched)) ShowWatchers();", play);
            Assert.Contains("page.StartedWatching += names => _inputService?.ShowWatchedOverlay(names);", play);
            string tray = ServiceBody(play, "        private void ShowWatchers()\n");
            Assert.Contains("ShowMarks();", tray);
            Assert.Contains("_notifyIcon.Text = TrayText(names);", tray);
            Assert.Contains("_notifyIcon.Icon = names.Count == 0 ? _trayIcon : _watchedTrayIcon ??= WatchedIcon(_trayIcon);", tray);
        }

        private static string ServiceBody(string source, string signature)
        {
            source = source.Replace("\r\n", "\n");
            int from = source.IndexOf(signature, StringComparison.Ordinal);
            Assert.True(from > 0, signature.Trim());
            return source[from..source.IndexOf("\n        }\n", from, StringComparison.Ordinal)];
        }

        // ─────────────────────────────────────────────
        //  The tray icon
        // ─────────────────────────────────────────────

        /// <summary>The hover text names PadForge, and under it who watches.
        /// Windows takes 127 characters, so a longer line ends in an ellipsis,
        /// and never in half of a character that takes two.</summary>
        [Fact]
        public void TheTrayText_NamesWhoWatches_InTheRoomWindowsGives()
        {
            Assert.Equal(S.Common_PadForge, MainWindow.TrayText(Array.Empty<string>()));
            Assert.Equal(S.Common_PadForge + "\n" + string.Format(S.Main_Watched_Format, "Pixel 9"), MainWindow.TrayText(new[] { "Pixel 9" }));
            Assert.Equal(S.Common_PadForge + "\n" + string.Format(S.Main_Watched_Format, Two), MainWindow.TrayText(new[] { "Pixel 9", "iPad" }));

            string longest = MainWindow.TrayText(Enumerable.Range(1, 4).Select(i => i + new string('W', 63)).ToArray());
            Assert.Equal(127, longest.Length);
            Assert.EndsWith("W…", longest);
            using var icon = new System.Windows.Forms.NotifyIcon();
            icon.Text = longest;
            Assert.Equal(longest, icon.Text);
            // One more is what Windows does not take.
            Assert.Throws<ArgumentOutOfRangeException>(() => icon.Text = longest + "W");

            // One of the two names has its cut inside an emoji.
            var whole = new UTF8Encoding(false, throwOnInvalidBytes: true);
            foreach (string lead in new[] { "", "x" })
            {
                string text = MainWindow.TrayText(new[] { lead + string.Concat(Enumerable.Repeat("\U0001F3AE", 80)) });
                Assert.InRange(text.Length, 126, 127);
                Assert.EndsWith("…", text);
                Assert.NotEmpty(whole.GetBytes(text));
            }
        }

        /// <summary>While somebody watches, the tray icon is the program's own
        /// with the red dot of a recording in its corner. It is an icon of its
        /// own, which stays when the one it was made from is gone.</summary>
        [Fact]
        public void TheWatchedIcon_IsTheProgramsOwn_WithARedDot()
        {
            // As the window reads it, from the program's file.
            string program = Path.Combine(AppContext.BaseDirectory, "PadForge.exe");
            Bitmap before;
            Icon watched;
            using (var own = Icon.ExtractAssociatedIcon(program))
            {
                before = own.ToBitmap();
                watched = MainWindow.WatchedIcon(own);
            }
            using (before)
            using (watched)
            // Both read from the handle, which is what Windows is given.
            using (var shown = Icon.FromHandle(watched.Handle))
            using (var after = shown.ToBitmap())
            {
                Assert.Equal(before.Size, after.Size);
                int size = after.Width;
                int dot = size * 3 / 4;
                Assert.Equal(System.Drawing.Color.FromArgb(0xE8, 0x1B, 0x1C), after.GetPixel(dot, dot));
                // The ring's top, over the middle of the dot.
                Assert.Equal(System.Drawing.Color.FromArgb(0xFF, 0xFF, 0xFF), after.GetPixel(dot, size / 2 + size / 32));
                // The rest is the program's icon as it was, its clear corners
                // and its half clear edge included.
                Assert.Equal(0, after.GetPixel(0, 0).A);
                int solid = 0, edge = 0;
                for (int y = 0; y < size; y++)
                    for (int x = 0; x < size; x++)
                    {
                        if (x >= size / 2 - 1 && y >= size / 2 - 1) continue;
                        var (was, now) = (before.GetPixel(x, y), after.GetPixel(x, y));
                        Assert.Equal(was.A, now.A);
                        if (was.A == 0) continue;
                        Assert.True(was == now, $"({x}, {y}) was {was} and is {now}");
                        if (was.A == 255) solid++; else edge++;
                    }
                Assert.True(solid > size * size / 4 && edge > 10, solid + " solid pixels, " + edge + " on the edge");
            }
        }

        /// <summary>Each item of the tray menu has its work in the menu, and
        /// each a program may press has the same work there. Stop Remote Play
        /// runs the page's own Stop All.</summary>
        [Fact]
        public void EveryTrayItem_HasItsWork()
        {
            string menu = ExtrasPageTests.RepoText("PadForge.App", "MainWindow.xaml.cs");
            string programs = ExtrasPageTests.RepoText("PadForge.App", "MainWindow.Assistant.cs");
            foreach (var item in TrayMenu.Items)
            {
                Assert.Contains("\"" + item.Key + "\" => (s, e) => ", menu);
                if (item.Reach == ReachClass.Free) Assert.Contains("if (key == \"" + item.Key + "\") ", programs);
            }
            Assert.Contains("\"StopRemotePlay\" => (s, e) => _viewModel.Dashboard.RemotePlay.StopAllCommand.Execute(null),", menu);
            Assert.Contains("else if (key == \"StopRemotePlay\") _viewModel.Dashboard.RemotePlay.StopAllCommand.Execute(null);", programs);
        }

        /// <summary>Stop Remote Play is on the menu while somebody watches. A
        /// question that only waits has nothing to stop, and neither has a PC
        /// nobody watches.</summary>
        [Fact]
        public void StopRemotePlay_IsOnTheMenuWhileSomebodyWatches()
        {
            var sessions = RemotePlaySessions.Shared;
            bool Shows() => TrayMenu.Shows("StopRemotePlay");
            Assert.False(Shows());
            bool on = sessions.On;
            sessions.On = true;
            try
            {
                sessions.Ask(new RemotePlayAsk("Pixel 9", "192.168.1.30"));
                Assert.False(Shows());
                Assert.True(sessions.Answer(Assert.Single(sessions.Entries).Id, allow: true, remember: false));
                Assert.True(Shows());
                sessions.StopAll();
                Assert.False(Shows());
            }
            finally
            {
                sessions.StopAll();
                sessions.On = on;
            }
        }
    }

    /// <summary>
    /// The note on the screen that somebody started to watch, in the flyout's
    /// window and in RivaTuner. The windows show on a monitor made up far off
    /// every real one.
    /// </summary>
    [Collection("FlyoutPlacement")]
    public class RemotePlayNoteTests
    {
        private static void Pump(Dispatcher dispatcher, int ms)
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Background, (_, _) => frame.Continue = false, dispatcher);
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }

        private static bool Until(Dispatcher dispatcher, Func<bool> done, int limitMs)
        {
            for (int waited = 0; waited < limitMs && !done(); waited += 10) Pump(dispatcher, 10);
            return done();
        }

        private static T Get<T>(object target, string field)
            => (T)target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target);

        private static void Run(Action<Dispatcher> body)
        {
            var saved = FlyoutPlacement.MonitorSeam;
            PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                FlyoutPlacement.MonitorSeam = _ => new FlyoutPlacement.WorkArea(-30000, -20000, -27440, -18608, 1.0);
                try { body(dispatcher); }
                finally { FlyoutPlacement.MonitorSeam = saved; }
            }, TimeSpan.FromMinutes(2), "The note's test timed out.");
        }

        /// <summary>The note stands under Remote Play's glyph for twice the
        /// Duration, as a disconnect does, and then leaves. The layer's flyout,
        /// which stands in the same place, gives way to it, and a device's
        /// line waits for its end. RivaTuner has the same line.</summary>
        [Fact]
        public void TheNote_StaysTwiceTheDuration_AndTheLayerGivesWay() => Run(dispatcher =>
        {
            using var rtss = new RtssOverlayTests.FakeRtss();
            var flyout = new ProfileSwitchOverlay { Rtss = new RtssLines(rtss.Writer()), Output = OverlayOutput.Both, Duration = TimeSpan.FromMilliseconds(300) };
            try
            {
                // The color of a note is not the one a line before it left.
                flyout.ShowVCsToggle(false);
                flyout.ShowWatched("Watching this PC: Pixel 9");
                var clock = System.Diagnostics.Stopwatch.StartNew();
                Assert.True(flyout.IsVisible);
                Assert.True(flyout.IsUp);
                Assert.True(flyout.LayerGivesWay);
                Assert.False(flyout.IsShowingDeviceOverlay);
                Assert.Equal(("\uEA6C", "Watching this PC: Pixel 9"), (flyout.StatusIcon.Text, flyout.StatusText.Text));
                Assert.NotEqual(System.Windows.Media.Color.FromRgb(0xE8, 0x1B, 0x1C), Assert.IsType<SolidColorBrush>(flyout.StatusIcon.Foreground).Color);
                Assert.Equal("Watching this PC: Pixel 9", rtss.TextEx2Of(1));

                Assert.Equal(TimeSpan.FromMilliseconds(600), Get<DispatcherTimer>(flyout, "_dismissTimer").Interval);
                Assert.True(Until(dispatcher, () => !flyout.IsUp, 8000), "the note never left");
                Assert.True(clock.ElapsedMilliseconds >= 590, "the note left after " + clock.ElapsedMilliseconds + " ms");
                Assert.False(flyout.IsVisible);
                Assert.False(flyout.LayerGivesWay);
                Assert.Equal("", rtss.OwnerOf(1));

                // The layer keeps its place under the lines it always stood
                // beside.
                flyout.ShowProfileName("Racing");
                Assert.False(flyout.LayerGivesWay);
                flyout.ShowDeviceOverlay("DualSense connected", connected: true);
                Assert.True(flyout.LayerGivesWay);
            }
            finally
            {
                flyout.StopTimers();
                flyout.Close();
            }
        });

        /// <summary>RivaTuner draws inside a game only, so with it alone
        /// chosen the note shows in PadForge's window too, or nobody at a
        /// desktop would learn of it. A game in exclusive full screen covers
        /// the window, and then RivaTuner has the note alone. Every other line
        /// keeps to what was chosen.</summary>
        [Fact]
        public void WithRivaTunerAlone_TheNoteShowsInTheWindowToo() => Run(dispatcher =>
        {
            using var rtss = new RtssOverlayTests.FakeRtss();
            var vm = new MainViewModel();
            vm.Dashboard.OverlayOutput = OverlayOutput.RivaTuner;
            var input = new InputService(vm);
            typeof(InputService).GetField("_rtssLines", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(input, new RtssLines(rtss.Writer()));
            ProfileSwitchOverlay flyout = null;
            try
            {
                input.ShowWatchedOverlay(new[] { "Pixel 9", "iPad" });
                flyout = Get<ProfileSwitchOverlay>(input, "_switchOverlay");
                string text = string.Format(Strings.Instance.Main_Watched_Format, string.Format(Strings.Instance.Automation_Names_Two_Format, "Pixel 9", "iPad"));
                Assert.Equal(text, flyout.StatusText.Text);
                Assert.Equal(text, rtss.TextEx2Of(1));
                Assert.Equal(!OverlayNative.InExclusiveFullScreen(), flyout.IsVisible);
                Assert.True(flyout.LayerGivesWay);

                typeof(InputService).GetMethod("ShowVCsToggleOverlay", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(input, new object[] { true });
                Assert.Equal(OverlayOutput.RivaTuner, flyout.Output);
                Assert.False(flyout.IsVisible);

                // With the window chosen RivaTuner is left alone.
                vm.Dashboard.OverlayOutput = OverlayOutput.Window;
                input.ShowWatchedOverlay(new[] { "Pixel 9" });
                Assert.Equal(OverlayOutput.Window, flyout.Output);
                Assert.True(flyout.IsVisible);
                Assert.Equal("", rtss.OwnerOf(1));
            }
            finally
            {
                flyout?.StopTimers();
                flyout?.Close();
            }
        });
    }
}
