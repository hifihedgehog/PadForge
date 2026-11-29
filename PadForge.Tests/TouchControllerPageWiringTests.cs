using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Threading;
using PadForge.Common.TouchController;
using PadForge.Common.Input;
using PadForge.Services;
using PadForge.Services.TouchController;
using PadForge.ViewModels;
using PadForge.Views;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The Touch Controller's page on the real pads' store and the real
    /// service (#599): Duplicate, Rename and Remove through TouchControllerPads, the
    /// status line read from TouchControllerService as InputService joins
    /// them (TouchControllerServiceActions), and New Pad and Arrange reaching
    /// the service's arrange host. The store and the profiles are statics the
    /// Touch Controller's other classes share, so the class runs in their
    /// collection and puts back what it found.
    /// </summary>
    [Collection("TouchControllerStatics")]
    public sealed class TouchControllerPageStoreTests : IDisposable
    {
        // The pads there were, as the file keeps them, put back after.
        private readonly TouchControllerPadData[] _pads = TouchControllerPads.Saved();
        private readonly List<ProfileData> _profiles = SettingsManager.Profiles;
        private readonly string _active = SettingsManager.ActiveProfileId;
        private readonly ProfileData _pendingDefault = SettingsManager.PendingDefaultSnapshot;

        public TouchControllerPageStoreTests()
        {
            TouchControllerPads.Load(null);
            SettingsManager.Profiles = new List<ProfileData>();
            SettingsManager.ActiveProfileId = null;
            SettingsManager.PendingDefaultSnapshot = null;
        }

        public void Dispose()
        {
            TouchControllerPads.Load(_pads);
            SettingsManager.Profiles = _profiles;
            SettingsManager.ActiveProfileId = _active;
            SettingsManager.PendingDefaultSnapshot = _pendingDefault;
        }

        private sealed class RecordingArrange : ITouchControllerArrangeHost
        {
            public readonly List<TouchControllerArrangeRequest> Requests = new();
            private Action<TouchControllerPad> _done;
            public void Arrange(TouchControllerArrangeRequest request, Action<TouchControllerPad> done) { Requests.Add(request); _done = done; }
            public void Cancel() { var done = _done; _done = null; done?.Invoke(null); }
            public bool IsArranging => _done != null;
            public void Finish() { var done = _done; _done = null; done?.Invoke(null); }
        }

        [Fact]
        public void DuplicateRenameAndRemove_GoThroughThePadsStore()
            => TouchControllerRendererTests.OnSta(() =>
            {
                var dash = new DashboardViewModel();
                var page = dash.TouchControllerPage;
                page.PictureScale = 1;
                page.PageShown = true;
                try
                {
                    string id = TouchControllerPads.Save(TouchControllerStarters.Make(TouchControllerStarter.Racing, "Drift"));
                    page.Rebuild();
                    var row = Assert.Single(page.Pads);
                    Assert.Equal(id, row.Id);
                    Assert.NotNull(row.Picture);

                    row.DuplicateCommand.Execute(null);
                    var all = TouchControllerPads.All();
                    Assert.Equal(2, all.Count);
                    var copy = all.Single(p => p.Id != id);
                    var original = TouchControllerPads.Find(id);
                    Assert.Equal("Drift", original.Name);
                    Assert.Equal(original.Controls.Count, copy.Controls.Count);
                    Assert.Equal(original.Controls.Select(w => (w.Kind, w.Code)), copy.Controls.Select(w => (w.Kind, w.Code)));
                    Assert.Equal(2, page.Pads.Count);

                    // A rename is kept by the store, and a long one at 40 characters.
                    page.Pads.Single(r => r.Id == id).Name = "Rally";
                    Assert.Equal("Rally", TouchControllerPads.Find(id).Name);
                    page.Pads.Single(r => r.Id == id).Name = new string('r', 55);
                    Assert.Equal(new string('r', 40), TouchControllerPads.Find(id).Name);
                    Assert.Equal(new string('r', 40), page.Pads.Single(r => r.Id == id).Name);

                    // No profile shows the copy: Remove takes it at once.
                    page.Pads.Single(r => r.Id == copy.Id).RemoveCommand.Execute(null);
                    Assert.Null(TouchControllerPads.Find(copy.Id));
                    Assert.Single(page.Pads);
                    // The profile in force shows the original: Remove asks.
                    dash.TouchControllerPadId = id;
                    int asked = 0;
                    page.ConfirmRemove = (_, _) => { asked++; return false; };
                    page.Pads.Single().RemoveCommand.Execute(null);
                    Assert.Equal(1, asked);
                    Assert.NotNull(TouchControllerPads.Find(id));
                }
                finally { page.PageShown = false; }
            });

        [Fact]
        public void TheStatusLine_IsTheServicesStatus_AndNewPadAndArrangeReachItsArrangeHost()
            => TouchControllerRendererTests.OnSta(() =>
            {
                var vm = new MainViewModel();
                using var service = new TouchControllerService(vm, Dispatcher.CurrentDispatcher);
                var arrange = new RecordingArrange();
                service.ArrangeHost = arrange;
                var page = vm.Dashboard.TouchControllerPage;
                page.PictureScale = 1;
                page.Attach(new TouchControllerServiceActions(service, vm));
                try
                {
                    var s = PadForge.Resources.Strings.Strings.Instance;
                    Assert.Equal(TouchControllerPage.LineOf(service.Status), page.StatusLine);
                    Assert.Equal(s.Common_Stopped, page.StatusLine);

                    vm.Dashboard.EnableTouchController = true;
                    service.Flush();
                    Assert.Equal(TouchControllerAbsence.NoPadChosen, service.Status.Absence);
                    Assert.Equal(s.Extras_TouchController_Status_NoPad, page.StatusLine);

                    string id = TouchControllerPads.Save(TouchControllerStarters.Make(TouchControllerStarter.Handheld, "Deck"));
                    vm.Dashboard.TouchControllerPadId = id;
                    service.Flush();
                    Assert.Equal(TouchControllerAbsence.EngineStopped, service.Status.Absence);
                    Assert.Equal(s.Extras_TouchController_Status_EngineStopped, page.StatusLine);
                    Assert.False(page.IsShowing);

                    // New Pad: a starter's pad, with New Sticks and the D-pad setting.
                    vm.Dashboard.TouchControllerNewSticks = TouchControllerNewStick.Fixed;
                    page.NewPadCommand.Execute(nameof(TouchControllerStarter.FullGamepad));
                    var made = Assert.Single(arrange.Requests);
                    Assert.Null(made.Pad.Id);
                    Assert.Equal(TouchControllerStarters.NameOf(TouchControllerStarter.FullGamepad), made.Pad.Name);
                    Assert.All(made.Pad.Controls.Where(w => w.Kind == TouchControllerControlKinds.Stick), w => Assert.Equal(TouchControllerControl.StickFixed, w.StickMode));
                    arrange.Finish();
                    service.Flush();

                    // A row's Arrange: that pad, from the store.
                    page.PageShown = true;
                    page.Pads.Single(r => r.Id == id).ArrangeCommand.Execute(null);
                    Assert.Equal(2, arrange.Requests.Count);
                    Assert.Equal(id, arrange.Requests[1].Pad.Id);
                    arrange.Finish();
                }
                finally
                {
                    page.PageShown = false;
                    page.Attach(null);
                }
            });
    }

    /// <summary>The Extras page shows the Touch Controller's page: the rows
    /// are made while it is the one open, Remove's question is PadForge's
    /// confirmation, and leaving the page stops the rows following the
    /// store.</summary>
    [Collection("WpfApplicationSingleton")]
    public sealed class TouchControllerPageWiringTests
    {
        [Fact]
        public void ShowingThePage_MakesItsRows_AndSetsRemovesQuestion()
            => PageRenderDumpPages.WithApp((app, dispatcher) =>
            {
                var dash = new DashboardViewModel();
                var touch = dash.TouchControllerPage;
                var store = new TouchControllerPageTests.FakeStore();
                touch.Store = store;
                store.Add(TouchControllerStarter.Racing, "Racing");
                var page = new ExtrasPage { DataContext = dash };
                Assert.NotNull(touch.ConfirmRemove);
                Assert.False(touch.PageShown);
                Assert.Empty(touch.Pads);
                Assert.True(page.Show("TouchController"));
                Assert.True(touch.PageShown);
                Assert.Single(touch.Pads);
                page.Show("Magnifier");
                Assert.False(touch.PageShown);
                page.ShowCatalog();
                Assert.False(touch.PageShown);
                // Another view model takes the question with it.
                page.DataContext = new DashboardViewModel();
                Assert.Null(touch.ConfirmRemove);
            }, TimeSpan.FromSeconds(60), "the Extras page did not show the Touch Controller's page in time");
    }
}
