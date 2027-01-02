using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;

namespace PadForge.Common
{
    /// <summary>
    /// WPF's device for 3D scenes in software, for the thread that makes this
    /// and until <see cref="Dispose"/>. Every picture of a controller's model is
    /// drawn with it (<see cref="Draw"/>): a card's still
    /// (<see cref="StagePictures"/>) and the colorway list's
    /// (<see cref="ColorwayPictures"/>).
    ///
    /// <para>Without this WPF makes and tests a device on the thread that draws
    /// the picture (CHw3DSoftwareSurface and
    /// CD3DDeviceLevel1::CheckRenderTargetFormat in its source). While WPF's
    /// drawing thread makes the graphics card's device or a window's buffers,
    /// each of the two can hold a lock of Direct3D that the other waits for.
    /// Then every window of PadForge stands still for good. That happened in
    /// test runs on 2026-12-23 and 2027-01-01.</para>
    ///
    /// <para>So WPF's drawing thread makes this device too, for a window that
    /// nobody sees. A scene in the window itself keeps the device. A scene in a
    /// brush goes through a surface in the format of a picture, because each
    /// format is tested once. The window is a child of the message window: WPF
    /// draws a child window also while it is hidden, and waits for its drawing
    /// thread when one gets another size (HwndTarget.OnResize).</para>
    ///
    /// <para>The window belongs to the thread that draws the pictures. Until
    /// 2027-01-01 it belonged to the thread that asked for a still, and went
    /// with that thread while the still was being drawn.</para>
    /// </summary>
    internal sealed class SceneDevice : IDisposable
    {
        private const int Side = 16;

        [ThreadStatic] private static SceneDevice t_open;

        private HwndSource _window;

        /// <summary>Waits until WPF has made the device, some 30 ms.</summary>
        public SceneDevice()
        {
            Renew();
            t_open = this;
        }

        /// <summary>Whether this thread has the device now.</summary>
        internal static bool IsOpenHere => t_open != null;

        /// <summary>The device for a thread of PadForge's own, where an
        /// exception would end the program. Null when it cannot be made, and
        /// <see cref="Draw"/> tries again then.</summary>
        internal static SceneDevice Open()
        {
            try
            {
                return new SceneDevice();
            }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine("[SceneDevice] " + error.Message);
                return null;
            }
        }

        /// <summary>Draws a visual with a 3D scene in it, with this thread's
        /// device or with one made for the one picture. The bitmap is
        /// frozen.</summary>
        internal static RenderTargetBitmap Draw(Visual scene, int width, int height)
        {
            if (t_open is not { } device)
            {
                using (new SceneDevice()) return Draw(scene, width, height);
            }
            for (int tries = 1; ; tries++)
            {
                try
                {
                    device.Renew();
                    var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(scene);
                    bitmap.Freeze();
                    return bitmap;
                }
                catch (Exception error) when (tries < 5)
                {
                    // A change of the display voids the device, also while a
                    // picture is drawn (CD3DDeviceManager::HandleDisplayChange).
                    System.Diagnostics.Debug.WriteLine("[SceneDevice] drawn once more: " + error.Message);
                    Thread.Sleep(50);
                }
            }
        }

        /// <summary>Has WPF's drawing thread draw a new hidden window, before
        /// each picture. A change of the display takes the device from every
        /// window, and after it WPF may wait for WM_PAINT to draw one again
        /// (CSlaveHWndRenderTarget::SetScreenAccessDenied), which a hidden window
        /// never gets. The window before it goes last, so that the device
        /// stays.</summary>
        private void Renew()
        {
            var before = _window;
            _window = HiddenWindow(2 * Side, Side);
            var inBrush = new Border { Width = Side, Height = Side, Background = new VisualBrush(Scene()) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 0.5, 0.5) } };
            _window.RootVisual = new StackPanel { Orientation = Orientation.Horizontal, Children = { Scene(), inBrush } };
            DrawNow(_window, 2 * Side + 1, Side);
            before?.Dispose();
        }

        /// <summary>Lets go of the device, and so of its copies of the models'
        /// textures, tens of megabytes. WPF tells its drawing thread in two
        /// queues that a window is gone. It sends the one when this thread draws
        /// again and the other when a window is made or gets another size
        /// (MediaContext.Render, HwndTarget.CreateUCEResources and
        /// UpdateWindowSettings in its source). Neither may come: PadForge can
        /// sit in the tray for hours, and a thread can end. So this makes one
        /// more window and draws it, which sends both and waits until WPF's
        /// drawing thread has done them. Where Windows can make no more windows
        /// the device goes later: an exception here would end the program, as in
        /// <see cref="Open"/>.</summary>
        public void Dispose()
        {
            t_open = null;
            _window.Dispose();
            try
            {
                using var last = HiddenWindow(1, 1);
                DrawNow(last, 2, 1);
            }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine("[SceneDevice] " + error.Message);
            }
        }

        private static HwndSource HiddenWindow(int width, int height)
        {
            var window = new HwndSource(new HwndSourceParameters("PadForge scenes")
            {
                ParentWindow = HWND_MESSAGE,
                WindowStyle = WS_CHILD,
                Width = width,
                Height = height,
            });
            window.CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
            return window;
        }

        /// <summary>Gives a hidden window another size. WPF's drawing thread
        /// draws it then, and this waits until it has.</summary>
        private static void DrawNow(HwndSource window, int width, int height)
            => SetWindowPos(window.Handle, 0, 0, 0, width, height, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);

        private static Viewport3D Scene()
        {
            var triangle = new MeshGeometry3D { Positions = { new Point3D(-1, -1, 0), new Point3D(1, -1, 0), new Point3D(0, 1, 0) } };
            return new Viewport3D
            {
                Width = Side,
                Height = Side,
                Camera = new OrthographicCamera(new Point3D(0, 0, 4), new Vector3D(0, 0, -1), new Vector3D(0, 1, 0), 2),
                Children = { new ModelVisual3D { Content = new GeometryModel3D(triangle, new DiffuseMaterial(Brushes.Red)) } },
            };
        }

        private const nint HWND_MESSAGE = -3;
        private const int WS_CHILD = 0x40000000;
        private const uint SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    }
}
