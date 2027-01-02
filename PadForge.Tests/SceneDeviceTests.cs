using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using PadForge.Common;
using PadForge.Common.Shells;
using PadForge.Controls;
using PadForge.Engine;
using PadForge.Services;
using PadForge.ViewModels;
using static PadForge.Tests.AnswerFromAnotherDeviceTests;

namespace PadForge.Tests
{
    /// <summary>
    /// The device that WPF draws a controller's still with
    /// (<see cref="SceneDevice"/>). A still that makes a device of its own can
    /// stop every window of PadForge for good, when WPF makes the graphics
    /// card's device for a window at that moment.
    ///
    /// <para>It replaces <see cref="StagePictures.DrawStill"/>, so it runs
    /// apart.</para>
    /// </summary>
    [Collection("StagePictureStatics")]
    public class SceneDeviceTests
    {
        /// <summary>The first 3D picture of a thread that has it takes less than
        /// a millisecond. One that makes and tests a device takes 25 and more.
        /// The shortest of ten counts, because the PC may be busy.</summary>
        [Fact]
        public void APictureMakesNoDeviceOfItsOwn()
        {
            double shortest = double.MaxValue;
            for (int i = 0; i < 10; i++)
                shortest = Math.Min(shortest, OnAnotherThread(() =>
                {
                    using var device = new SceneDevice();
                    return FirstPicture(Brushes.Red);
                }));
            Assert.True(shortest < 10, $"the first picture took {shortest:0.0} ms");
        }

        /// <summary>WPF's drawing thread makes and tests the device, and the
        /// thread that asked only waits. Its own work is then less than half of
        /// what a picture costs that makes a device. The least of five counts on
        /// both sides, in the processor's cycles of that one thread.</summary>
        [Fact]
        public void TheDrawingThreadMakesTheDevice()
        {
            double asking = double.MaxValue, making = double.MaxValue;
            for (int i = 0; i < 5; i++)
            {
                LetUnusedDevicesGo();
                asking = Math.Min(asking, OnAnotherThread(() =>
                {
                    FlatPicture();
                    SceneDevice device = null;
                    double cycles = CyclesOf(() => device = new SceneDevice());
                    device.Dispose();
                    return cycles;
                }));
                LetUnusedDevicesGo();
                making = Math.Min(making, OnAnotherThread(() =>
                {
                    FlatPicture();
                    return CyclesOf(() => FirstPicture(Brushes.Red));
                }));
            }
            Assert.True(asking < making / 2, $"asking took {asking / 1e6:0.0} million cycles and making {making / 1e6:0.0}");
        }

        /// <summary>A change of the display takes the device from every window.
        /// The next picture finds one that WPF's drawing thread made, as the first
        /// one did. The window is taken away here, which takes the device too. The
        /// least of five counts on both sides.</summary>
        [Fact]
        public void APictureMakesNoDeviceAfterTheWindowLostIt()
        {
            double drawing = double.MaxValue, making = double.MaxValue;
            for (int i = 0; i < 5; i++)
            {
                LetUnusedDevicesGo();
                OnAnotherThread(() =>
                {
                    FlatPicture();
                    using var device = new SceneDevice();
                    void LoseIt()
                    {
                        const BindingFlags inside = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic;
                        ((HwndSource)typeof(SceneDevice).GetField("_window", inside).GetValue(device)).Dispose();
                        using var last = (HwndSource)typeof(SceneDevice).GetMethod("HiddenWindow", inside).Invoke(null, new object[] { 1, 1 });
                        typeof(SceneDevice).GetMethod("DrawNow", inside).Invoke(null, new object[] { last, 2, 1 });
                    }
                    LoseIt();
                    making = Math.Min(making, CyclesOf(() => FirstPicture(Brushes.Red)));
                    drawing = Math.Min(drawing, CyclesOf(() => SceneDevice.Draw(Scene(Brushes.Red), 16, 16)));
                    return 0;
                });
            }
            Assert.True(drawing < making / 2, $"the picture took {drawing / 1e6:0.0} million cycles and one that makes a device {making / 1e6:0.0}");
        }

