using System.Windows;
using PadForge.Engine.RemoteLink;
using PadForge.Engine.RemotePlay.Link;
using PadForge.Views;

namespace PadForge.Services.RemotePlay.Watch
{
    /// <summary>The windows that show paired PCs, one for each. Everything runs
    /// on the interface's thread.</summary>
    /// <param name="link">Where the paired PCs are connected, or null while
    /// Remote Link is off. Asked on any thread.</param>
    internal sealed class WatchWindows(Func<LinkServer> link)
    {
        private readonly Dictionary<string, WatchWindow> _open = new(StringComparer.OrdinalIgnoreCase);

        internal IReadOnlyCollection<WatchWindow> Open => _open.Values;

        /// <summary>Shows a paired PC. When it has its window already, that one
        /// comes to the front.</summary>
        internal void Show(string fingerprint, string name)
        {
            if (_open.TryGetValue(fingerprint, out var window))
            {
                if (window.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(window);
                window.Activate();
                return;
            }
            window = new WatchWindow(name, new RemotePlayView(), 100, (width, height, rate) => new LinkWatch(link, fingerprint, width, height, rate));
            _open.Add(fingerprint, window);
            window.Closed += (_, _) => _open.Remove(fingerprint);
            window.Open(Application.Current?.MainWindow);
        }

        /// <summary>PadForge closes, and with it every picture.</summary>
        internal void CloseAll()
        {
            foreach (var window in _open.Values.ToArray()) window.Close();
        }

        internal void RefreshText()
        {
            foreach (var window in _open.Values) window.Session.RefreshText();
        }
    }
}
