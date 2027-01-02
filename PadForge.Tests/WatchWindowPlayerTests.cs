using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PadForge.Engine.Common;
using PadForge.Engine.RemotePlay;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Engine.RemotePlay.Media;
using PadForge.Resources.Strings;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Watch;
using PadForge.Services.TouchController;
using PadForge.Views;
using Xunit;
using static PadForge.Tests.RemotePlayWatchPlayerTests;
using Card = PadForge.Tests.RemotePlayPictureTests.Card;
using Screens = PadForge.Tests.RemotePlayWatchPictureTests;
using Sounds = PadForge.Tests.RemotePlayWatchSoundTests;

namespace PadForge.Tests
{
    /// <summary>
    /// The window that shows another PC, with the player and the capture that it
    /// has in PadForge. The other PC's screen comes encoded over a made-up wire.
    /// The window is never shown, no hook is installed, and no pointer is
    /// hidden.
    /// </summary>
    [Collection("WpfApplicationSingleton")]
    public class WatchWindowPlayerTests
    {
        private const int Width = 640, Height = 360, Pictures = 3;

        /// <summary>The window, and the PC that it shows.</summary>
        private sealed class Watched : IDisposable
        {
            private readonly Card _card = new();
            private readonly Wire _wire = new();
            private readonly List<byte[]> _screen;
            private readonly HwndSource _ground;
            public readonly OtherPc There;
            public readonly WatchWindow Window;
            public volatile LinkTalk Talk;
            /// <summary>The display that the picture is on.</summary>
            public volatile MadeUpDisplay Display;
            public WatchPlayer Player;
            public bool IsPointerHidden;

            public Watched()
            {
                const int Popup = unchecked((int)0x80000000); // WS_POPUP, without WS_VISIBLE
                _screen = Screens.Stream(_card, Width, Height, Pictures);
                Pc here = new(_wire), there = new(_wire);
                (here.Other, there.Other) = (there, here);
                There = new OtherPc(there);
                var opened = there.Opened;
                there.Opened = talk =>
                {
                    Talk = talk;
                    opened(talk);
                };

                nint front = 0;
                Window = new WatchWindow("Living Room", new RemotePlayView(), 50,
                    (width, height, rate) => new LinkWatch((out LinkTalks talks) => { talks = here.Talks; return true; }, width, height, rate),
                    watch => Player = new WatchPlayer(watch, _ => Display = new MadeUpDisplay(_card.Gpu.Share, _card.Gpu.Luid),
                        (gpu, _, processor) => new WindowsDecoder(gpu, processor), (take, changed) => new Sounds.MadeUpSpeaker(take, changed)),
                    to => new WatchCapture(to, () => front, hidePointer: hide => IsPointerHidden = hide));
                front = new WindowInteropHelper(Window).EnsureHandle();
                // WPF lays out no window that is not shown, so the content lies
                // in another one, which is not shown either, inside the frame
                // that wpf-ui gives a window. wpf-ui's title bar works in a WPF
                // window only, so it stays out.
                var content = (FrameworkElement)Window.Content;
                Window.Content = null;
                ((Panel)Window.HeadBar.Parent).Children.Remove(Window.HeadBar);
                _ground = new HwndSource(new HwndSourceParameters("PadForge test") { WindowStyle = Popup, Width = 800, Height = 600 })
                {
                    RootVisual = new Wpf.Ui.Controls.ClientAreaBorder { Child = content },
                };
                Window.Open(null, null);
            }

            /// <summary>The room for the picture, as the other PC has heard it
            /// from the request on.</summary>
            public (int Width, int Height)[] Rooms => There.Heard.Select(said => JsonDocument.Parse(said).RootElement)
                .Where(said => said.TryGetProperty("stream", out _)).Select(said => said.GetProperty("stream"))
                .Select(room => (room.GetProperty("width").GetInt32(), room.GetProperty("height").GetInt32())).ToArray();

            /// <summary>Gives the window's content another size, in
            /// pixels.</summary>
            public void Resize(int width, int height) => SetWindowPos(_ground.Handle, 0, 0, 0, width, height, NoMove | NoOrder | NoActivate);

            /// <summary>Has the other PC send its screen, until that is to be
            /// seen in the window.</summary>
            public void See() => Until(() =>
            {
                if (There.WantsKey && There.Send(_screen[0]))
                {
                    There.WantsKey = false;
                    foreach (byte[] picture in _screen.Skip(1)) There.Send(picture);
                }
                return Window.Session.Panel == null && NumberOf(Player.Still()) == Pictures;
            }, "the other PC's screen is not to be seen");