        /// <summary>A Home card that is dragged is drawn to a picture on the
        /// window's own thread. While its model moves, the still under the model
        /// is drawn in its place, so the picture makes no device. It is the one
        /// of a card whose still shows and costs about the same, and the card
        /// shows the model again after it. The least of five counts on both
        /// sides.</summary>
        [Fact]
        public void ThePictureOfADraggedCardMakesNoDevice() => RunSta(_ =>
        {
            var capture = typeof(PadForge.Views.HomePage).GetMethod("CaptureCardVisual", BindingFlags.Static | BindingFlags.NonPublic);
            byte[] Taken(Border card) => Pixels((BitmapSource)capture.Invoke(null, new object[] { card }));
            static Style Shows(Type of, Visibility how) => new(of) { Setters = { new Setter(UIElement.VisibilityProperty, how) } };
            try
            {
                StagePictures.ForgetStills();
                StagePictures.MakeStill("XboxSeries", "Carbon");
                Assert.True(StagePictures.TryGetStill("XboxSeries", "Carbon", out var color, out var _));
                var live = StagePictures.LiveModelFor("XboxSeries", "Carbon");
                Assert.NotNull(live);

                // The still and the model as the card's template has them.
                (Border Card, Image Still, LiveStage Stage) Card(bool moves)
                {
                    var still = new Image { Source = color, Style = Shows(typeof(Image), moves ? Visibility.Hidden : Visibility.Visible) };
                    var stage = new LiveStage { Model = live, Picture = color, Style = Shows(typeof(LiveStage), moves ? Visibility.Visible : Visibility.Collapsed) };
                    var card = new Border { Width = StagePictures.BoxWidth, Height = StagePictures.BoxHeight, Child = new Grid { Children = { still, stage } } };
                    card.Measure(new Size(card.Width, card.Height));
                    card.Arrange(new Rect(0, 0, card.Width, card.Height));
                    card.UpdateLayout();
                    return (card, still, stage);
                }

                double moving = double.MaxValue, resting = double.MaxValue;
                byte[] ofMoving = null, ofResting = null;
                for (int i = 0; i < 5; i++)
                {
                    LetUnusedDevicesGo();
                    OnAnotherThread(() =>
                    {
                        var (rests, moves) = (Card(false), Card(true));
                        Taken(rests.Card);
                        resting = Math.Min(resting, CyclesOf(() => ofResting = Taken(rests.Card)));
                        moving = Math.Min(moving, CyclesOf(() => ofMoving = Taken(moves.Card)));
                        Assert.Equal((Visibility.Hidden, Visibility.Visible), (moves.Still.Visibility, moves.Stage.Visibility));
                        return 0;
                    });
                }
                Assert.True(moving < resting * 2, $"the picture of a card that moves took {moving / 1e6:0.0} million cycles and one of a card at rest {resting / 1e6:0.0}");
                Assert.Equal(ofResting, ofMoving);
                Assert.Contains(ofMoving, b => b != 0);
            }
            finally { StagePictures.ForgetStills(); }
        });

        /// <summary>A picture that fails, as while the display changes, is tried
        /// again, 50 ms later each time. One that keeps failing says so, and the
        /// next one is drawn.</summary>
        [Fact]
        public void APictureThatFailsIsTriedAgain() => OnAnotherThread(() =>
        {
            using var device = new SceneDevice();
            long from = Stopwatch.GetTimestamp();
            Assert.Throws<ArgumentNullException>(() => SceneDevice.Draw(null, 16, 16));
            Assert.InRange(Stopwatch.GetElapsedTime(from).TotalMilliseconds, 190, 10000);
            Assert.Contains(Pixels(SceneDevice.Draw(Scene(Brushes.Red), 16, 16)), b => b != 0);
            return 0;
        });

