using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using Wpf.Ui.Controls;
using static PadForge.Tests.RemotePlayWatchPlayerTests;

namespace PadForge.Tests
{
    /// <summary>
    /// The ring that turns while something goes on. WPF draws at every frame
    /// for as long as one of its clocks wants a tick, in a window that nobody
    /// sees too. So the ring's clock has to end when the ring goes.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class ProgressRingTests
    {
        private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

        /// <summary>WPF draws at the next frame, and at each one after it, on
        /// this thread. Every test has a thread of its own.</summary>
        internal static bool Draws
        {
            get
            {
                object media = typeof(Visual).Assembly.GetType("System.Windows.Media.MediaContext").GetMethod("From", Any).Invoke(null, [Dispatcher.CurrentDispatcher]);
                object times = media.GetType().GetProperty("TimeManager", Any).GetValue(media);
                object clock = times.GetType().GetField("_timeManagerClock", Any).GetValue(times);
                return typeof(Clock).GetProperty("InternalNextTickNeededTime", Any).GetValue(clock) != null;
            }
        }

        private static ProgressRing Ring(Style style = null)
        {
            var ring = new ProgressRing { IsIndeterminate = true, Width = 40, Height = 40, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            if (style != null) ring.Style = style;
            return ring;
        }

        /// <summary>A window that is not shown.</summary>
        private static HwndSource Ground(Visual content)
        {
            const int Popup = unchecked((int)0x80000000); // WS_POPUP, without WS_VISIBLE
            return new HwndSource(new HwndSourceParameters("PadForge test") { WindowStyle = Popup, Width = 200, Height = 200 }) { RootVisual = content };
        }

        /// <summary>The ring goes, or what holds it goes, or the user minimizes
        /// the window, or closes it. WPF draws nothing more from then on. Each
        /// time the ring is back it turns again.</summary>
        [Fact]
        public void ARingThatNobodySees_CostsNothing() => PageRenderDumpPages.WithApp((_, _) =>
        {
            void Turns(bool it, string when) => Until(() => Draws == it, "WPF " + (it ? "draws nothing " : "goes on drawing ") + when);
            var ring = Ring();
            var panel = new Grid { Children = { ring } };
            // The ring looks for its window. WPF lays out none that is not shown,
            // so another one has its content.
            var window = new Window { Content = panel };
            var ground = Ground(panel);
            Turns(true, "for a ring that is seen");
            foreach (var part in new UIElement[] { ring, panel })
            {
                part.Visibility = Visibility.Collapsed;
                Turns(false, "for a ring that has gone");
                part.Visibility = Visibility.Visible;
                Turns(true, "for a ring that is back");
            }
            window.WindowState = WindowState.Minimized;
            Turns(false, "for a minimized window");
            window.WindowState = WindowState.Normal;
            Turns(true, "for a window that is back");
            ground.Dispose();
            Turns(false, "for a window that was closed");
            window.Close();
        }, TimeSpan.FromMinutes(3), "the test of the ring timed out");

        /// <summary>The app's ring is wpf-ui's to the pixel, wherever it is in
        /// its turn.</summary>
        [Fact]
        public void TheRing_IsDrawnAsWpfUisOwn() => PageRenderDumpPages.WithApp((_, dispatcher) =>
        {
            ProgressRing ours = Ring(), theirs = Ring((Style)new Wpf.Ui.Markup.ControlsDictionary()[typeof(ProgressRing)]);
            using var ground = Ground(new Grid { Children = { ours, theirs } });
            PageRenderDump.Settle(dispatcher); // wpf-ui's begins a little later
            static bool Ends(ProgressRing ring) => ring.Template.Triggers.SelectMany(t => t.ExitActions).OfType<RemoveStoryboard>().Any();
            Assert.Equal((true, false), (Ends(ours), Ends(theirs)));

            int[] At(ProgressRing ring, double seconds)
            {
                var turn = ring.Template.Triggers.SelectMany(t => t is EventTrigger e ? e.Actions : t.EnterActions).OfType<BeginStoryboard>().Single().Storyboard;
                turn.Pause(ring);
                turn.SeekAlignedToLastTick(ring, TimeSpan.FromSeconds(seconds), TimeSeekOrigin.BeginTime);
                ring.UpdateLayout();
                var drawn = new RenderTargetBitmap(80, 80, 192, 192, PixelFormats.Pbgra32);
                drawn.Render(ring);
                var pixels = new int[80 * 80];
                drawn.CopyPixels(pixels, 80 * 4, 0);
                return pixels;
            }
            var seen = new HashSet<string>();
            foreach (double seconds in new[] { 0, 0.4, 1.3, 2.6, 7.1 })
            {
                var pixels = At(ours, seconds);
                Assert.Equal(At(theirs, seconds), pixels);
                seen.Add(string.Join(',', pixels));
            }
            Assert.Equal(5, seen.Count);
        }, TimeSpan.FromMinutes(3), "the test of the ring's look timed out");

        /// <summary>Every ring has the look that App.xaml gives it, which turns
        /// all the time. One with wpf-ui's own would keep WPF drawing after it
        /// has gone. A storyboard that is paused does so anywhere.</summary>
        [Fact]
        public void EveryRing_HasTheAppsLook()
        {
            var files = ReachMarkup.Files().Select(f => (Name: Path.GetFileName(f), Parts: XDocument.Load(f).Descendants().ToList())).ToList();
            List<string> Where(Func<XElement, bool> which) => files.SelectMany(f => f.Parts.Where(which).Select(e => f.Name + " " + e.Name.LocalName)).ToList();
            static bool IsLook(XName name) => name.LocalName is "Style" or "Template" or "ProgressRing.Style" or "ProgressRing.Template";

            Assert.InRange(Where(e => e.Name.LocalName == "ProgressRing").Count, 6, 100);
            Assert.Empty(Where(e => e.Name.LocalName == "ProgressRing" && (string)e.Attribute("IsIndeterminate") != "True"));
            Assert.Empty(Where(e => e.Name.LocalName == "ProgressRing" && (e.Attributes().Any(a => IsLook(a.Name)) || e.Elements().Any(c => IsLook(c.Name)))));
            Assert.Equal(["App.xaml Style", "App.xaml ControlTemplate"], Where(e => ((string)e.Attribute("TargetType"))?.Contains("ProgressRing", StringComparison.Ordinal) == true));
            Assert.Empty(Where(e => e.Name.LocalName == "PauseStoryboard"));
        }
    }
}