            /// <summary>Has the other PC send its screen again and again, a picture
            /// every 20 ms, until something is true.</summary>
            public void Send(Func<bool> done, string what)
            {
                var clock = Stopwatch.StartNew();
                int sent = 0;
                Until(() =>
                {
                    for (; sent * 20 < clock.ElapsedMilliseconds; sent++) There.Send(_screen[sent % Pictures]);
                    return done();
                }, what);
            }

            public void Network(bool on) => _wire.Cut = !on;

            /// <summary>The other PC gives the right to control it, or takes it
            /// away.</summary>
            /// <param name="desktop">Null takes it away.</param>
            public void Allow(Desktop desktop)
            {
                There.Stream.Input = desktop;
                Talk.Say("{\"type\":\"input\",\"on\":" + (desktop != null ? "true" : "false") + "}");
                Until(() => Window.Picture.IsEnabled == (desktop != null), "the window did not hear of it");
            }

            /// <summary>Clicks into the picture, on the button that WPF finds at
            /// that part of its width and height, if there is one.</summary>
            public void Click(double across = 0.5, double down = 0.5)
            {
                var stage = Window.Stage;
                var there = stage.InputHitTest(new Point(stage.ActualWidth * across, stage.ActualHeight * down)) as DependencyObject;
                while (there is not (null or ButtonBase)) there = VisualTreeHelper.GetParent(there);
                (there as ButtonBase)?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }

            /// <summary>What the window wants of the stream, as the other PC heard
            /// it last.</summary>
            public LinkStreamWish Wish => There.Heard.Select(said => LinkStreamWish.Read(JsonDocument.Parse(said).RootElement)).Last(wish => wish != null).Value;

            public void Dispose()
            {
                nint picture = ((WatchHost)Player.Element).Handle;
                Window.Close();
                Until(() => !IsWindow(picture), "the picture's window is still there");
                _ground.Dispose();
                _wire.Dispose();
                _card.Dispose();
            }
        }

        /// <summary>What the other PC does with the keyboard and the mouse that
        /// it is given.</summary>
        private sealed class Desktop : IPlayInputOutput
        {
            public readonly ConcurrentQueue<string> Did = new();
            public void Move(int x, int y) { }
            public void Point(int x, int y) { }
            public void Touch(ReadOnlySpan<PlayTouch> touches) { }
            public void Apply(in PlayInputEvent input) => Did.Enqueue($"{input.Kind} {input.Code:X}");
        }

        private const uint NoSize = 1, NoMove = 2, NoOrder = 4, NoActivate = 0x10; // SWP_

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindow(nint window);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(nint window, nint after, int left, int top, int width, int height, uint how);

        [DllImport("user32.dll")]
        private static extern nint SendMessageW(nint window, uint message, nint wide, nint low);

        private static int NumberOf(ImageSource picture)
            => picture is BitmapSource still ? Screens.NumberOf(Pixels(still), still.PixelWidth, still.PixelHeight, Height) : -1;

        private static void Run(Action<Watched> test) => PageRenderDumpPages.WithApp((_, _) =>
        {
            using var pc = new Watched();
            test(pc);
        }, TimeSpan.FromMinutes(3), "the test of the window with its player timed out");

        /// <summary>The other PC's screen comes into the window, on all of its
        /// place, and with what the user picked. WPF itself has nothing to draw
        /// while it runs. The network stands still for a while. The last picture
        /// lies behind the words then, and the screen is there again afterward.
        /// When the window closes, the other PC hears of it.</summary>
        [Fact]
        public void TheOtherPcsScreen_IsInTheWindow() => Run(pc =>
        {
            var window = pc.Window;
            Assert.Equal((Strings.Instance.Watch_Connecting, Visibility.Hidden), (window.Session.Panel.Title, window.Screen.Visibility));
            pc.See();
            Assert.Equal(Visibility.Visible, window.Screen.Visibility);
            Assert.Same(pc.Player.Element, window.Screen.Child);
            var scale = VisualTreeHelper.GetDpi(window.Stage);
            Assert.True(window.Stage.ActualHeight > 300);
            Assert.Equal(((int)Math.Round(window.Stage.ActualWidth * scale.DpiScaleX), (int)Math.Round(window.Stage.ActualHeight * scale.DpiScaleY)),
                ((WatchHost)pc.Player.Element).Size);

            Until(() => !ProgressRingTests.Draws, "WPF goes on drawing under the picture");

            Assert.Equal((true, 0.5, false), (pc.Player.Sound, pc.Player.Volume, pc.Player.Fill));
            (window.Session.Sound, window.Session.Volume, window.Session.Fit) = (false, 25, RemotePlayFit.Fill);
            Assert.Equal((false, 0.25, true), (pc.Player.Sound, pc.Player.Volume, pc.Player.Fill));

            pc.Network(false);
            Until(() => window.Session.Panel?.Title == Strings.Instance.Watch_Reconnecting && window.Screen.Visibility == Visibility.Hidden, "the window does not say that the connection dropped");
            Assert.Equal(Pictures, NumberOf(window.Behind.Source));
            pc.Network(true);
            pc.See();
            Assert.Equal(Visibility.Visible, window.Screen.Visibility);

            window.Close();
            Until(() => pc.There.Heard.Any(said => said.Contains("\"leave\"")), "the other PC did not hear of the end");
        });