        /// <summary>Windows can have no room for one more window when the
        /// pictures are done. They are drawn on threads of PadForge's own, where
        /// an exception would end the program, so letting go of the device
        /// raises none. A window of the test's own raises one there.</summary>
        [Fact]
        public void TheDeviceIsLetGoWhereNoWindowCanBeMade() => OnAnotherThread(() =>
        {
            var device = new SceneDevice();
            HookProc refuse = (code, _, _) => code == HCBT_CREATEWND ? 1 : 0;
            nint hook = SetWindowsHookEx(WH_CBT, refuse, 0, GetCurrentThreadId());
            Assert.NotEqual(0, hook);
            try
            {
                Assert.ThrowsAny<Exception>(() => new HwndSource(new HwndSourceParameters("PadForge test") { ParentWindow = -3, WindowStyle = 0x40000000 }));
                device.Dispose();
            }
            finally
            {
                UnhookWindowsHookEx(hook);
                GC.KeepAlive(refuse);
            }
            Assert.False(SceneDevice.IsOpenHere);
            return 0;
        });

        private const int WH_CBT = 5, HCBT_CREATEWND = 3;

        private delegate nint HookProc(int code, nint what, nint about);

        /// <summary>A hook on one thread of this program: Windows asks it
        /// before it makes a window there.</summary>
        [DllImport("user32.dll", SetLastError = true)]
        private static extern nint SetWindowsHookEx(int kind, HookProc hook, nint module, uint thread);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool UnhookWindowsHookEx(nint hook);

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        private static double CyclesOf(Action work)
        {
            QueryThreadCycleTime(GetCurrentThread(), out ulong from);
            work();
            QueryThreadCycleTime(GetCurrentThread(), out ulong to);
            return to - from;
        }

        [DllImport("kernel32.dll")]
        private static extern nint GetCurrentThread();

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool QueryThreadCycleTime(nint thread, out ulong cycles);

