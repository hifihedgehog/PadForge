using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using PadForge.Common.Crosshairs;
using PadForge.Common.TouchController;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services;
using PadForge.Services.TouchController;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Runs beside no other collection. The Touch Controller's service,
    /// settings and macro tests replace the settings every class of the
    /// SettingsManagerStatics collection reads (the device and setting lists,
    /// the slot arrays, the profiles) and fill the Touch Controller's pads
    /// (TouchControllerPads), which any class's load of the app settings puts in
    /// place. The InputService the macro tests
    /// build reaches HidHideController's statics when it is disposed, as
    /// AudioProfileLifecycle's does. DisableParallelization keeps them from
    /// all of those: xunit runs such a collection after the parallel ones
    /// have ended, and its classes one at a time.
    /// </summary>
    [CollectionDefinition("TouchControllerStatics", DisableParallelization = true)]
    public sealed class TouchControllerStaticsCollection { }

    /// <summary>The collection above keeps the Touch Controller's classes
    /// from the statics they share. A change that drops the setting, or moves
    /// a class to a collection others run beside, fails here.</summary>
    public sealed class TouchControllerStaticsIsolationTests
    {
        [Fact]
        public void TheClassesRunInACollectionNoOtherRunsBeside()
        {
            foreach (var type in new[] { typeof(TouchControllerServiceTests), typeof(TouchControllerMacroTests), typeof(TouchControllerSettingsTests),
                typeof(TouchControllerPadStoreTests), typeof(TouchControllerPageStoreTests), typeof(TouchControllerArrangeHostTests) })
                Assert.Equal("TouchControllerStatics", Assert.Single(type.GetCustomAttributesData(),
                    data => data.AttributeType == typeof(CollectionAttribute)).ConstructorArguments[0].Value);
            Assert.True(typeof(TouchControllerStaticsCollection).GetCustomAttribute<CollectionDefinitionAttribute>()!.DisableParallelization);
        }
    }

    /// <summary>
    /// The Touch Controller's service (#599): every trigger comes to one
    /// refresh that reads everything as it stands, the overlay host shows,
    /// updates and takes down as the state says, every control is let go
    /// across every change of pad, display, hide, engine or closing, and the
    /// status says why nothing shows.
    /// </summary>
    [Collection("TouchControllerStatics")]
    public sealed class TouchControllerServiceTests : IDisposable
    {
        private readonly SettingsCollection _settings = SettingsManager.UserSettings;
        private readonly DeviceCollection _devices = SettingsManager.UserDevices;
        private readonly List<ProfileData> _profiles = SettingsManager.Profiles;
        private readonly string _active = SettingsManager.ActiveProfileId;
        private readonly ProfileData _pendingDefault = SettingsManager.PendingDefaultSnapshot;
        private readonly bool[] _created = SettingsManager.SlotCreated;
        private readonly bool[] _enabled = SettingsManager.SlotEnabled;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private readonly TouchControllerPadData[] _pads = TouchControllerPads.Saved();
        private readonly Func<string, Int32Rect> _displays = DisplayBounds.Seam;

        public TouchControllerServiceTests()
        {
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.Profiles = new List<ProfileData>();
            SettingsManager.ActiveProfileId = null;
            SettingsManager.PendingDefaultSnapshot = null;
            SettingsManager.SlotCreated = new bool[InputManager.MaxPads];
            SettingsManager.SlotEnabled = new bool[InputManager.MaxPads];
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            TouchControllerPads.Load(null);
            DisplayBounds.Seam = name => name == @"\\.\DISPLAY2" ? new Int32Rect(1920, 0, 1280, 800) : new Int32Rect(0, 0, 1920, 1080);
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
            TouchControllerPads.Load(_pads);
            DisplayBounds.Seam = _displays;
        }

        /// <summary>What the service asked of its overlay host, in order.</summary>
        private sealed class RecordingHost : ITouchControllerOverlayHost
        {
            public readonly List<string> Calls = new();
            public TouchControllerShow Last;
            public ITouchControllerCommands Commands;
            public void Attach(ITouchControllerCommands commands) { Commands = commands; Calls.Add("attach"); }
            public void Show(TouchControllerShow show) { Last = show; Calls.Add("show"); }
            public void Update(TouchControllerShow show) { Last = show; Calls.Add("update"); }
            public int TakeDownThread;
            public void TakeDown() { Calls.Add("down"); TakeDownThread = Environment.CurrentManagedThreadId; }
        }

        private sealed class RecordingArrange : ITouchControllerArrangeHost
        {
            public TouchControllerArrangeRequest Request;
            public Action<TouchControllerPad> Done;
            public bool Canceled;
            public void Arrange(TouchControllerArrangeRequest request, Action<TouchControllerPad> done) { Request = request; Done = done; }
            public void Cancel() { Canceled = true; Done?.Invoke(null); }
            public bool IsArranging => Done != null;
        }

        private static void OnSta(Action body)
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try { body(); }
                catch (Exception e) { failure = e; }
                finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "the run timed out");
            if (failure != null) throw new Exception(failure.Message, failure);
        }

        /// <summary>Runs what waits on this thread's dispatcher.</summary>
        private static void Pump()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        private static void PumpUntil(Func<bool> done)
        {
            var until = DateTime.UtcNow.AddSeconds(20);
            while (!done())
            {
                Assert.True(DateTime.UtcNow < until, "the wait timed out");
                Pump();
                Thread.Sleep(1);
            }
        }

        private static string Save(TouchControllerStarter starter, string name)
            => TouchControllerPads.Save(TouchControllerStarters.Make(starter, name));

        private static (MainViewModel Vm, TouchControllerService Service, RecordingHost Host) Arrange()
        {
            var vm = new MainViewModel();
            var service = new TouchControllerService(vm, Dispatcher.CurrentDispatcher);
            var host = new RecordingHost();
            service.OverlayHost = host;
            service.Flush();
            host.Calls.Clear();
            return (vm, service, host);
        }

        [Fact]
        public void TheStatusSaysWhyNothingShows()
            => OnSta(() =>
            {
                var (vm, service, host) = Arrange();
                var engine = new InputManager();
                Assert.Equal(TouchControllerAbsence.Off, service.Status.Absence);
                vm.Dashboard.EnableTouchController = true;
                service.Flush();
                Assert.Equal(TouchControllerAbsence.NoPadChosen, service.Status.Absence);
                vm.Dashboard.TouchControllerPadId = "nothere";
                service.Flush();
                Assert.Equal(TouchControllerAbsence.PadMissing, service.Status.Absence);
                string id = Save(TouchControllerStarter.Racing, "Rally");
                vm.Dashboard.TouchControllerPadId = id;
                service.Flush();
                Assert.Equal(TouchControllerAbsence.EngineStopped, service.Status.Absence);
                Assert.Empty(host.Calls);
                service.EngineStarted(engine);
                service.Flush();
                Assert.Equal(TouchControllerAbsence.None, service.Status.Absence);
                Assert.True(service.Status.Showing);
                Assert.Equal("Rally", service.Status.PadName);
                Assert.Equal(new[] { "show" }, host.Calls);
                service.ReportExclusiveFullScreen(host.Last.Version, true);
                Assert.Equal(TouchControllerAbsence.ExclusiveFullScreen, service.Status.Absence);
                Assert.True(service.Status.Showing);
                Assert.DoesNotContain("down", host.Calls);
                service.ReportExclusiveFullScreen(host.Last.Version, false);
                Assert.Equal(TouchControllerAbsence.None, service.Status.Absence);
                service.EngineStopped();
                Assert.Equal(TouchControllerAbsence.EngineStopped, service.Status.Absence);
                Assert.Equal("down", host.Calls[^1]);
                service.Dispose();
                engine.ReleaseTouchControllerDevices();
            });

        /// <summary>A profile switch and a settings load write the store and
        /// both profile settings one after another: one refresh takes them
        /// all, and shows the new pad once.</summary>
        [Fact]
        public void ManyChangesInOneGo_AreOneRefresh()
            => OnSta(() =>
            {
                var (vm, service, host) = Arrange();
                var engine = new InputManager();
                service.EngineStarted(engine);
                string a = Save(TouchControllerStarter.FullGamepad, "Alpha");
                string b = Save(TouchControllerStarter.TouchArea, "Bravo");
                service.Flush();
                host.Calls.Clear();
                int statuses = 0;
                service.StatusChanged += (_, _) => statuses++;
                vm.Dashboard.TouchControllerPadId = a;
                vm.Dashboard.EnableTouchController = true;
                vm.Dashboard.TouchControllerOpacity = 0.4;
                service.Flush();
                Assert.Equal(new[] { "show" }, host.Calls);
                Assert.Equal(1, statuses);
                Assert.Equal("Alpha", host.Last.Pad.Name);
                Assert.Equal(0.4, host.Last.Look.Opacity);

                // A profile applied: the store reloaded, then the switch and
                // the pad set. The old pad is never shown against the new
                // store.
                host.Calls.Clear();
                TouchControllerPads.Load(TouchControllerPads.Saved());
                vm.Dashboard.EnableTouchController = true;
                vm.Dashboard.TouchControllerPadId = b;
                service.Flush();
                Assert.Equal(new[] { "show" }, host.Calls);
                Assert.Equal("Bravo", host.Last.Pad.Name);
                Assert.True(service.Device.HasTouchpad);
                service.Dispose();
                engine.ReleaseTouchControllerDevices();
            });

        /// <summary>The pad shows placed on its display: the scene's
        /// rectangles are the twin's for the display's size at the Size set,
        /// with the labels the setting gives and the look as set.</summary>
        [Fact]
        public void ThePadShowsPlacedOnItsDisplay_WithItsLabelsAndLook()
            => OnSta(() =>
            {
                var (vm, service, host) = Arrange();
                var engine = new InputManager();
                service.EngineStarted(engine);
                string id = Save(TouchControllerStarter.FullGamepad, "Main");
                var d = vm.Dashboard;
                d.TouchControllerPadId = id;
                d.TouchControllerDisplay = @"\\.\DISPLAY2";
                d.TouchControllerSize = 1.25;
                d.EnableTouchController = true;
                service.Flush();
                var show = host.Last;
                Assert.Equal(new TouchControllerDisplay(@"\\.\DISPLAY2", 1920, 0, 1280, 800), show.Display);
                var expected = PadPlacement.Place(PadPlacement.Read(TouchControllerPads.Find(id)), 1280, 800, 1.25);
                Assert.Equal(expected.Rects, show.Scene.Placement.Rects);
                Assert.Equal(PadLabels.For(TouchControllerPads.Find(id), TouchControllerLabels.AsWritten), show.Scene.Labels);
                Assert.Same(service.Device, show.Device);
                Assert.Equal(1.25, show.Look.Size);
                Assert.False(show.HiddenToGrip);

                // No labels: a new scene, the same pad, so an update.
                host.Calls.Clear();
                d.TouchControllerLabels = TouchControllerLabels.None;
                service.Flush();
                Assert.Equal(new[] { "update" }, host.Calls);
                Assert.All(host.Last.Scene.Labels, Assert.Null);
                // A refresh that changes nothing draws nothing.
                service.MappingMayHaveChanged();
                service.RequestRefresh();
                service.Flush();
                Assert.Equal(new[] { "update" }, host.Calls);
                // Another display: shown again there, everything let go.
                service.Device.SetButton(0, true);
                Assert.True(service.Device.PublishedForTest.Buttons[0]);
                d.TouchControllerDisplay = "";
                service.Flush();
                Assert.Equal("show", host.Calls[^1]);
                Assert.Equal(1920, host.Last.Display.Width);
                Assert.False(service.Device.PublishedForTest.Buttons[0]);
                service.Dispose();
                engine.ReleaseTouchControllerDevices();
            });

        /// <summary>The device is on the device list while a pad shows,
        /// with that pad's surface, and leaves it when the Touch Controller
        /// turns off, its pad goes, or the engine stops.</summary>
        [Fact]
        public void TheDeviceIsListedWhileAPadShows()
            => OnSta(() =>
            {
                var (vm, service, host) = Arrange();
                var engine = new InputManager();
                service.EngineStarted(engine);
                string id = Save(TouchControllerStarter.Racing, "Drive");
                vm.Dashboard.TouchControllerPadId = id;
                vm.Dashboard.EnableTouchController = true;
                service.Flush();
                var row = Assert.Single(SettingsManager.UserDevices.Items);
                Assert.True(row.IsOnline);
                Assert.Equal(new[] { 0, 1, 2, 5 }, row.CapAxisIndices);

                // Pressed, then off: let go and offline, the row kept.
                service.Device.SetButton(0, true);
                Assert.True(service.Device.PublishedForTest.Buttons[0]);
                vm.Dashboard.EnableTouchController = false;
                service.Flush();
                Assert.False(row.IsOnline);
                Assert.False(service.Device.PublishedForTest.Buttons[0]);
                Assert.Equal("down", host.Calls[^1]);
                vm.Dashboard.EnableTouchController = true;
                service.Flush();
                Assert.True(row.IsOnline);

                // The pad removed from the store.
                TouchControllerPads.Delete(id);
                service.Flush();
                Assert.Equal(TouchControllerAbsence.PadMissing, service.Status.Absence);
                Assert.False(row.IsOnline);
                service.Dispose();
                engine.ReleaseTouchControllerDevices();
            });

        /// <summary>The grip: Hide leaves the grip dimmed with every control
        /// let go, a tap shows the pad again, holding hides it while held,
        /// Switch Pad steps through the pads, and a display change places
        /// the pad again with nothing held.</summary>
        [Fact]
        public void TheGripsCommands_HideShowHoldSwitchAndReplace()
            => OnSta(() =>
            {
                var (vm, service, host) = Arrange();
                var engine = new InputManager();
                service.EngineStarted(engine);
                string a = Save(TouchControllerStarter.FullGamepad, "A pad");
                string b = Save(TouchControllerStarter.Racing, "B pad");
                vm.Dashboard.TouchControllerPadId = a;
                vm.Dashboard.EnableTouchController = true;
                service.Flush();
                Assert.Same(service, host.Commands);
                service.Device.SetButton(0, true);
                Assert.True(service.Device.PublishedForTest.Buttons[0]);
                host.Commands.HideToGrip();
                Assert.True(host.Last.HiddenToGrip);
                Assert.True(service.Status.HiddenToGrip);
                Assert.False(service.Status.Showing);
                Assert.False(service.Device.PublishedForTest.Buttons[0]);
                host.Commands.ShowFromGrip();
                Assert.False(host.Last.HiddenToGrip);
                host.Commands.HoldHidden(host.Last.Version, true);
                Assert.True(host.Last.HiddenToGrip);
                host.Commands.HoldHidden(host.Last.Version, false);
                Assert.False(host.Last.HiddenToGrip);

                host.Commands.SwitchPad(1);
                service.Flush();
                Assert.Equal(b, vm.Dashboard.TouchControllerPadId);
                Assert.Equal("B pad", host.Last.Pad.Name);
                host.Commands.SwitchPad(-1);
                service.Flush();
                Assert.Equal(a, vm.Dashboard.TouchControllerPadId);

                host.Calls.Clear();
                service.Device.SetButton(1, true);
                Assert.True(service.Device.PublishedForTest.Buttons[1]);
                host.Commands.ReportDisplayChanged();
                service.Flush();
                Assert.Empty(host.Calls);
                Assert.True(service.Device.PublishedForTest.Buttons[1]);
                DisplayBounds.Seam = name => new Int32Rect(0, 0, 1280, 720);
                host.Commands.ReportDisplayChanged();
                Assert.Equal(new[] { "show" }, host.Calls);
                Assert.Equal(1280, host.Last.Display.Width);
                Assert.False(service.Device.PublishedForTest.Buttons[1]);
                service.Dispose();
                engine.ReleaseTouchControllerDevices();
            });

        /// <summary>A profile switch lets every control go on the thread
        /// that made it, and the next refresh shows the pad again in place of
        /// what showed, the same pad or another.</summary>
        [Fact]
        public void AProfileSwitch_LetsEveryControlGo_AndShowsThePadAgain()
            => OnSta(() =>
            {
                var (vm, service, host) = Arrange();
                var engine = new InputManager();
                service.EngineStarted(engine);
                string id = Save(TouchControllerStarter.FullGamepad, "Same");
                vm.Dashboard.TouchControllerPadId = id;
                vm.Dashboard.EnableTouchController = true;
                service.Flush();
                host.Calls.Clear();
                service.Device.SetButton(0, true);
                Assert.True(service.Device.PublishedForTest.Buttons[0]);
                SettingsManager.ActiveProfileId = "another";
                Assert.False(service.Device.PublishedForTest.Buttons[0]);
                service.Flush();
                Assert.Equal(new[] { "show" }, host.Calls);
                // The refresh after it is an ordinary one.
                service.RequestRefresh();
                service.Flush();
                Assert.Equal(new[] { "show" }, host.Calls);
                service.Dispose();
                engine.ReleaseTouchControllerDevices();
            });

        /// <summary>The grip's hold and a report of a game in exclusive full
        /// screen belong to the windows: both end when the windows come down
        /// and when a new pad's windows show, and one that arrives while none
        /// is up is dropped.</summary>
        [Fact]
        public void TheGripsHoldAndTheCoverReport_EndWithTheWindows()
            => OnSta(() =>
            {
                var (vm, service, host) = Arrange();
                var engine = new InputManager();
                service.EngineStarted(engine);
                string a = Save(TouchControllerStarter.FullGamepad, "A");
                vm.Dashboard.TouchControllerPadId = a;
                vm.Dashboard.EnableTouchController = true;
                service.Flush();
                int first = host.Last.Version;
                service.HoldHidden(first, true);
                service.ReportExclusiveFullScreen(first, true);
                Assert.True(host.Last.HiddenToGrip);
                Assert.Equal(TouchControllerAbsence.ExclusiveFullScreen, service.Status.Absence);

                vm.Dashboard.EnableTouchController = false;
                service.Flush();
                Assert.Equal("down", host.Calls[^1]);
                service.HoldHidden(first, true);
                service.ReportExclusiveFullScreen(first, true);
                vm.Dashboard.EnableTouchController = true;
                service.Flush();
                Assert.Equal("show", host.Calls[^1]);
                Assert.False(host.Last.HiddenToGrip);
                Assert.Equal(TouchControllerAbsence.None, service.Status.Absence);

                // Windows a Show replaced send nothing that counts.
                Assert.NotEqual(first, host.Last.Version);
                service.HoldHidden(first, true);
                service.ReportExclusiveFullScreen(first, true);
                Assert.False(host.Last.HiddenToGrip);
                Assert.Equal(TouchControllerAbsence.None, service.Status.Absence);
                int second = host.Last.Version;
                service.HoldHidden(second, true);
                service.ReportExclusiveFullScreen(second, true);
                Assert.True(host.Last.HiddenToGrip);
                string b = Save(TouchControllerStarter.Racing, "B");
                vm.Dashboard.TouchControllerPadId = b;
                service.Flush();
                Assert.Equal("show", host.Calls[^1]);
                Assert.Equal("B", host.Last.Pad.Name);
                Assert.False(host.Last.HiddenToGrip);
                Assert.Equal(TouchControllerAbsence.None, service.Status.Absence);
                service.Dispose();
                engine.ReleaseTouchControllerDevices();
            });

        /// <summary>Touch Controller While Held's hold ends with the engine
        /// that beat it: a start after a stop shows nothing the switch does
        /// not.</summary>
        [Fact]
        public void WhileHeld_EndsWithTheEngine()
            => OnSta(() =>
            {
                var (vm, service, host) = Arrange();
                var engine = new InputManager();
                service.EngineStarted(engine);
                string id = Save(TouchControllerStarter.Racing, "Held");
                vm.Dashboard.TouchControllerPadId = id;
                service.SetWhileHeld(true);
                service.Flush();
                Assert.True(service.Status.Showing);
                service.EngineStopped();
                Assert.False(service.WhileHeld);
                engine.ReleaseTouchControllerDevices();
                var next = new InputManager();
                service.EngineStarted(next);
                service.Flush();
                Assert.Equal(TouchControllerAbsence.Off, service.Status.Absence);
                Assert.Equal("down", host.Calls[^1]);
                service.Dispose();
                next.ReleaseTouchControllerDevices();
            });

        /// <summary>Before its first refresh the status reads the settings as
        /// they stand: a chosen pad that is in the store waits for the
        /// engine.</summary>
        [Fact]
        public void TheFirstStatus_ReadsTheSettings()
            => OnSta(() =>
            {
                var vm = new MainViewModel();
                string id = Save(TouchControllerStarter.Racing, "Early");
                vm.Dashboard.TouchControllerPadId = id;
                vm.Dashboard.EnableTouchController = true;
                var service = new TouchControllerService(vm, Dispatcher.CurrentDispatcher);
                Assert.Equal(TouchControllerAbsence.EngineStopped, service.Status.Absence);
                Assert.Equal("Early", service.Status.PadName);
                service.Dispose();
            });

        /// <summary>The pad hiding through an Update lets every control go,
        /// as every other hide does. An Update for a new look keeps the
        /// touches.</summary>
        [Fact]
        public void HidingThroughAnUpdate_LetsGo_ANewLookKeepsTheTouches()
            => OnSta(() =>
            {
                var (vm, service, host) = Arrange();
                var engine = new InputManager();
                service.EngineStarted(engine);
                string id = Save(TouchControllerStarter.FullGamepad, "Hide");
                vm.Dashboard.TouchControllerPadId = id;
                vm.Dashboard.EnableTouchController = true;
                service.Flush();
                service.HideToGrip();
                service.SetWhileHeld(true);
                service.Flush();
                Assert.False(host.Last.HiddenToGrip);
                service.Device.SetButton(0, true);
                Assert.True(service.Device.PublishedForTest.Buttons[0]);
                host.Calls.Clear();
                service.SetWhileHeld(false);
                service.Flush();
                Assert.Equal(new[] { "update" }, host.Calls);
                Assert.True(host.Last.HiddenToGrip);
                Assert.False(service.Device.PublishedForTest.Buttons[0]);

                service.ShowFromGrip();
                service.Device.SetButton(0, true);
                vm.Dashboard.TouchControllerOpacity = 0.5;
                service.Flush();
                Assert.Equal("update", host.Calls[^1]);
                Assert.Equal(0.5, host.Last.Look.Opacity);
                Assert.True(service.Device.PublishedForTest.Buttons[0]);
                // New Sticks and New D-Pads are Arrange's: the windows are
                // not asked again.
                int calls = host.Calls.Count;
                vm.Dashboard.TouchControllerNewSticks = TouchControllerNewStick.Fixed;
                vm.Dashboard.TouchControllerNewDpadWays = 4;
                service.Flush();
                Assert.Equal(calls, host.Calls.Count);
                service.Dispose();
                engine.ReleaseTouchControllerDevices();
            });

        /// <summary>A host that reports from inside a call: the report is
        /// carried out after the call returns, and no call nests in
        /// another.</summary>
        private sealed class ReportingHost : ITouchControllerOverlayHost
        {
            public ITouchControllerCommands Commands;
            public int Shows, Depth, Deepest;
            public void Attach(ITouchControllerCommands commands) => Commands = commands;
            public void Show(TouchControllerShow show)
            {
                Shows++;
                Deepest = Math.Max(Deepest, ++Depth);
                if (Shows == 1) Commands.ReportExclusiveFullScreen(show.Version, true);
                Depth--;
            }
            public void Update(TouchControllerShow show) => Deepest = Math.Max(Deepest, Depth + 1);
            public void TakeDown() { }
        }

        [Fact]
        public void AReportFromInsideAShow_IsCarriedOutAfterIt()
            => OnSta(() =>
            {
                var vm = new MainViewModel();
                var service = new TouchControllerService(vm, Dispatcher.CurrentDispatcher);
                var host = new ReportingHost();
                service.OverlayHost = host;
                var engine = new InputManager();
                service.EngineStarted(engine);
                string id = Save(TouchControllerStarter.Racing, "Report");
                vm.Dashboard.TouchControllerPadId = id;
                vm.Dashboard.EnableTouchController = true;
                service.Flush();
                Assert.Equal(1, host.Shows);
                Assert.Equal(TouchControllerAbsence.None, service.Status.Absence);
                Pump();
                Assert.Equal(TouchControllerAbsence.ExclusiveFullScreen, service.Status.Absence);
                Assert.Equal(1, host.Shows);
                Assert.Equal(1, host.Deepest);
                service.Dispose();
                engine.ReleaseTouchControllerDevices();
            });

        private sealed class ThrowingArrange : ITouchControllerArrangeHost
        {
            public void Arrange(TouchControllerArrangeRequest request, Action<TouchControllerPad> done) => throw new InvalidOperationException("arrange");
            public void Cancel() { }
            public bool IsArranging => false;
        }

        /// <summary>An arrange host that throws arranges nothing: the pad
        /// shows again and the next Arrange starts. A host replaced while it
        /// arranges ends that Arrange as a Cancel.</summary>
        [Fact]
        public void AnArrangeThatThrows_OrWhoseHostIsReplaced_Ends()
            => OnSta(() =>
            {
                var (vm, service, host) = Arrange();
                var engine = new InputManager();
                service.EngineStarted(engine);
                string id = Save(TouchControllerStarter.Racing, "Ends");
                vm.Dashboard.TouchControllerPadId = id;
                vm.Dashboard.EnableTouchController = true;
                service.Flush();
                service.ArrangeHost = new ThrowingArrange();
                Assert.Throws<InvalidOperationException>(() => service.ArrangePad(id));
                service.Flush();
                Assert.False(service.Status.Arranging);
                Assert.True(service.Status.Showing);

                var first = new RecordingArrange();
                service.ArrangeHost = first;
                service.ArrangePad(id);
                Assert.NotNull(first.Request);
                Assert.True(service.Status.Arranging);
                var second = new RecordingArrange();
                service.ArrangeHost = second;
                Assert.True(first.Canceled);
                Assert.False(second.Canceled);
                service.Flush();
                Assert.False(service.Status.Arranging);
                Assert.True(service.Status.Showing);
                service.ArrangePad(id);
                Assert.NotNull(second.Request);
                second.Done(null);
                service.Flush();

                var silent = new SilentArrange();
                service.ArrangeHost = silent;
                service.ArrangePad(id);
                Assert.True(service.Status.Arranging);
                service.EngineStopped();
                Assert.True(silent.Canceled);
                service.Flush();
                Assert.False(service.Status.Arranging);
                service.Dispose();
                engine.ReleaseTouchControllerDevices();
            });

        /// <summary>An arrange host whose Cancel calls no done.</summary>
        private sealed class SilentArrange : ITouchControllerArrangeHost
        {
            public bool Canceled;
            public void Arrange(TouchControllerArrangeRequest request, Action<TouchControllerPad> done) { }
            public void Cancel() => Canceled = true;
            public bool IsArranging => !Canceled;
        }

        /// <summary>PadForge's close disposes the input service on a worker:
        /// the windows still come down on the interface's thread.</summary>
        [Fact]
        public void ADisposeFromAWorker_TakesTheWindowsDownOnTheInterfacesThread()
            => OnSta(() =>
            {
                var (vm, service, host) = Arrange();
                var engine = new InputManager();
                service.EngineStarted(engine);
                string id = Save(TouchControllerStarter.Handheld, "Close");
                vm.Dashboard.TouchControllerPadId = id;
                vm.Dashboard.EnableTouchController = true;
                service.Flush();
                int ui = Environment.CurrentManagedThreadId;
                var closing = Task.Run(service.Dispose);
                PumpUntil(() => closing.IsCompleted);
                closing.GetAwaiter().GetResult();
                Assert.Equal("down", host.Calls[^1]);
                Assert.Equal(ui, host.TakeDownThread);
                engine.ReleaseTouchControllerDevices();
            });

        /// <summary>A look put on asks for a refresh, and one that draws the
        /// pad in the same tones asks nothing of the windows. A Dispose from
        /// a worker with nothing up ends there, waiting on no
        /// dispatcher.</summary>
        [Fact]
        public void ALookPutOn_RefreshesOnlyWhatItChanges()
            => OnSta(() =>
            {
                var (vm, service, host) = Arrange();
                var engine = new InputManager();
                service.EngineStarted(engine);
                string id = Save(TouchControllerStarter.Racing, "Look");
                vm.Dashboard.TouchControllerPadId = id;
                vm.Dashboard.EnableTouchController = true;
                service.Flush();
                Assert.Equal(PadPalette.Stock, host.Last.Scene.Palette);
                int calls = host.Calls.Count;
                PadForge.Common.Themes.ThemeTokens.Instance.Refresh();
                service.Flush();
                Assert.Equal(calls, host.Calls.Count);

                vm.Dashboard.EnableTouchController = false;
                service.Flush();
                Assert.Equal("down", host.Calls[^1]);
                var closing = Task.Run(service.Dispose);
                Assert.True(closing.Wait(TimeSpan.FromSeconds(20)), "a Dispose with nothing up waited on the dispatcher");
                engine.ReleaseTouchControllerDevices();
            });

        /// <summary>The three macros: Toggle flips the profile's switch,
        /// Show Touch Controller Pad turns it on with a pad by name or the
        /// next or the previous one, and While Held shows the pad while held
        /// and puts things back when let go.</summary>
        [Fact]
        public void TheMacrosToggleShowAndHold()
            => OnSta(() =>
            {
                var (vm, service, host) = Arrange();
                var engine = new InputManager();
                service.EngineStarted(engine);
                string a = Save(TouchControllerStarter.FullGamepad, "Arcade");
                string b = Save(TouchControllerStarter.Handheld, "Handheld");
                var d = vm.Dashboard;
                service.Toggle();
                Assert.True(d.EnableTouchController);
                service.Toggle();
                Assert.False(d.EnableTouchController);

                service.ShowPad(TouchControllerPadStep.Named, "  handheld ");
                service.Flush();
                Assert.True(d.EnableTouchController);
                Assert.Equal(b, d.TouchControllerPadId);
                Assert.Equal("Handheld", host.Last.Pad.Name);
                service.ShowPad(TouchControllerPadStep.Named, "No such pad");
                Assert.Equal(b, d.TouchControllerPadId);
                service.ShowPad(TouchControllerPadStep.Next, null);
                Assert.Equal(a, d.TouchControllerPadId);
                service.ShowPad(TouchControllerPadStep.Previous, null);
                Assert.Equal(b, d.TouchControllerPadId);

                // While held: shown while the switch is off, and back off.
                d.EnableTouchController = false;
                service.Flush();
                Assert.Equal(TouchControllerAbsence.Off, service.Status.Absence);
                service.SetWhileHeld(true);
                service.Flush();
                Assert.True(service.Status.Showing);
                Assert.Equal("show", host.Calls[^1]);
                service.SetWhileHeld(false);
                service.Flush();
                Assert.Equal(TouchControllerAbsence.Off, service.Status.Absence);
                Assert.Equal("down", host.Calls[^1]);

                // While held shows a pad hidden to the grip, and lets it hide
                // again.
                d.EnableTouchController = true;
                service.Flush();
                service.HideToGrip();
                service.SetWhileHeld(true);
                service.Flush();
                Assert.False(host.Last.HiddenToGrip);
                service.SetWhileHeld(false);
                service.Flush();
                Assert.True(host.Last.HiddenToGrip);
                service.Dispose();
                engine.ReleaseTouchControllerDevices();
            });

        /// <summary>Arrange: the windows come down and the pad is let go
        /// while the arrange host has the screen, a new pad from a starter
        /// takes New Sticks and New D-Pads and is the pad that shows once it
        /// is saved, and a Cancel or an engine stop puts things back.</summary>
        [Fact]
        public void ArrangeTakesTheScreen_AndANewPadSavedShows()
            => OnSta(() =>
            {
                var (vm, service, host) = Arrange();
                var arrange = new RecordingArrange();
                service.ArrangeHost = arrange;
                var engine = new InputManager();
                service.EngineStarted(engine);
                string a = Save(TouchControllerStarter.Racing, "Race");
                var d = vm.Dashboard;
                d.TouchControllerPadId = a;
                d.EnableTouchController = true;
                d.TouchControllerNewSticks = TouchControllerNewStick.Fixed;
                d.TouchControllerNewDpadWays = 4;
                service.Flush();
                service.Device.SetButton(0, true);
                Assert.True(service.Device.PublishedForTest.Buttons[0]);

                service.ArrangeNewPad(TouchControllerStarter.FullGamepad);
                Assert.True(service.Status.Arranging);
                Assert.False(service.Status.Showing);
                Assert.Equal("down", host.Calls[^1]);
                Assert.False(service.Device.PublishedForTest.Buttons[0]);
                Assert.Null(arrange.Request.Pad.Id);
                Assert.All(arrange.Request.Pad.Controls.Where(w => w.Kind == TouchControllerControlKinds.Stick), w => Assert.Equal("fixed", w.StickMode));
                Assert.All(arrange.Request.Pad.Controls.Where(w => w.Kind == TouchControllerControlKinds.Dpad), w => Assert.Equal(4, w.DpadWays));
                // A second Arrange while one runs is ignored.
                service.ArrangePad(a);

                string saved = TouchControllerPads.Save(arrange.Request.Pad);
                arrange.Done(TouchControllerPads.Find(saved));
                service.Flush();
                Assert.False(service.Status.Arranging);
                Assert.Equal(saved, d.TouchControllerPadId);
                Assert.Equal("show", host.Calls[^1]);

                // Arranging a pad from its row keeps the pad chosen, and a
                // Cancel shows it again as it was.
                var second = new RecordingArrange();
                service.ArrangeHost = second;
                service.ArrangePad(a);
                Assert.Equal("Race", second.Request.Pad.Name);
                second.Done(null);
                service.Flush();
                Assert.Equal(saved, d.TouchControllerPadId);
                Assert.True(service.Status.Showing);

                // The engine stopping ends an Arrange as a Cancel.
                var third = new RecordingArrange();
                service.ArrangeHost = third;
                service.ArrangePad(a);
                service.EngineStopped();
                Assert.True(third.Canceled);
                service.Flush();
                Assert.False(service.Status.Arranging);
                service.Dispose();
                engine.ReleaseTouchControllerDevices();
            });

        /// <summary>Fade While Another Device Plays reads the light the
        /// Devices page shows for the devices on the Touch Controller's
        /// virtual controller, the Touch Controller's own aside. The light
        /// stays on for a moment after a device's last input
        /// (InputActivity.HoldMs), so the quiet cases come before the held
        /// one.</summary>
        [Fact]
        public void AnotherDevicePlays_ReadsTheDevicesOnTheSameController()
            => OnSta(() =>
            {
                var (vm, service, host) = Arrange();
                var engine = new InputManager();
                service.EngineStarted(engine);
                string id = Save(TouchControllerStarter.Handheld, "Hand");
                vm.Dashboard.TouchControllerPadId = id;
                vm.Dashboard.EnableTouchController = true;
                service.Flush();
                var plays = host.Last.AnotherDevicePlays;
                // Not assigned to a controller: nothing plays beside it.
                Assert.False(plays());

                static CustomInputState Rest()
                {
                    var s = new CustomInputState();
                    s.Axis[0] = s.Axis[1] = s.Axis[3] = s.Axis[4] = 32767;
                    return s;
                }
                var held = Rest();
                held.Buttons[0] = true;
                UserDevice Pad()
                {
                    var ud = new UserDevice { InstanceGuid = Guid.NewGuid(), ProductGuid = Guid.NewGuid(), IsOnline = true, CapType = InputDeviceType.Gamepad, InputState = Rest() };
                    lock (SettingsManager.UserDevices.SyncRoot) SettingsManager.UserDevices.Items.Add(ud);
                    return ud;
                }
                var self = service.Device.InstanceGuid;
                var same = Pad();
                var other = Pad();
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = self, MapTo = 0 });
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = same.InstanceGuid, MapTo = 0 });
                SettingsManager.UserSettings.Items.Add(new UserSetting { InstanceGuid = other.InstanceGuid, MapTo = 1 });

                // The Touch Controller's own presses, and a device on another
                // controller, are not another device playing.
                lock (SettingsManager.UserDevices.SyncRoot)
                    SettingsManager.UserDevices.Items.Single(u => u.InstanceGuid == self).InputState = held;
                other.InputState = held;
                Assert.False(plays());
                // A device on the same controller with a button held is.
                same.InputState = held;
                Assert.True(plays());

                // What a look costs the overlay's thread, at its own pace
                // while the setting is on.
                const int looks = 20_000;
                var watch = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < looks; i++) plays();
                double each = watch.Elapsed.TotalMilliseconds * 1000 / looks;
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "PadForgeTouchControllerProbeBench.txt"),
                    FormattableString.Invariant($"Fade While Another Device Plays, three devices listed, two on the controller: {each:F2} us a look"));
                service.Dispose();
                engine.ReleaseTouchControllerDevices();
            });

        /// <summary>Closing PadForge: everything let go and down, and nothing
        /// heard after.</summary>
        [Fact]
        public void Closing_TakesEverythingDown_AndHearsNothingMore()
            => OnSta(() =>
            {
                var (vm, service, host) = Arrange();
                var engine = new InputManager();
                service.EngineStarted(engine);
                string id = Save(TouchControllerStarter.TouchArea, "Area");
                vm.Dashboard.TouchControllerPadId = id;
                vm.Dashboard.EnableTouchController = true;
                service.Flush();
                service.Device.SetFinger(0, 0.5f, 0.5f, true);
                Assert.True(service.Device.PublishedForTest.Touchpads[0].FingerDown[0]);
                service.Dispose();
                Assert.Equal("down", host.Calls[^1]);
                Assert.False(service.Device.PublishedForTest.Touchpads[0].FingerDown[0]);
                Assert.False(Assert.Single(SettingsManager.UserDevices.Items).IsOnline);
                int calls = host.Calls.Count;
                vm.Dashboard.TouchControllerOpacity = 0.3;
                TouchControllerPads.Save(TouchControllerStarters.Make(TouchControllerStarter.Racing, "Late"));
                service.RequestRefresh();
                service.Flush();
                Assert.Equal(calls, host.Calls.Count);
                engine.ReleaseTouchControllerDevices();
            });

        /// <summary>The hosts before their lanes: the overlay host shows
        /// nothing and lets go of the device, and Arrange ends at once as a
        /// Cancel.</summary>
        [Fact]
        public void TheHostsBeforeTheirLanes_DoNothing()
            => OnSta(() =>
            {
                var vm = new MainViewModel();
                var service = new TouchControllerService(vm, Dispatcher.CurrentDispatcher);
                Assert.IsType<NullTouchControllerOverlayHost>(service.OverlayHost);
                Assert.IsType<NullTouchControllerArrangeHost>(service.ArrangeHost);
                var engine = new InputManager();
                service.EngineStarted(engine);
                string id = Save(TouchControllerStarter.Racing, "Null");
                vm.Dashboard.TouchControllerPadId = id;
                vm.Dashboard.EnableTouchController = true;
                service.Flush();
                var nothing = (NullTouchControllerOverlayHost)service.OverlayHost;
                Assert.True(nothing.Up);
                Assert.Equal("Null", nothing.Last.Pad.Name);
                service.ArrangePad(id);
                service.Flush();
                Assert.False(service.Status.Arranging);
                Assert.True(service.Status.Showing);
                service.Dispose();
                Assert.False(nothing.Up);
                engine.ReleaseTouchControllerDevices();
            });

        /// <summary>The input service carries the macros on its tick,
        /// starts and stops the service with the engine, keeps the timer
        /// live while While Held holds, and disposes the service at its
        /// end.</summary>
        [Fact]
        public void TheInputServiceDrivesTheService()
        {
            string Text(params string[] parts) => ExtrasPageTests.RepoText(parts).Replace("\r", "");
            string service = Text("PadForge.App", "Services", "InputService.cs");
            Assert.Contains("TouchController = new PadForge.Services.TouchController.TouchControllerService(_mainVm, _dispatcher);", service);
            Assert.Contains("TouchController.EngineStarted(_inputManager);", service);
            Assert.Contains("TouchController.EngineStopped();", service);
            Assert.Contains("TickTouchController();", service);
            Assert.Contains("TouchController?.Dispose();", service);
            Assert.Contains("if (_touchControllerHeld) return true;", Text("PadForge.App", "Services", "InputService.UiPark.cs"));
            string tick = Text("PadForge.App", "Services", "InputService.TouchController.cs");
            Assert.Contains("Interlocked.Exchange(ref engine.ToggleTouchControllerRequested, 0) != 0", tick);
            Assert.Contains("Interlocked.Exchange(ref engine.PendingTouchControllerPad, null) is { } request", tick);
            Assert.Contains("touch.SetWhileHeld(held);", tick);
            string window = Text("PadForge.App", "MainWindow.xaml.cs");
            Assert.Contains("_settingsService.AutoSaved += (_, _) => _inputService?.TouchController?.MappingMayHaveChanged();", window);
        }
    }
}