        /// <summary>The user drags the window to another display. The other PC
        /// hears of that one's refresh rate, and sends as many pictures a second
        /// from then on.</summary>
        [Fact]
        public void AnotherDisplay_TellsItsRefreshRate() => Run(pc =>
        {
            const double Former = 37;
            pc.See();
            var (watch, size) = (pc.Window.Session.Watch, ((WatchHost)pc.Player.Element).Size);
            watch.Resize(size.Width, size.Height, Former);
            Until(() => pc.Wish.Rate == Former, "the other PC did not hear of the first refresh rate");
            pc.Display.Left = true;
            Until(() => pc.Wish.Rate == RemotePlayDisplay.Whole(TouchControllerOverlay.RefreshAt(0, 0, 800, 600)), "the other PC did not hear of the other refresh rate");
            Assert.Equal(size, (pc.Wish.Width, pc.Wish.Height));
        });

        /// <summary>This PC is too slow for the whole window. The other PC hears
        /// what it takes instead, and the window's size again when the user picks
        /// a quality.</summary>
        [Fact]
        public void APcThatIsTooSlow_TellsTheOtherOne() => Run(pc =>
        {
            pc.See();
            var (session, size) = (pc.Window.Session, ((WatchHost)pc.Player.Element).Size);
            void Hears(int width, int height, double rate) => Until(() => (pc.Wish.Width, pc.Wish.Height, pc.Wish.Rate) == (width, height, rate), "the other PC did not hear of it");
            double whole = pc.Wish.Rate;
            session.PictureLags(new WatchRoom(400, 225, 30));
            Hears(400, 225, 30);
            session.Quality = RemotePlayQuality.Best;
            Hears(size.Width, size.Height, whole);
        });

        /// <summary>The user makes the picture by hand. What is picked also goes into
        /// what the window says of itself, because a PadForge up to 7.1.1 reads it
        /// nowhere else. When this PC does not keep up, that holds with it. A quality
        /// brings the window's own size, rate and codecs back.</summary>
        [Fact]
        public void APictureMadeByHand_ReachesAnOlderPadForgeToo() => Run(pc =>
        {
            pc.See();
            var (session, size, own) = (pc.Window.Session, ((WatchHost)pc.Player.Element).Size, pc.Wish);
            void Hears(int width, int height, double rate, params LinkCodec[] codecs) => Until(() => pc.Wish is var wish
                && (wish.Width, wish.Height, wish.Rate) == (width, height, rate) && wish.Codecs.SequenceEqual(codecs), $"the other PC did not hear of {width} x {height}, {rate}");
            session.Custom = true;
            session.Resolution = session.Resolutions.ToList().IndexOf("2160p (4K)");
            session.FrameRate = session.FrameRates.ToList().IndexOf("30");
            Hears(16384, 2160, 30, own.Codecs);
            session.Codec = (int)RemotePlayCodec.H264;
            Hears(16384, 2160, 30, own.Codecs[^1]);
            session.PictureLags(WatchRoom.All with { Width = 1280, Height = 720 });
            Hears(1280, 720, 30, own.Codecs[^1] with { Width = 1280, Height = 720 });
            session.Quality = RemotePlayQuality.Balanced;
            Hears(size.Width, size.Height, own.Rate, own.Codecs);
        });

