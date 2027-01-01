using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using PadForge.Common;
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
        /// <summary>While it is there, the first 3D picture on another thread
        /// takes less than a millisecond. One that makes and tests a device
        /// takes 25 and more. The shortest of ten counts, because the PC may be
        /// busy.</summary>
        [Fact]
        public void APictureMakesNoDeviceOfItsOwn() => RunSta(dispatcher =>
        {
            double shortest = double.MaxValue;
            for (int i = 0; i < 10; i++)
            {
                bool ready = false;
                using var device = new SceneDevice(() => ready = true);
                PumpUntil(dispatcher, () => ready);
                shortest = Math.Min(shortest, OnAnotherThread(() => FirstPicture(Brushes.Red)));
            }
            Assert.True(shortest < 10, $"the first picture took {shortest:0.0} ms");
        });

        /// <summary>The service has it from before the first still until after
        /// the last, and not longer.</summary>
        [Fact]
        public void TheServiceHasItFromTheFirstStillToTheLast() => RunSta(dispatcher =>
        {
            var draw = StagePictures.DrawStill;
            try
            {
                StagePictures.ForgetStills();
                using var service = new InputService(new MainViewModel());
                var drawn = new List<(string Family, SceneDevice With)>();
                StagePictures.DrawStill = (family, _) =>
                {
                    drawn.Add((family, Get<SceneDevice>(service, "_scenes")));
                    return null;
                };
                Call(service, "WantStill", "One", "A");
                Call(service, "WantStill", "Two", "A");
                PumpUntil(dispatcher, () => drawn.Count == 2 && Get<SceneDevice>(service, "_scenes") == null);
                Assert.Equal(new[] { "One", "Two" }, drawn.Select(d => d.Family));
                Assert.NotNull(drawn[0].With);
                Assert.Same(drawn[0].With, drawn[1].With);

                // One that is wanted later gets a new one.
                Call(service, "WantStill", "Three", "A");
                PumpUntil(dispatcher, () => drawn.Count == 3 && Get<SceneDevice>(service, "_scenes") == null);
                Assert.NotNull(drawn[2].With);
                Assert.NotSame(drawn[0].With, drawn[2].With);
            }
            finally
            {
                StagePictures.DrawStill = draw;
                StagePictures.ForgetStills();
            }
        });

        /// <summary>A shell that was picked and left again before its turn
        /// is not drawn, and the device made for it goes.</summary>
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
                PumpUntil(dispatcher, () => drawn.Count > 0 && Get<SceneDevice>(service, "_scenes") == null);
                Assert.Equal(new[] { "A" }, drawn);

                Call(service, "WantStill", "DS4", "file:left");
                PumpUntil(dispatcher, () => Get<SceneDevice>(service, "_scenes") != null);
                service.RefreshPictures();
                PumpUntil(dispatcher, () => Get<SceneDevice>(service, "_scenes") == null);
                Assert.Equal(new[] { "A" }, drawn);

                // The next one is drawn as ever.
                Call(service, "WantStill", "Two", "B");
                PumpUntil(dispatcher, () => drawn.Count == 2 && Get<SceneDevice>(service, "_scenes") == null);
                Assert.Equal(new[] { "A", "B" }, drawn);
            }
            finally
            {
                StagePictures.DrawStill = draw;
                StagePictures.ForgetStills();
            }
        });

        /// <summary>The device goes with the last still, and so do its copies of
        /// the textures, although no window is made or gets another size
        /// afterwards. The texture is 4 MB of one color, so that the copy can be
        /// found by its first pixels. The texture itself stays, as it does while a
        /// card shows the model moving.</summary>
        [Fact]
        public void TheDeviceGoesWithTheLastStill() => RunSta(dispatcher =>
        {
            const uint color = 0xFFE95A3C;
            var pixels = new uint[1024 * 1024];
            Array.Fill(pixels, color);
            var texture = new ImageBrush(BitmapSource.Create(1024, 1024, 96, 96, PixelFormats.Bgra32, null, pixels, 1024 * 4));
            texture.Freeze();

            bool ready = false;
            var device = new SceneDevice(() => ready = true);
            PumpUntil(dispatcher, () => ready);
            OnAnotherThread(() => FirstPicture(texture));
            Assert.True(CopiesOf(color) > 0, "the device has no copy of the texture");

            device.Dispose();
            PumpUntil(dispatcher, () => CopiesOf(color) == 0);
            GC.KeepAlive(texture);
        });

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
            var flat = new RenderTargetBitmap(16, 16, 96, 96, PixelFormats.Pbgra32);
            flat.Render(new Border { Width = 16, Height = 16 });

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
            var picture = new RenderTargetBitmap(16, 16, 96, 96, PixelFormats.Pbgra32);
            long from = Stopwatch.GetTimestamp();
            picture.Render(scene);
            double took = Stopwatch.GetElapsedTime(from).TotalMilliseconds;
            var pixel = new byte[4];
            picture.CopyPixels(new Int32Rect(8, 8, 1, 1), pixel, 4, 0);
            Assert.True(pixel[2] > 200, "the scene is not in the picture");
            return took;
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
