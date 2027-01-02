using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace PadForge.Views
{
    /// <summary>
    /// A file dropped from Explorer on a drop target while PadForge runs
    /// with rights the desktop shell lacks (#600 item 18). Windows keeps a
    /// program without rights from reaching one with rights by its window
    /// messages (UIPI), and the OLE drop WPF registers on every window
    /// (HwndSource, DragDrop.RegisterDropTarget) is one of the things it
    /// keeps out, so Explorer's drag never arrives. A window that takes the
    /// shell's older drop, WM_DROPFILES, and lets that message and the two
    /// that carry its data through its filter gets the file (GLFW,
    /// win32_window.c, ChangeWindowMessageFilterEx for WM_DROPFILES,
    /// WM_COPYDATA and WM_COPYGLOBALDATA and DragAcceptFiles, a window with
    /// no OLE drop of its own).
    ///
    /// <para>So while a target shows in such a copy, its window's OLE drop
    /// is taken off, the window takes WM_DROPFILES, and the files a drop
    /// names go to the target the drop's point lands on, through the same
    /// code its OLE drop runs. When the window's last target goes, the
    /// filter is closed again and WPF's own drop comes back, which the
    /// Devices page's drag to the sidebar and a macro's step list use. A
    /// copy without such rights keeps WPF's drop throughout, which takes
    /// Explorer's drag as it is. The shell's drop sends no drag-over, so in
    /// a copy with rights a target shows no cue while a file is dragged
    /// over it.</para>
    ///
    /// <para>The targets: the Plugins page, the Profiles page's drop tile
    /// and cards, Get Profiles' Import a File drop zone, and a controller's
    /// picture, which takes colorway files. The picture stands on one page
    /// with the formula editor, whose tokens are dragged with WPF's drop, so
    /// that drag runs through <see cref="PauseFor"/>.</para>
    /// </summary>
    internal sealed class ShellDrop
    {
        internal const int WM_DROPFILES = 0x0233, WM_COPYDATA = 0x004A, WM_COPYGLOBALDATA = 0x0049;
        private const uint MSGFLT_ALLOW = 1, MSGFLT_DISALLOW = 2;

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint message, uint action, IntPtr filterStatus);

        [DllImport("user32.dll")]
        private static extern bool ClientToScreen(IntPtr hwnd, ref NativePoint point);

        [DllImport("shell32.dll")]
        private static extern void DragAcceptFiles(IntPtr hwnd, bool accept);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern uint DragQueryFileW(IntPtr drop, uint file, StringBuilder name, uint size);

        [DllImport("shell32.dll")]
        private static extern bool DragQueryPoint(IntPtr drop, out NativePoint point);

        [DllImport("shell32.dll")]
        private static extern void DragFinish(IntPtr drop);

        [DllImport("ole32.dll")]
        private static extern int RevokeDragDrop(IntPtr hwnd);

        [DllImport("kernel32.dll")]
        private static extern UIntPtr GlobalSize(IntPtr memory);

        [DllImport("kernel32.dll")]
        private static extern IntPtr GlobalLock(IntPtr memory);

        [DllImport("kernel32.dll")]
        private static extern bool GlobalUnlock(IntPtr memory);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X, Y;
        }

        /// <summary>The size of DROPFILES (shlobj_core.h): pFiles, pt, fNC,
        /// fWide.</summary>
        internal const int DropFilesSize = 20;

        /// <summary>
        /// Whether a WM_DROPFILES handle holds what the shell's drop holds: a
        /// DROPFILES header whose list starts right after it, in UTF-16, and
        /// ends with its two nulls inside the block. The filter lets any
        /// program without rights post WM_DROPFILES with a value of its
        /// choosing, and DragFinish frees the handle it is given, so a value
        /// that names some other block of this process is never read as a
        /// drop nor freed. Microsoft's archived post "Q: Why doesn't drag and
        /// drop work when my application is running elevated?" calls opening
        /// these messages no safe way to take a drag: this check keeps that
        /// door to the one handle shape.
        /// </summary>
        internal static bool LooksLikeShellDrop(IntPtr drop)
        {
            if (drop == IntPtr.Zero) return false;
            long size = (long)GlobalSize(drop).ToUInt64();
            if (size < DropFilesSize + 4) return false;
            IntPtr at = GlobalLock(drop);
            if (at == IntPtr.Zero) return false;
            try
            {
                if (Marshal.ReadInt32(at, 0) != DropFilesSize || Marshal.ReadInt32(at, 16) == 0) return false;
                // The names, each ended by a null, and one more null after
                // the last.
                long offset = DropFilesSize;
                bool any = false;
                while (offset + 2 <= size)
                {
                    long start = offset;
                    while (offset + 2 <= size && Marshal.ReadInt16(at, (int)offset) != 0) offset += 2;
                    if (offset + 2 > size) return false;
                    if (offset == start) return any;
                    any = true;
                    offset += 2;
                }
                return false;
            }
            finally
            {
                GlobalUnlock(drop);
            }
        }

        /// <summary>The messages a window lets through while it takes the
        /// shell's drop.</summary>
        internal static readonly int[] ShellDropMessages = { WM_DROPFILES, WM_COPYDATA, WM_COPYGLOBALDATA };

        /// <summary>WPF's own registration of a window's OLE drop
        /// (DragDrop.RegisterDropTarget, which HwndSource calls for each
        /// window it makes), or null when this WPF has none.</summary>
        internal static readonly MethodInfo RegisterWpfDrop = typeof(DragDrop).GetMethod("RegisterDropTarget",
            BindingFlags.NonPublic | BindingFlags.Static, null, new[] { typeof(IntPtr) }, null);

        /// <summary>Whether this copy runs with rights the shell lacks. Tests
        /// stand in for it, since they run without.</summary>
        internal static Func<bool> RunsWithRights = PadForge.Services.UserSave.RunsWithRightsTheShellLacks;

        /// <summary>The targets that take the shell's drop now, by
        /// window.</summary>
        private static readonly Dictionary<HwndSource, List<ShellDrop>> Taking = new();

        private readonly FrameworkElement _target;
        private readonly Action<string[]> _dropped;
        private readonly Func<bool> _wanted;
        private HwndSource _source;

        /// <summary>Makes <paramref name="target"/> take the shell's drop
        /// while it shows, <paramref name="wanted"/> (when given) says so, and
        /// the copy runs with rights the shell lacks. A drop on it hands
        /// <paramref name="dropped"/> the files it names, the code the
        /// target's OLE drop runs.</summary>
        internal ShellDrop(FrameworkElement target, Action<string[]> dropped, Func<bool> wanted = null)
        {
            _target = target;
            _dropped = dropped;
            _wanted = wanted;
            target.IsVisibleChanged += (_, _) => Follow();
        }

        /// <summary>While PadForge drags something of its own, the targets
        /// that asked meanwhile whether they take the shell's drop. Null at
        /// any other time.</summary>
        private static HashSet<ShellDrop> s_paused;

        /// <summary>Runs a drag of PadForge's own. Such a drag needs WPF's
        /// drop on the window, so the targets give the shell's drop back
        /// for as long as it lasts. After it those that show take it, one
        /// that came into view meanwhile too.</summary>
        internal static void PauseFor(Action drag)
        {
            var taking = new List<ShellDrop>();
            foreach (var targets in Taking.Values) taking.AddRange(targets);
            var asked = s_paused = new HashSet<ShellDrop>();
            try
            {
                foreach (var drop in taking) drop.Follow();
                drag();
            }
            finally
            {
                s_paused = null;
                foreach (var drop in asked) drop.Follow();
            }
        }

        /// <summary>Whether the target takes the shell's drop now.</summary>
        internal bool IsTaking => _source != null;

        /// <summary>Takes the shell's drop or gives it back, as the target
        /// now wants. The target's owner calls it when what
        /// <c>wanted</c> reads changes, and a change of the target's
        /// visibility calls it.</summary>
        internal void Follow()
        {
            s_paused?.Add(this);
            bool want = s_paused == null && _target.IsVisible && (_wanted?.Invoke() ?? true) && RunsWithRights();
            if (want == (_source != null)) return;
            if (want)
            {
                if (PresentationSource.FromVisual(_target) is not HwndSource source || source.Handle == IntPtr.Zero) return;
                if (!Taking.TryGetValue(source, out var targets))
                {
                    // WPF's OLE drop comes back by its own call when the last
                    // target goes. A WPF without that call keeps its drop,
                    // and the window as it is.
                    if (RegisterWpfDrop == null) return;
                    RevokeDragDrop(source.Handle);
                    foreach (int message in ShellDropMessages) ChangeWindowMessageFilterEx(source.Handle, (uint)message, MSGFLT_ALLOW, IntPtr.Zero);
                    DragAcceptFiles(source.Handle, true);
                    source.AddHook(Hook);
                    Taking[source] = targets = new List<ShellDrop>();
                }
                targets.Add(this);
                _source = source;
            }
            else
            {
                var source = _source;
                _source = null;
                if (!Taking.TryGetValue(source, out var targets)) return;
                targets.Remove(this);
                if (targets.Count > 0) return;
                Taking.Remove(source);
                source.RemoveHook(Hook);
                if (source.IsDisposed || source.Handle == IntPtr.Zero) return;
                DragAcceptFiles(source.Handle, false);
                foreach (int message in ShellDropMessages) ChangeWindowMessageFilterEx(source.Handle, (uint)message, MSGFLT_DISALLOW, IntPtr.Zero);
                RegisterWpfDrop.Invoke(null, new object[] { source.Handle });
            }
        }

        private static IntPtr Hook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message != WM_DROPFILES) return IntPtr.Zero;
            handled = true;
            if (!LooksLikeShellDrop(wParam)) return IntPtr.Zero;
            var files = new List<string>();
            NativePoint point;
            try
            {
                uint count = DragQueryFileW(wParam, uint.MaxValue, null, 0);
                for (uint i = 0; i < count; i++)
                {
                    uint length = DragQueryFileW(wParam, i, null, 0);
                    var name = new StringBuilder((int)length + 1);
                    if (DragQueryFileW(wParam, i, name, (uint)name.Capacity) == length) files.Add(name.ToString());
                }
                DragQueryPoint(wParam, out point);
            }
            finally
            {
                DragFinish(wParam);
            }
            if (files.Count == 0) return IntPtr.Zero;
            // A message from a program without rights: the files go to the
            // target under the drop's point alone, as a drop there does.
            ClientToScreen(hwnd, ref point);
            var target = TargetAt(hwnd, new Point(point.X, point.Y));
            target?._dropped(files.ToArray());
            return IntPtr.Zero;
        }

        /// <summary>The target of a window that takes the shell's drop and
        /// shows under a point on the screen, in physical pixels, or
        /// null.</summary>
        private static ShellDrop TargetAt(IntPtr hwnd, Point screen)
        {
            foreach (var (source, targets) in Taking)
            {
                if (source.Handle != hwnd) continue;
                foreach (var drop in targets)
                {
                    var element = drop._target;
                    if (!element.IsVisible) continue;
                    var local = element.PointFromScreen(screen);
                    if (local.X >= 0 && local.Y >= 0 && local.X < element.ActualWidth && local.Y < element.ActualHeight)
                        return drop;
                }
            }
            return null;
        }
    }
}