        /// <summary>A picture drawn with it is the one that WPF draws by itself.
        /// It is frozen, and its pixels stay when the device is gone.</summary>
        [Fact]
        public void APictureIsTheOneThatWpfDraws()
        {
            BitmapSource drawn = null, own = null;
            OnAnotherThread(() =>
            {
                var scene = Scene(Brushes.Red);
                drawn = SceneDevice.Draw(scene, 16, 16);
                Assert.False(SceneDevice.IsOpenHere);
                var bitmap = new RenderTargetBitmap(16, 16, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(scene);
                bitmap.Freeze();
                own = bitmap;
                return 0;
            });
            Assert.True(drawn.IsFrozen);
            Assert.Equal(Pixels(own), Pixels(drawn));
            Assert.Contains(Pixels(drawn), b => b != 0);

            // No picture of a model goes around it.
            Assert.DoesNotContain("new RenderTargetBitmap", ExtrasPageTests.RepoText("PadForge.App", "Models3D", "ControllerStill.cs"));
        }

        /// <summary>Every still that the service asks for is drawn on a thread
        /// that has it.</summary>
        [Fact]
        public void EveryStillOfTheServiceIsDrawnWithIt() => RunSta(dispatcher =>
        {
            var draw = StagePictures.DrawStill;
            try
            {
                StagePictures.ForgetStills();
                using var service = new InputService(new MainViewModel());
                var drawn = new List<(string Family, bool With)>();
                StagePictures.DrawStill = (family, _) =>
                {
                    drawn.Add((family, SceneDevice.IsOpenHere));
                    return null;
                };
                Call(service, "WantStill", "One", "A");
                Call(service, "WantStill", "Two", "A");
                PumpUntil(dispatcher, () => drawn.Count == 2 && !Get<bool>(service, "_stillPosted"));
                Assert.Equal(new[] { ("One", true), ("Two", true) }, drawn);

                // So is one that is wanted later.
                Call(service, "WantStill", "Three", "A");
                PumpUntil(dispatcher, () => drawn.Count == 3 && !Get<bool>(service, "_stillPosted"));
                Assert.Equal(("Three", true), drawn[2]);
            }
            finally
            {
                StagePictures.DrawStill = draw;
                StagePictures.ForgetStills();
            }
        });

        /// <summary>A model that could not be drawn, as while the displays are
        /// set up after sign-in, is drawn again at once, and the card gets its
        /// still. One that fails three times leaves the card the 2D
        /// art.</summary>
        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        [InlineData(3)]
        public void AStillThatFailedIsDrawnAgain(int failures) => RunSta(dispatcher =>
        {
            var draw = StagePictures.DrawStill;
            try
            {
                StagePictures.ForgetStills();
                var main = new MainViewModel();
                var pad = main.Pads[0];
                (pad.OutputType, pad.ProfileId) = (VirtualControllerType.Xbox, "xbox-series-xs");
                var card = new SlotSummary(0);
                main.Dashboard.SlotSummaries.Add(card);
                using var service = new InputService(main);
                int drawn = 0;
                StagePictures.DrawStill = (_, _) => Interlocked.Increment(ref drawn) <= failures
                    ? throw new InvalidOperationException("the display changes")
                    : SceneDevice.Draw(Scene(Brushes.Red), 16, 16);

                service.RefreshPictures();
                Assert.True(Get<bool>(service, "_stillPosted"));
                PumpUntil(dispatcher, () => !Get<bool>(service, "_stillPosted"));
                var (family, finish) = StagePictures.StillFor(pad.ProfileId, pad.OutputType, pad.GetModelAppearance);
                Assert.True(StagePictures.TryGetStill(family, finish, out var still, out _));
                var art = StagePictures.Color(StagePictures.PathFor(pad.ProfileId, pad.OutputType, pad.GetModelAppearance));
                Assert.NotNull(art);
                Assert.Equal((Math.Min(failures + 1, 3), failures < 3), (drawn, still != null));
                Assert.Same(still ?? art, card.Picture);
            }
            finally
            {
                StagePictures.DrawStill = draw;
                StagePictures.ForgetStills();
            }
        });

        /// <summary>A shell that was picked and left again before its turn
        /// is not drawn.</summary>
        [Fact]
        public void TheServiceDrawsNoShellThatWasLeftAgain() => RunSta(dispatcher =>
        {
            var draw = StagePictures.DrawStill;
            try
            {
                StagePictures.ForgetStills();
                using var service = new InputService(new MainViewModel());
                var drawn = new List<string>();
                StagePictures.DrawStill = (_, finish) => { drawn.Add(finish); return null; };
                Call(service, "WantStill", "DS4", "file:left");
                Call(service, "WantStill", "One", "A");
                service.RefreshPictures();
                PumpUntil(dispatcher, () => drawn.Count > 0 && !Get<bool>(service, "_stillPosted"));
                Assert.Equal(new[] { "A" }, drawn);

                Call(service, "WantStill", "DS4", "file:left");
                service.RefreshPictures();
                PumpUntil(dispatcher, () => !Get<bool>(service, "_stillPosted"));
                Assert.Equal(new[] { "A" }, drawn);

                // The next one is drawn as ever.
                Call(service, "WantStill", "Two", "B");
                PumpUntil(dispatcher, () => drawn.Count == 2 && !Get<bool>(service, "_stillPosted"));
                Assert.Equal(new[] { "A", "B" }, drawn);
            }
            finally
            {
                StagePictures.DrawStill = draw;
                StagePictures.ForgetStills();
            }
        });

        /// <summary>The thread that asked for a still can end while the still is
        /// drawn, and its windows end with it. On 2027-01-01 the device went with
        /// them in a test run. The still made and tested one of its own, and every
        /// window stood still. The shortest of three counts.</summary>
        [Fact]
        public void AStillWhoseAskerIsGoneMakesNoDeviceOfItsOwn()
        {
            var draw = StagePictures.DrawStill;
            try
            {
                StagePictures.ForgetStills();
                double shortest = double.MaxValue;
                for (int i = 0; i < 3; i++)
                {
                    var (begun, gone, drawn) = (new ManualResetEventSlim(), new ManualResetEventSlim(), new ManualResetEventSlim());
                    double took = double.MaxValue;
                    string family = "One" + i;
                    StagePictures.DrawStill = (_, _) =>
                    {
                        begun.Set();
                        gone.Wait(TimeSpan.FromSeconds(30));
                        try { took = FirstPicture(Brushes.Red); }
                        finally { drawn.Set(); }
                        return null;
                    };
                    RunSta(dispatcher =>
                    {
                        using var service = new InputService(new MainViewModel());
                        Call(service, "WantStill", family, "A");
                        PumpUntil(dispatcher, () => begun.IsSet);
                    });
                    LetUnusedDevicesGo();
                    gone.Set();
                    Assert.True(drawn.Wait(TimeSpan.FromSeconds(30)), "the still was not drawn");
                    shortest = Math.Min(shortest, took);
                }
                Assert.True(shortest < 10, $"the still's picture took {shortest:0.0} ms");
            }
            finally
            {
                StagePictures.DrawStill = draw;
                StagePictures.ForgetStills();
            }
        }

        /// <summary>The pictures of the colorway list are drawn while windows,
        /// menus and hover texts come and go. Their thread has the device before
        /// it draws the first one. The shortest of three counts.</summary>
        [Fact]
        public void TheColorwayListMakesNoDeviceForItsPictures() => RunSta(dispatcher =>
        {
            var draw = ColorwayPictures.Draw;
            try
            {
                var one = ColorwayChoices.For("DS4").Take(1).ToList();
                double shortest = double.MaxValue;
                for (int i = 0; i < 3; i++)
                {
                    double took = double.MaxValue;
                    bool drawn = false;
                    ColorwayPictures.Forget();
                    ColorwayPictures.Draw = (_, _) =>
                    {
                        try { took = FirstPicture(Brushes.Red); }
                        finally { Volatile.Write(ref drawn, true); }
                        return null;
                    };
                    LetUnusedDevicesGo();
                    ColorwayPictures.Fill("DS4", one, () => 0, dispatcher, CancellationToken.None);
                    PumpUntil(dispatcher, () => Volatile.Read(ref drawn));
                    shortest = Math.Min(shortest, took);
                }
                Assert.True(shortest < 10, $"the list's first picture took {shortest:0.0} ms");
            }
            finally
            {
                ColorwayPictures.Draw = draw;
                ColorwayPictures.Forget();
            }
        });

        /// <summary>Ends what older pictures still hold, and has WPF tell its
        /// drawing thread which windows are gone, which takes one more window.
        /// Nobody sees it: it is a child of the message window.</summary>
        private static void LetUnusedDevicesGo()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            OnAnotherThread(() =>
            {
                new HwndSource(new HwndSourceParameters("PadForge test") { ParentWindow = -3, WindowStyle = 0x40000000, Width = 8, Height = 8 }).Dispose();
                return 0;
            });
            Thread.Sleep(100);
        }