        /// <summary>A PadForge up to 7.1.1 does not say what its displays show a
        /// second. The list goes as far as it sends pictures then, also on a quicker
        /// display here.</summary>
        [Fact]
        public void ThePicturesOfAnOlderPadForge_EndWhereItsStreamDoes() => Run(pc =>
        {
            pc.See();
            var session = pc.Window.Session;
            pc.Talk.Say("""{"type":"allowed","displays":[{"id":"1","width":2560,"height":1440,"main":true}]}""");
            Until(() => session.Displays.Count == 2, "the window did not hear of the display");
            session.Hertz = 360;
            Assert.Equal(("1440p", "120"), (session.Resolutions[^1], session.FrameRates[^1]));
        });

        /// <summary>The flyout is open on a picture made by hand, and says what comes:
        /// the size and the codec on the screen, whether it came in HDR, and how
        /// much it was in a second.</summary>
        [Fact]
        public void WhatComes_IsSaidWhileTheFlyoutIsOpen() => Run(pc =>
        {
            pc.See();
            var session = pc.Window.Session;
            session.Custom = true;
            session.SettingsShow = true;
            Assert.Null(session.NowLine); // one look is no second
            pc.Send(() => session.NowLine != null, "nothing is said of what comes");
            Assert.Matches(@"^Now: 640 x 360, \d+ fps, H\.264, \d+(\.\d)? Mbit/s$", session.NowLine);
            session.HdrNow = () => (true, true);
            pc.Send(() => session.NowLine?.Contains(", H.264 HDR, ") == true, "the line leaves out that the picture came in HDR");
            session.SettingsShow = false;
            Assert.Null(session.NowLine);
        });

        /// <summary>Somebody ends it on the other PC. The picture stays until the
        /// words are drawn, so the window is never black. It lies behind them
        /// then, and the button that comes with them brings the screen
        /// again.</summary>
        [Fact]
        public void AfterAnEnd_TheButtonBringsTheScreenAgain() => Run(pc =>
        {
            var window = pc.Window;
            pc.See();
            var first = pc.Player;
            nint picture = ((WatchHost)first.Element).Handle;
            int lastSeen = 0;
            window.Screen.IsVisibleChanged += (_, _) => { if (!window.Screen.IsVisible) lastSeen = NumberOf(first.Still()); };
            pc.Talk.End("{\"type\":\"ended\",\"why\":\"stopped\"}");
            Until(() => window.Session.Panel is { Again: true, CanPress: true }, "the window did not hear of the end");
            Assert.Equal(Pictures, NumberOf(window.Behind.Source));
            Until(() => !IsWindow(picture) && window.Screen.Visibility == Visibility.Hidden, "the picture is still there");
            Assert.Equal(Pictures, lastSeen);

            window.Session.PanelCommand.Execute(null);
            Assert.Null(window.Behind.Source);
            Assert.NotSame(first, pc.Player);
            pc.See();
            Assert.Same(pc.Player.Element, window.Screen.Child);
            Assert.Equal((2, Visibility.Visible), (pc.There.Asks, window.Screen.Visibility));
        });

        /// <summary>The user minimizes the window in full screen and comes back.
        /// The other PC goes on with the size it has, or the first thing to be
        /// seen would be a small picture, blurred over the whole display. A size
        /// that has changed meanwhile goes over then.</summary>
        [Fact]
        public void AMinimizedWindow_AsksForNoOtherSize() => Run(pc =>
        {
            const nint Minimized = 1, Maximized = 2; // SIZE_
            var window = pc.Window;
            nint handle = new WindowInteropHelper(window).Handle;
            var display = FlyoutPlacement.Of(window);
            // Windows moves the window and then says what it is now.
            void Windows(nint state, int left, int top)
            {
                SetWindowPos(handle, 0, left, top, 0, 0, NoSize | NoOrder | NoActivate);
                SendMessageW(handle, 5, state, 0); // WM_SIZE
            }
            // Longer than a size waits before it goes over.
            void Wait()
            {
                var clock = Stopwatch.StartNew();
                Until(() => clock.ElapsedMilliseconds > 900, "");
            }

            window.PutBack(new WatchPlace(display.Left + 40, display.Top + 50, 800, 500));
            pc.See();
            window.IsFullScreen = true;
            Until(() => pc.Rooms[^1] == (800, 600), "the other PC does not know the size of full screen");
            int said = pc.Rooms.Length;
            var room = window.Stage.RenderSize;

            Windows(Minimized, -32000, -32000); // where Windows keeps minimized windows
            Wait();
            Assert.Equal((WindowState.Minimized, true, room), (window.WindowState, window.IsFullScreen, window.Stage.RenderSize));
            Assert.Empty(pc.Rooms.Skip(said));
            pc.Resize(640, 480);
            Wait();
            Assert.Empty(pc.Rooms.Skip(said));

            Windows(Maximized, display.Left + 40, display.Top + 50);
            Until(() => pc.Rooms.Length > said, "the other PC does not hear of the new size");
            Assert.True(window.IsFullScreen);
            Assert.All(pc.Rooms.Skip(said), now => Assert.Equal((640, 480), now));
        });

