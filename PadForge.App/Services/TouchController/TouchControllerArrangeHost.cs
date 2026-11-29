using System;
using PadForge.Common.TouchController;
using PadForge.Engine;
using PadForge.ViewModels;
using PadForge.Views;

namespace PadForge.Services.TouchController
{
    /// <summary>
    /// Arrange on the screen the pad is played on (#599): the service's
    /// arrange host. Each Arrange opens the surface
    /// (<see cref="TouchControllerArrangeWindow"/>) on the request's
    /// display. Done saves the pad through the store and hands back the pad
    /// as the store kept it, Cancel hands back nothing and leaves the pad as
    /// it was, and either one closes the surface. A Done the store would
    /// refuse (a pad with no control) keeps the surface open and says why.
    /// Every call comes on the interface's thread, and so does every done.
    /// </summary>
    public sealed class TouchControllerArrangeHost : ITouchControllerArrangeHost
    {
        private readonly MainViewModel _vm;
        private TouchControllerArrangeWindow _window;
        private Action<TouchControllerPad> _done;

        /// <param name="vm">The view model labels that follow the mapping
        /// are read from, or null to show every label as written.</param>
        public TouchControllerArrangeHost(MainViewModel vm = null)
        {
            _vm = vm;
        }

        public bool IsArranging => _window != null;

        /// <summary>The surface open now, for tests.</summary>
        internal TouchControllerArrangeWindow Window => _window;

        public void Arrange(TouchControllerArrangeRequest request, Action<TouchControllerPad> done)
        {
            if (request?.Pad == null)
            {
                done?.Invoke(null);
                return;
            }
            // One Arrange at a time: a new one ends the one open as a Cancel.
            Cancel();
            var look = request.Look;
            var window = new TouchControllerArrangeWindow(request, pad => LabelsOf(pad, look));
            _window = window;
            _done = done;
            window.DoneAsked += () => Done(window);
            window.CancelAsked += () => End(window, null);
            // Closed by Windows (Alt+F4, the session ending): a Cancel.
            window.Closed += (_, _) => End(window, null);
            try
            {
                window.Open();
                if (!TouchControllerArrangeWindow.OffLimitsForTest) window.Activate();
            }
            catch
            {
                // A surface that could not show arranges nothing. The caller
                // ends the Arrange and hears why.
                _window = null;
                _done = null;
                window.CloseForHost();
                throw;
            }
        }

        public void Cancel()
        {
            if (_window != null) End(_window, null);
        }

        /// <summary>Each control's label as the Labels setting shows it, the
        /// mapping's words when it follows the mapping.</summary>
        private string[] LabelsOf(TouchControllerPad pad, TouchControllerLook look)
        {
            var mode = look?.Labels ?? TouchControllerLabels.AsWritten;
            var following = mode == TouchControllerLabels.FollowMapping && _vm != null
                ? PadMappingLabels.Resolve(pad, TouchControllerDevice.TouchControllerInstanceGuid, _vm)
                : null;
            return PadLabels.For(pad, mode, following);
        }

        /// <summary>Done: the pad saved through the store, then the Arrange
        /// ends with the pad as the store kept it.</summary>
        private void Done(TouchControllerArrangeWindow window)
        {
            if (!ReferenceEquals(window, _window)) return;
            var session = window.Session;
            var pad = session.Result();
            // An empty pad would be a device that can never send anything,
            // and the store keeps none.
            if (pad.Controls.Count == 0)
            {
                session.Say(ArrangeNotice.NeedsControl);
                return;
            }
            string id = TouchControllerPads.Save(pad);
            if (id == null)
            {
                session.Say(ArrangeNotice.NotSaved);
                return;
            }
            End(window, TouchControllerPads.Find(id));
        }

        /// <summary>Ends the Arrange of <paramref name="window"/> once: the
        /// host stops arranging, the surface closes, and done hears the pad
        /// saved or null.</summary>
        private void End(TouchControllerArrangeWindow window, TouchControllerPad saved)
        {
            if (!ReferenceEquals(window, _window)) return;
            _window = null;
            var done = _done;
            _done = null;
            window.CloseForHost();
            done?.Invoke(saved);
        }
    }
}
