using PadForge.Services.RemotePlay;

namespace PadForge
{
    public partial class MainWindow
    {
        /// <summary>Remote Play: what the user decided for each device, and a
        /// pause, are kept in PadForge.xml. Its page follows who asks and who
        /// watches, and its rows join the catalog.</summary>
        private void StartRemotePlay()
        {
            var sessions = RemotePlaySessions.Shared;
            sessions.Store.Changed += (s, e) => _settingsService?.MarkDirty();
            sessions.PauseChanged += (s, e) => _settingsService?.MarkDirty();
            var page = _viewModel.Dashboard.RemotePlay;
            page.Attach(sessions, action => Dispatcher.BeginInvoke(action));
            PadForge.Services.Catalog.LiveCatalog.AddProvider(page.CatalogItems);
        }
    }
}
