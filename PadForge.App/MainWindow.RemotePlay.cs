using PadForge.Services.RemotePlay;

namespace PadForge
{
    public partial class MainWindow
    {
        /// <summary>Remote Play: what the user decided for each device, and a
        /// pause, are kept in PadForge.xml.</summary>
        private void StartRemotePlay()
        {
            var sessions = RemotePlaySessions.Shared;
            sessions.Store.Changed += (s, e) => _settingsService?.MarkDirty();
            sessions.PauseChanged += (s, e) => _settingsService?.MarkDirty();
        }
    }
}
