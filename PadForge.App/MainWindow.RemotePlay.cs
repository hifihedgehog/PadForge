using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using PadForge.Resources.Strings;
using PadForge.Services.RemotePlay;
using PadForge.Services.RemotePlay.Watch;
using PadForge.ViewModels;

namespace PadForge
{
    public partial class MainWindow
    {
        /// <summary>The windows that show paired PCs.</summary>
        private WatchWindows _watchWindows;

        /// <summary>Remote Play: what the user decided for each device, and a
        /// pause, are kept in PadForge.xml. Its page follows who asks and who
        /// watches, its rows join the catalog, and the window, the tray icon
        /// and a note on the screen say who watches. A paired PC that is
        /// connected can be watched from here.</summary>
        private void StartRemotePlay()
        {
            var sessions = RemotePlaySessions.Shared;
            sessions.Store.Changed += (s, e) => _settingsService?.MarkDirty();
            sessions.PauseChanged += (s, e) => _settingsService?.MarkDirty();
            var page = _viewModel.Dashboard.RemotePlay;
            page.Attach(sessions, action => Dispatcher.BeginInvoke(action));
            page.PropertyChanged += (s, e) =>
            {
                if (e.PropertyName == nameof(RemotePlayPage.IsWatched)) ShowWatchers();
            };
            page.StartedWatching += names => _inputService?.ShowWatchedOverlay(names);
            PadForge.Services.Catalog.LiveCatalog.AddProvider(page.CatalogItems);

            WatchStore.Shared.Changed += () => _settingsService?.MarkDirty();
            WatchOutputs.Shared.Changed += id => { if (id != null) _settingsService?.MarkDirty(); };
            _watchWindows = new WatchWindows(() => _inputService?.Link, WatchStore.Shared);
            if (_settingsService != null) _settingsService.CloseWatchWindows = _watchWindows.CloseAll;
            _viewModel.Settings.KnowsRemotePlay = fingerprint => _inputService?.Link?.KnowsRemotePlay(fingerprint) == true;
            _viewModel.Settings.PeerWatchRequested += _watchWindows.Show;
            _viewModel.Settings.PeerRenameRequested += _watchWindows.Rename;
            Strings.CultureChanged += _watchWindows.RefreshText;
        }

        // ─────────────────────────────────────────────
        //  Somebody watches this PC
        // ─────────────────────────────────────────────

        private Icon _trayIcon, _watchedTrayIcon;

        /// <summary>Shows who watches on the title bar and on the tray icon.
        /// The page raises each change, one of the language included.</summary>
        private void ShowWatchers()
        {
            ShowMarks();
            if (_notifyIcon == null) return;
            var names = _viewModel.Dashboard.RemotePlay.Watchers;
            _notifyIcon.Text = TrayText(names);
            _trayIcon ??= _notifyIcon.Icon;
            if (_trayIcon == null) return;
            _notifyIcon.Icon = names.Count == 0 ? _trayIcon : _watchedTrayIcon ??= WatchedIcon(_trayIcon);
        }

        /// <summary>The tray icon's hover text: PadForge, and under it who
        /// watches. Windows takes 127 characters, so a longer line is cut with
        /// an ellipsis.</summary>
        internal static string TrayText(IReadOnlyList<string> watching)
        {
            const int Longest = 127;
            string text = Strings.Instance.Common_PadForge;
            if (watching.Count > 0) text += "\n" + string.Format(Strings.Instance.Main_Watched_Format, JoinNames(watching));
            if (text.Length <= Longest) return text;
            int end = Longest - 1;
            if (char.IsHighSurrogate(text[end - 1])) end--;
            return text.Substring(0, end) + "…";
        }

        /// <summary>The icon with the red dot of a recording in its corner, on
        /// a white ring that sets it off the icon.</summary>
        internal static Icon WatchedIcon(Icon icon)
        {
            using var picture = icon.ToBitmap();
            using (var graphics = Graphics.FromImage(picture))
            using (var red = new SolidBrush(Color.FromArgb(0xE8, 0x1B, 0x1C)))
            {
                graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                float ring = picture.Width * 0.5f, dot = ring * 0.72f, edge = (ring - dot) / 2;
                float left = picture.Width - ring, top = picture.Height - ring;
                graphics.FillEllipse(Brushes.White, left, top, ring, ring);
                graphics.FillEllipse(red, left + edge, top + edge, dot, dot);
            }
            // An .ico file of one PNG picture. Bitmap.GetHicon would darken the
            // icon's half clear edge.
            using var png = new MemoryStream();
            picture.Save(png, System.Drawing.Imaging.ImageFormat.Png);
            using var file = new MemoryStream();
            using var writer = new BinaryWriter(file);
            foreach (short start in new short[] { 0, 1, 1 }) writer.Write(start);    // an icon file of one picture
            writer.Write((byte)picture.Width);
            writer.Write((byte)picture.Height);
            foreach (short kind in new short[] { 0, 1, 32 }) writer.Write(kind);     // no palette, one plane, 32 bits
            writer.Write((int)png.Length);
            writer.Write((int)file.Length + sizeof(int));                            // the picture follows this number
            writer.Write(png.GetBuffer(), 0, (int)png.Length);
            file.Position = 0;
            return new Icon(file);
        }
    }
}
