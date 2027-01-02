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
    /// <param name="store">What is remembered of each PC.</param>
    internal sealed class WatchWindows(Func<LinkServer> link, WatchStore store)
    {
        private readonly Dictionary<string, WatchWindow> _open = new(StringComparer.OrdinalIgnoreCase);

        internal IReadOnlyCollection<WatchWindow> Open => _open.Values;

        /// <summary>Shows a paired PC. When it has its window already, that one
        /// comes to the front.</summary>
        internal void Show(string fingerprint, string name)
        {
            if (_open.TryGetValue(fingerprint, out var window))
            {
                window.Session.Rename(name);
                if (window.WindowState == WindowState.Minimized) SystemCommands.RestoreWindow(window);
                window.Activate();
                return;
            }
            var pc = store.Find(fingerprint) ?? new WatchData();
            window = new WatchWindow(name, pc.View, pc.Volume, (width, height, rate) => new LinkWatch(link, fingerprint, width, height, rate));
            void Keep() => store.Keep(new WatchData { Peer = fingerprint, View = window.Session.View, Volume = window.Session.Volume, Place = window.Place });
            _open.Add(fingerprint, window);
            window.Session.Picked += Keep;
            window.Closed += (_, _) =>
            {
                _open.Remove(fingerprint);
                Keep();
            };
            window.Open(Application.Current?.MainWindow, pc.Place);
        }

        /// <summary>The user gave a paired PC another name.</summary>
        internal void Rename(string fingerprint, string name)
        {
            if (_open.TryGetValue(fingerprint, out var window)) window.Session.Rename(name);
        }

        /// <summary>PadForge closes or goes back to its defaults, and with it every
        /// picture ends.</summary>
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
