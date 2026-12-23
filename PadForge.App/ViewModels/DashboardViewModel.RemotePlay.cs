using System.Collections.ObjectModel;
using System.Linq;

namespace PadForge.ViewModels
{
    public partial class DashboardViewModel
    {
        private RemotePlayPage _remotePlay;

        /// <summary>Remote Play's page.</summary>
        public RemotePlayPage RemotePlay => _remotePlay ??= new RemotePlayPage(this);

        private ObservableCollection<RequestItem> _requests;

        /// <summary>Every question that waits for the user, a program's or a
        /// device's, in the order they came: what the request card shows. Each
        /// page lists its own.</summary>
        internal ObservableCollection<RequestItem> Requests
        {
            get
            {
                if (_requests != null) return _requests;
                _requests = new ObservableCollection<RequestItem>();
                AutomationRequests.CollectionChanged += (_, _) => GatherRequests();
                RemotePlay.Waiting.CollectionChanged += (_, _) => GatherRequests();
                GatherRequests();
                return _requests;
            }
        }

        private void GatherRequests()
        {
            var now = AutomationRequests.Concat(RemotePlay.Waiting).ToList();
            for (int i = _requests.Count - 1; i >= 0; i--)
                if (!now.Contains(_requests[i])) _requests.RemoveAt(i);
            foreach (var item in now)
                if (!_requests.Contains(item)) _requests.Add(item);
        }
    }
}
