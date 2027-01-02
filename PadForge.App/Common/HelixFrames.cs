using HelixToolkit.Wpf;

namespace PadForge.Common
{
    /// <summary>
    /// Keeps the 3D library from asking WPF for frames. A viewport of the
    /// library puts a handler on
    /// <see cref="System.Windows.Media.CompositionTarget.Rendering"/> when it
    /// loads, for a camera that glides on after the mouse lets go. PadForge
    /// switches that camera off and moves its own, so the handler never had
    /// anything to do. With it WPF still drew a frame at every refresh of the
    /// display, on every page, and went on in the tray once the window had
    /// been open.
    /// <para>The library adds its handlers through a weak event manager, and
    /// WPF keeps one of them for each thread. This one takes its place and
    /// never listens.</para>
    /// </summary>
    internal sealed class HelixFrames : RenderingEventManager
    {
        /// <summary>Called on the view's thread before its viewport loads.</summary>
        public static void Stop()
        {
            if (GetCurrentManager(typeof(RenderingEventManager)) is not HelixFrames)
                SetCurrentManager(typeof(RenderingEventManager), new HelixFrames());
        }

        protected override void StartListening() { }

        protected override void StopListening() { }
    }
}