        /// <summary>A click anywhere in the picture asks Windows for the keyboard
        /// and the mouse, up to the picture's corners.</summary>
        [Fact]
        public void AClickAnywhereInThePicture_Counts() => Run(pc =>
        {
            pc.See();
            int asked = 0;
            WatchCapture.TakeHooks = () => { asked++; return false; };
            try
            {
                pc.Click();
                Assert.Equal(0, asked); // not allowed yet
                pc.Allow(new Desktop());
                foreach (var (across, down) in new[] { (0.5, 0.5), (0.01, 0.01), (0.99, 0.01), (0.01, 0.99), (0.99, 0.99) })
                {
                    int before = asked;
                    pc.Click(across, down);
                    Assert.Equal((across, down, before + 1), (across, down, asked));
                }
            }
            finally { WatchCapture.TakeHooks = null; }
        });

        /// <summary>Windows gives PadForge no hook, so a click into the picture
        /// takes nothing. In full screen the bar comes and says so.</summary>
        [Fact]
        public void AClickThatTakesNothing_IsSaidInFullScreen() => Run(pc =>
        {
            var window = pc.Window;
            pc.See();
            pc.Allow(new Desktop());
            window.IsFullScreen = true;
            window.Rests();
            Assert.False(window.BarShows);
            WatchCapture.TakeHooks = () => false;
            try { pc.Click(); }
            finally { WatchCapture.TakeHooks = null; }
            Assert.Equal((false, false, Strings.Instance.Watch_Note_NotTaken, true),
                (window.Session.Captured, pc.IsPointerHidden, window.Session.Note, window.BarShows));
        });

        /// <summary>The other PC allows this one's keyboard and mouse. After a
        /// click into the picture, a key that is pressed here is pressed there
        /// and does nothing here. They are back when the other PC takes that
        /// away, and when the window closes, and then no key stays down
        /// there.</summary>
        [Fact]
        public void AKey_IsPressedOnTheOtherPc() => Run(pc =>
        {
            var (window, there) = (pc.Window, new Desktop());
            bool Key(bool isDown) => InputHookManager.HandleKeyboardEvent(0x41, 0x1E, 0, IntPtr.Zero, isDown);
            void Are(bool over) => Assert.Equal((over, over, over), (window.Session.Captured, pc.IsPointerHidden, InputHookManager.Capture.Runs));

            bool paused = InputHookManager.ConsumePaused;
            try
            {
                InputHookManager.ConsumePaused = false; // as while the engine evaluates
                _ = new InputHookManager();             // no key is held
                OwnHidOutput.ResetForTests();
                WatchCapture.TakeHooks = () => true;

                pc.See();
                Assert.False(window.Picture.IsEnabled);
                pc.Allow(there);
                Are(false);
                pc.Click();
                Are(true);
                Assert.True(Key(true) && Key(false));
                Until(() => there.Did.Count == 2, "the key did not arrive");
                Assert.Equal(["KeyDown 41", "KeyUp 41"], there.Did);

                pc.Allow(null);
                Until(() => !window.Session.Captured, "the window does not say that they are back");
                Are(false);
                Assert.False(Key(true) || Key(false));

                pc.Allow(there);
                pc.Click();
                Are(true);
                Assert.True(Key(true));
                Until(() => there.Did.Count == 3, "the key did not arrive");
                window.Close();
                Until(() => !pc.IsPointerHidden && there.Did.Count == 4, "the key is still down");
                Assert.Equal("KeyUp 41", there.Did.Last());
                Assert.False(InputHookManager.Capture.Runs);
            }
            finally
            {
                InputHookManager.Capture.Lose(WatchCaptureEnd.Asked);
                Key(false);
                WatchCapture.TakeHooks = null;
                InputHookManager.ConsumePaused = paused;
            }
        });
    }
}