        /// <summary>The device goes when it is let go, and so do its copies of
        /// the textures. That waits neither for the garbage collector nor for the
        /// thread's next window or its end. The texture is 4 MB of one color, so
        /// that the copy can be found by its first pixels. The texture itself
        /// stays, as it does while a card shows the model moving.</summary>
        [Fact]
        public void TheDeviceGoesWhenItIsLetGo()
        {
            const uint color = 0xFFE95A3C;
            var pixels = new uint[1024 * 1024];
            Array.Fill(pixels, color);
            var texture = new ImageBrush(BitmapSource.Create(1024, 1024, 96, 96, PixelFormats.Bgra32, null, pixels, 1024 * 4));
            texture.Freeze();

            LetUnusedDevicesGo();
            Assert.True(GC.TryStartNoGCRegion(100 << 20));
            try
            {
                OnAnotherThread(() =>
                {
                    using (new SceneDevice())
                    {
                        SceneDevice.Draw(Scene(texture), 16, 16);
                        Assert.True(CopiesOf(color) > 0, "the device has no copy of the texture");
                    }
                    Assert.Equal(0, CopiesOf(color));
                    return 0;
                });
                Assert.Equal(GCLatencyMode.NoGCRegion, GCSettings.LatencyMode);
            }
            finally
            {
                if (GCSettings.LatencyMode == GCLatencyMode.NoGCRegion) GC.EndNoGCRegion();
            }
            GC.KeepAlive(texture);
        }

