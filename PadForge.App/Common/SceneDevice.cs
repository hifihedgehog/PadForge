using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;

namespace PadForge.Common
{
    /// <summary>
    /// Has WPF make its device for 3D scenes in software and keep it until
    /// <see cref="Dispose"/>. A still of a controller
    /// (<see cref="StagePictures"/>) is drawn with it on a thread of its own.
    ///
    /// <para>Without this WPF makes and tests a new device for each still, on
    /// the still's thread (CHw3DSoftwareSurface and
    /// CD3DDeviceLevel1::CheckRenderTargetFormat in its source). While WPF's
    /// drawing thread makes the graphics card's device for a window, each of
    /// the two can hold a lock of Direct3D that the other waits for. Then every
    /// window of PadForge stands still for good. That happened in a test run on
    /// 2026-12-23.</para>
    ///
    /// <para>So WPF's drawing thread makes this device too, for a window that
    /// nobody sees. A scene in the window itself keeps the device. A scene in a
    /// brush goes through a surface in the format of a still, because each
    /// format is tested once. The window is a child of the message window: WPF
    /// draws a child window also while it is hidden, and waits for its drawing
    /// thread when one gets another size (HwndTarget.OnResize).</para>
    /// </summary>
    internal sealed class SceneDevice : IDisposable
    {
        private const int Side = 16;

        private readonly HwndSource _window;
        private readonly DispatcherTimer _soon;

        /// <param name="ready">Called on this thread when the device is there.
        /// By then this thread waits for one picture at most, and not for as
        /// long as WPF takes to make a device.</param>
        public SceneDevice(Action ready)
        {
            _window = HiddenWindow(2 * Side, Side);
            var inBrush = new Border { Width = Side, Height = Side, Background = new VisualBrush(Scene()) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 0.5, 0.5) } };
            _window.RootVisual = new StackPanel { Orientation = Orientation.Horizontal, Children = { Scene(), inBrush } };
            _soon = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.ApplicationIdle, (_, _) =>
            {
                _soon.Stop();
                SetWindowPos(_window.Handle, 0, 0, 0, 2 * Side + 1, Side, SWP_NOMOVE | SWP_NOZORDER | SWP_NOACTIVATE);
                ready();
            }, _window.Dispatcher);
        }

        /// <summary>Lets go of the device, and so of its copies of the models'
        /// textures, tens of megabytes. WPF tells its drawing thread in two
        /// queues that a window is gone, and sends the second one only when a
        /// window is made or gets another size (HwndTarget.CreateUCEResources
        /// and UpdateWindowSettings in its source). While PadForge sits in the
        /// tray that can take hours, so this makes one more window.</summary>
        public void Dispose()
        {
            _soon.Stop();
            _window.Dispose();
            HiddenWindow(1, 1).Dispose();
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
