using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using PadForge.Common.Crosshairs;
using PadForge.Common.CustomPads;
using PadForge.Common.Input;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.Services.TouchController;
using PadForge.ViewModels;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Arrange's host (#599): Done saves through the store and hands back
    /// the pad as the store kept it, Cancel leaves the pad as it was, and
    /// the service's Arrange from the page, from a starter and from the grip
    /// ends with the pad saved and chosen, or with nothing changed. These
    /// write the pads' store, so they run in the Touch Controller's
    /// collection, beside nothing else, with the surface off every monitor
    /// (TouchControllerArrangeWindow.OffLimitsForTest).
    /// </summary>
    [Collection("TouchControllerStatics")]
    public sealed class TouchControllerArrangeHostTests : IDisposable
    {
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly List<ProfileData> _profiles = SettingsManager.Profiles;
        private readonly string _active = SettingsManager.ActiveProfileId;
        private readonly ProfileData _pendingDefault = SettingsManager.PendingDefaultSnapshot;
        private readonly bool[] _created = SettingsManager.SlotCreated;
        private readonly bool[] _enabled = SettingsManager.SlotEnabled;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        // The pads there were, put back after: through CustomPads alone,
        // the one way in and out of the Touch Controller's pads.
        private readonly List<CustomPad> _pads = CustomPads.All();
        private readonly Func<string, Int32Rect> _displays = DisplayBounds.Seam;

        public TouchControllerArrangeHostTests()
        {
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.Profiles = new List<ProfileData>();
            SettingsManager.ActiveProfileId = null;
            SettingsManager.PendingDefaultSnapshot = null;
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            foreach (var pad in CustomPads.All()) CustomPads.Delete(pad.Id);
            DisplayBounds.Seam = name => name == @"\\.\DISPLAY2" ? new Int32Rect(1920, 0, 1080, 1920) : new Int32Rect(0, 0, 1920, 1080);
        }

        public void Dispose()
        {
            SettingsManager.UserSettings = _settings;
            SettingsManager.UserDevices = _devices;
            SettingsManager.Profiles = _profiles;
            SettingsManager.ActiveProfileId = _active;
            SettingsManager.PendingDefaultSnapshot = _pendingDefault;
            SettingsManager.SlotCreated = _created;
            SettingsManager.SlotEnabled = _enabled;
            SettingsManager.SlotMappingSets = _sets;
            foreach (var pad in CustomPads.All()) CustomPads.Delete(pad.Id);
            foreach (var pad in _pads) CustomPads.Save(pad);
            DisplayBounds.Seam = _displays;
        }

        private static void WithApp(Action body)
            => PageRenderDumpPages.WithApp((_, _) => body(), TimeSpan.FromMinutes(2), "the arrange host's test timed out");

        private static void Press(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

        private static Point MiddleOf(PadRect r) => new(r.X + r.W / 2, r.Y + r.H / 2);

        private static void Drag(TouchControllerArrangeWindow window, int control, double dx, double dy)
        {
            var at = MiddleOf(window.Session.RectOf(control));
            window.PointerDown(TouchControllerArrangeWindow.MousePointer, at);
            window.PointerMove(TouchControllerArrangeWindow.MousePointer, new Point(at.X + dx / 2, at.Y + dy / 2));
            window.PointerMove(TouchControllerArrangeWindow.MousePointer, new Point(at.X + dx, at.Y + dy));
            window.PointerUp(TouchControllerArrangeWindow.MousePointer);
        }

        [Fact]
        public void Done_SavesThroughTheStore_AndHandsBackThePadAsTheStoreKeptIt()
            => WithApp(() =>
            {
                var host = new TouchControllerArrangeHost();
                var handed = new List<CustomPad>();
                host.Arrange(new TouchControllerArrangeRequest(CustomPadStarters.Make(CustomPadStarter.Racing, "Rally"),
                    TouchControllerArrangeWindowTests.Display, TouchControllerArrangeWindowTests.Look()), handed.Add);
                TouchControllerArrangeWindowTests.Pump();
                var window = host.Window;
                Drag(window, 0, 240, -80);
                var moved = window.Session.RectOf(0);
                window.NameBox.Text = "Rally Two";
                // The grip moved, a label written and a choice changed are
                // saved with the pad.
                var grip = window.Session.GripRect;
                window.PointerDown(TouchControllerArrangeWindow.MousePointer, MiddleOf(grip));
                window.PointerMove(TouchControllerArrangeWindow.MousePointer, new Point(grip.X + grip.W / 2 - 400, grip.Y + grip.H / 2 + 300));
                window.PointerUp(TouchControllerArrangeWindow.MousePointer);
                var gripMiddle = MiddleOf(window.Session.GripRect);
                int trigger = window.Session.Pad.Widgets.FindIndex(w => w.Kind == CustomPadKinds.Slider);
                window.Session.Pick(trigger);
                window.LabelBox.Text = "Gas";
                window.TriggerPress.IsChecked = true;
                Press(window.DoneButton);
                TouchControllerArrangeWindowTests.Pump();

                var saved = Assert.Single(handed);
                Assert.NotNull(saved.Id);
                Assert.False(host.IsArranging);
                Assert.False(window.IsVisible);
                var kept = CustomPads.Find(saved.Id);
                Assert.NotNull(kept);
                Assert.Equal("Rally Two", kept.Name);
                Assert.Equal(kept.Widgets.Count, saved.Widgets.Count);
                Assert.Single(CustomPads.All());
                // The control is where it was put, to the store's four places.
                Assert.Equal(Math.Round(moved.X / 1920, 4), kept.Widgets[0].X, 4);
                Assert.Equal(Math.Round(moved.Y / 1080, 4), kept.Widgets[0].Y, 4);
                // The upright arrangement the starter brought is kept too.
                Assert.True(kept.Aspect2 > 0 && kept.Widgets.All(w => w.HasSecond));
                Assert.True(kept.Grip.HasFirst);
                Assert.Equal(Math.Round(gripMiddle.X / 1920, 4), kept.Grip.X, 3);
                Assert.Equal(Math.Round(gripMiddle.Y / 1080, 4), kept.Grip.Y, 3);
                Assert.Equal("Gas", kept.Widgets[trigger].Label);
                Assert.Equal(CustomPadWidget.TriggerPress, kept.Widgets[trigger].TriggerStyle);
                // Placed again from the store, the pad is drawn as it was left.
                var again = PadPlacement.Place(PadPlacement.Read(kept), 1920, 1080);
                Assert.True(again.Own);
                Assert.True(Math.Abs(moved.X - again.Rects[0].X) < 0.5);
            });

        [Fact]
        public void Cancel_LeavesThePadAsItWas()
            => WithApp(() =>
            {
                string id = CustomPads.Save(CustomPadStarters.Make(CustomPadStarter.FullGamepad, "Kept"));
                var before = CustomPads.Find(id);
                var host = new TouchControllerArrangeHost();
                var handed = new List<CustomPad>();
                host.Arrange(new TouchControllerArrangeRequest(before.Clone(), TouchControllerArrangeWindowTests.Display,
                    TouchControllerArrangeWindowTests.Look()), handed.Add);
                TouchControllerArrangeWindowTests.Pump();
                var window = host.Window;
                Drag(window, 3, 300, 0);
                window.Session.Pick(1);
                window.Session.Remove();
                window.NameBox.Text = "Changed";
                Press(window.CancelButton);
                TouchControllerArrangeWindowTests.Pump();
                Assert.Equal(new CustomPad[] { null }, handed);
                var after = CustomPads.Find(id);
                Assert.Equal(before.Name, after.Name);
                Assert.Equal(before.Widgets.Count, after.Widgets.Count);
                for (int i = 0; i < before.Widgets.Count; i++)
                {
                    Assert.Equal(before.Widgets[i].X, after.Widgets[i].X);
                    Assert.Equal(before.Widgets[i].Y, after.Widgets[i].Y);
                }
            });

        [Fact]
        public void TheSurface_OpensOnTheRequestsDisplay_AndANewArrangeEndsTheOldOne()
            => WithApp(() =>
            {
                var host = new TouchControllerArrangeHost();
                var first = new List<CustomPad>();
                host.Arrange(new TouchControllerArrangeRequest(CustomPadStarters.Make(CustomPadStarter.TouchArea),
                    TouchControllerService.DisplayOf(@"\\.\DISPLAY2"), TouchControllerArrangeWindowTests.Look()), first.Add);
                TouchControllerArrangeWindowTests.Pump();
                var one = host.Window;
                // Held upright, the upright arrangement is edited.
                Assert.Equal(1080.0, one.Session.Width);
                Assert.Equal(1920.0, one.Session.Height);
                Assert.Equal(PadPlacement.Upright, one.Session.Shown.Face);
                var second = new List<CustomPad>();
                host.Arrange(new TouchControllerArrangeRequest(CustomPadStarters.Make(CustomPadStarter.Racing),
                    TouchControllerArrangeWindowTests.Display, TouchControllerArrangeWindowTests.Look()), second.Add);
                Assert.Equal(new CustomPad[] { null }, first);
                Assert.False(one.IsVisible);
                Assert.NotSame(one, host.Window);
                host.Cancel();
                Assert.Equal(new CustomPad[] { null }, second);
                // No request, nothing arranged.
                var none = new List<CustomPad>();
                host.Arrange(null, none.Add);
                Assert.Equal(new CustomPad[] { null }, none);
                Assert.False(host.IsArranging);
            });

        [Fact]
        public void TheService_ANewPadSavedOnDone_IsThePadThatShows_AndAnEngineStopCancels()
            => WithApp(() =>
            {
                var vm = new MainViewModel();
                var service = new TouchControllerService(vm, Dispatcher.CurrentDispatcher);
                var host = new TouchControllerArrangeHost(vm);
                service.ArrangeHost = host;
                vm.Dashboard.TouchControllerNewSticks = TouchControllerNewStick.Fixed;
                service.Flush();

                service.ArrangeNewPad(CustomPadStarter.FullGamepad);
                Assert.True(host.IsArranging);
                Assert.True(service.Status.Arranging);
                var window = host.Window;
                // New Sticks reached the starter and Arrange's own Add.
                Assert.All(window.Session.Pad.Widgets.Where(w => w.Kind == CustomPadKinds.Stick),
                    w => Assert.Equal(CustomPadWidget.StickFixed, w.Choices.StickMode));
                window.Session.Add(CustomPadKinds.Stick, 3);
                Assert.Equal(CustomPadWidget.StickFixed, window.Session.Pad.Widgets[^1].Choices.StickMode);
                Press(window.DoneButton);
                TouchControllerArrangeWindowTests.Pump();
                service.Flush();
                Assert.False(service.Status.Arranging);
                string id = vm.Dashboard.TouchControllerPadId;
                var saved = CustomPads.Find(id);
                Assert.NotNull(saved);
                Assert.Equal(CustomPadStarters.NameOf(CustomPadStarter.FullGamepad), saved.Name);

                // From the page's row: the pad that shows stays chosen.
                string other = CustomPads.Save(CustomPadStarters.Make(CustomPadStarter.Racing, "Other"));
                service.ArrangePad(other);
                Assert.True(host.IsArranging);
                Press(host.Window.DoneButton);
                TouchControllerArrangeWindowTests.Pump();
                service.Flush();
                Assert.Equal(id, vm.Dashboard.TouchControllerPadId);

                // From the grip, and the engine stopping ends it as a Cancel.
                service.Arrange();
                TouchControllerArrangeWindowTests.Pump();
                Assert.True(host.IsArranging);
                var open = host.Window;
                open.Session.Pick(0);
                open.Session.Remove();
                service.EngineStopped();
                TouchControllerArrangeWindowTests.Pump();
                Assert.False(host.IsArranging);
                Assert.False(service.Status.Arranging);
                Assert.Equal(saved.Widgets.Count, CustomPads.Find(id).Widgets.Count);
                service.Dispose();
            });
    }
}