        /// <summary>How many pieces of memory of 4 MB and more, asked of Windows
        /// one by one, begin with this color.</summary>
        private static int CopiesOf(uint color)
        {
            int copies = 0;
            var first = new uint[4];
            nint self = Process.GetCurrentProcess().Handle, at = 0;
            while (VirtualQuery(at, out var piece, Marshal.SizeOf<MemoryPiece>()) != 0)
            {
                if (piece.State == MEM_COMMIT && piece.Type == MEM_PRIVATE && piece.Size >= 4 << 20
                    && ReadProcessMemory(self, piece.Base, first, sizeof(uint) * first.Length, out _)
                    && first.All(p => p == color)) copies++;
                at = piece.Base + piece.Size;
            }
            return copies;
        }

        private const uint MEM_COMMIT = 0x1000, MEM_PRIVATE = 0x20000;

        [StructLayout(LayoutKind.Sequential)]
        private struct MemoryPiece
        {
            public nint Base, Allocation;
            public uint AllocationProtect;
            public ushort Partition;
            public nint Size;
            public uint State, Protect, Type;
        }

        [DllImport("kernel32.dll")]
        private static extern nint VirtualQuery(nint address, out MemoryPiece piece, nint size);

        [DllImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ReadProcessMemory(nint process, nint address, [Out] uint[] to, nint size, out nint read);

        /// <summary>The time of a thread's first picture with a 3D scene, in
        /// milliseconds. A flat picture goes first, so what WPF sets up for a
        /// new thread is there.</summary>
        private static double FirstPicture(Brush paint)
        {
            FlatPicture();
            var scene = Scene(paint);
            var picture = new RenderTargetBitmap(16, 16, 96, 96, PixelFormats.Pbgra32);
            long from = Stopwatch.GetTimestamp();
            picture.Render(scene);
            double took = Stopwatch.GetElapsedTime(from).TotalMilliseconds;
            var pixel = new byte[4];
            picture.CopyPixels(new Int32Rect(8, 8, 1, 1), pixel, 4, 0);
            Assert.True(pixel[2] > 200, "the scene is not in the picture");
            return took;
        }

        private static void FlatPicture()
            => new RenderTargetBitmap(16, 16, 96, 96, PixelFormats.Pbgra32).Render(new Border { Width = 16, Height = 16 });

        private static byte[] Pixels(BitmapSource picture)
        {
            var pixels = new byte[picture.PixelWidth * picture.PixelHeight * 4];
            picture.CopyPixels(pixels, picture.PixelWidth * 4, 0);
            return pixels;
        }

        /// <summary>A lit triangle, laid out at 16 by 16.</summary>
        private static Viewport3D Scene(Brush paint)
        {
            var triangle = new MeshGeometry3D
            {
                Positions = { new Point3D(-1, -1, 0), new Point3D(1, -1, 0), new Point3D(0, 1, 0) },
                TextureCoordinates = { new Point(0, 1), new Point(1, 1), new Point(0.5, 0) },
            };
            var scene = new Viewport3D
            {
                Width = 16,
                Height = 16,
                Camera = new OrthographicCamera(new Point3D(0, 0, 4), new Vector3D(0, 0, -1), new Vector3D(0, 1, 0), 2),
                Children =
                {
                    new ModelVisual3D { Content = new AmbientLight(Colors.White) },
                    new ModelVisual3D { Content = new GeometryModel3D(triangle, new DiffuseMaterial(paint)) },
                },
            };
            scene.Measure(new Size(16, 16));
            scene.Arrange(new Rect(0, 0, 16, 16));
            return scene;
        }

        private static double OnAnotherThread(Func<double> body)
        {
            double answer = 0;
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try { answer = body(); }
                catch (Exception error) { failure = error; }
                finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "the picture was not drawn");
            if (failure != null) ExceptionDispatchInfo.Capture(failure).Throw();
            return answer;
        }
    }
}
