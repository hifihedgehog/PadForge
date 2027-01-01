using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PadForge.Common.Shells
{
    /// <summary>
    /// The shell files the user listed, each where it is: nothing is copied,
    /// as a theme file is listed. A path under PadForge's folder is stored
    /// relative, so PadForge, its settings and its shells move together.
    ///
    /// <para>A listed file is read when something first asks for it, not
    /// when the settings load: a list costs the start nothing. From then on
    /// its folder is watched, so an edit shows the moment it is saved and a
    /// file that was gone shows when it is back. Whatever is read after that
    /// first time, and every file that is not on a drive of this PC, is read
    /// on a pool thread: a computer that is off takes half a minute to say
    /// so.</para>
    ///
    /// <para>Any thread may call this class. A Home card's picture is drawn
    /// on a thread of its own and asks for the same shells as the pages. The
    /// events come on the thread that made the change, which is a pool
    /// thread for a file that changed on disk.</para>
    /// </summary>
    internal static class UserShells
    {
        private sealed class Listed
        {
            internal string Name, Family;
            /// <summary>Relative when under PadForge's folder, absolute otherwise.</summary>
            internal string StoredPath;
            /// <summary>Null until the file is first asked for.</summary>
            internal ShellDefinition Shell;
            /// <summary>When the file that was read was written, and its
            /// length.</summary>
            internal (DateTime Written, long Length) Stamp;
            /// <summary>The folder a change of the file is heard of from. Null
            /// until the file is read, and for one that no folder can be
            /// watched for.</summary>
            internal string Watched;
            /// <summary>Counts the reads, so that a slow one is dropped when
            /// another began after it.</summary>
            internal int Reads;
            /// <summary>How many times in a row another program held the file
            /// after a change.</summary>
            internal int Held;
        }

        /// <summary>One line of the saved list. The name and the family are
        /// the ones the file last gave, so a file that is gone still has
        /// both.</summary>
        internal readonly record struct Entry(string Name, string Family, string Path);

        private static readonly object Gate = new();
        private static readonly List<Listed> s_files = new();
        private static readonly Dictionary<string, FileSystemWatcher> s_watchers = new(StringComparer.OrdinalIgnoreCase);
        // How many watchers of a folder in a row ended within seconds of their
        // start.
        private static readonly Dictionary<string, int> s_ended = new(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<Listed> s_changed = new();
        private static Timer s_reload, s_retry;
        // For the files nothing tells of: whether a try runs now, when the
        // last one was over, and the pause that was asked for while one ran.
        private static bool s_trying;
        private static long s_tried;
        private static int s_wait;

        /// <summary>Raised when the user lists a file or takes one off the
        /// list, and when a file turns out to have another name or to be for
        /// another controller: the settings have a change to save. Loading the
        /// saved list does not raise it. <see cref="ShellCatalog.Changed"/>
        /// comes with every change, this one included.</summary>
        internal static event EventHandler ListEdited;

        /// <summary>The listed shells in the order they were listed, each
        /// read when it was not yet. A file that cannot be shown comes with
        /// its fault set.</summary>
        internal static IReadOnlyList<ShellDefinition> Files
        {
            get
            {
                lock (Gate)
                {
                    var shells = s_files.Select(Load).ToArray();
                    TryForTheList();
                    return shells;
                }
            }
        }

        /// <summary>The listed shells of one family. A file that is gone
        /// counts for the family it had.</summary>
        internal static IReadOnlyList<ShellDefinition> For(string family)
        {
            lock (Gate)
            {
                var shells = s_files.Where(f => f.Shell != null || f.Family == null || Same(f.Family, family)).Select(Load)
                    .Where(s => Same(s.Family, family)).ToArray();
                // A shell for another controller can have taken a file's place
                // while PadForge was closed. The files listed for the other
                // families are looked at once, on a pool thread.
                var others = s_files.Where(f => f.Reads == 0).ToArray();
                if (others.Length > 0)
                {
                    foreach (var other in others) other.Reads++;
                    ThreadPool.QueueUserWorkItem(_ => ReadThem(others));
                }
                TryForTheList();
                return shells;
            }
        }

        /// <summary>The listed shell of an id, with or without "file:", or
        /// null when it is not on the list.</summary>
        internal static ShellDefinition Find(string id)
        {
            string stored = ShellCatalog.IsUserId(id) ? id.Substring(ShellCatalog.FilePrefix.Length) : id;
            if (string.IsNullOrEmpty(stored)) return null;
            lock (Gate)
            {
                var listed = s_files.FirstOrDefault(f => Same(f.StoredPath, stored));
                return listed == null ? null : Load(listed);
            }
        }

        /// <summary>Replaces the list from the saved settings. No file is
        /// read here.</summary>
        internal static void LoadRegistry(IEnumerable<Entry> entries)
        {
            bool changed;
            lock (Gate)
            {
                changed = s_files.Count > 0;
                s_files.Clear();
                foreach (var watcher in s_watchers.Values) watcher.Dispose();
                s_watchers.Clear();
                s_ended.Clear();
                if (entries != null)
                    foreach (var (name, family, path) in entries)
                    {
                        if (string.IsNullOrWhiteSpace(path) || s_files.Any(f => Same(f.StoredPath, path))) continue;
                        s_files.Add(new Listed { Name = name, Family = ShellRegions.FamilyKey(family), StoredPath = path });
                        changed = true;
                    }
            }
            if (changed) ShellCatalog.RaiseChanged();
        }

        internal static List<Entry> SaveRegistry()
        {
            lock (Gate) return s_files.Select(f => new Entry(f.Name, f.Family, f.StoredPath)).ToList();
        }

        /// <summary>Lists a shell file where it is, and says why when it
        /// cannot: the file is not there, cannot be read, holds no shell or
        /// one for another PadForge. Listing a file that is already listed
        /// reads it again. Null when it was not listed.</summary>
        internal static ShellDefinition Register(string filePath, out ShellFault fault)
        {
            var stamp = StampOf(filePath);
            var probe = ShellFile.Read(filePath);
            fault = probe.Fault;
            if (fault != ShellFault.None) return null;
            string stored = StoredPathOf(filePath), full = Path.GetFullPath(filePath);
            Listed listed;
            lock (Gate)
            {
                listed = s_files.FirstOrDefault(f => Same(FullPath(f.StoredPath), full));
                if (listed == null) s_files.Add(listed = new Listed());
                listed.StoredPath = stored;
                listed.Reads++;
                listed.Stamp = stamp;
                Take(listed, probe);
            }
            Watch(listed, full);
            Tell(edited: true);
            return probe;
        }

        /// <summary>Takes a shell file off the list. The file stays where it
        /// is.</summary>
        internal static void Unregister(string id)
        {
            string stored = ShellCatalog.IsUserId(id) ? id.Substring(ShellCatalog.FilePrefix.Length) : id;
            int removed;
            lock (Gate)
            {
                removed = s_files.RemoveAll(f => Same(f.StoredPath, stored));
                LetGoOfIdleWatchers();
            }
            if (removed > 0) Tell(edited: true);
        }

        /// <summary>The appearance id of a listed file's stored path.</summary>
        internal static string IdOf(string storedPath) => ShellCatalog.FilePrefix + storedPath;

        private static ShellDefinition Load(Listed listed)
        {
            if (listed.Shell != null) return listed.Shell;
            string full = FullPath(listed.StoredPath);
            bool here = IsOnADriveHere(full);
            listed.Reads++;
            // The watcher comes first, so a change while the file is read is
            // heard of.
            if (here) Watch(listed, full);
            listed.Stamp = here ? StampOf(full) : default;
            bool edited = Take(listed, here ? ShellFile.Read(full) : Away(full));
            if (IsStuck(listed)) TryAgain(here ? FirstWait : 0);
            // The caller is in the gate, so another thread tells.
            if (edited) ThreadPool.QueueUserWorkItem(_ => Tell(edited: true));
            return listed.Shell;
        }

        /// <summary>A file that is out of reach.</summary>
        private static ShellDefinition Away(string full)
            => new() { Name = Path.GetFileNameWithoutExtension(full), Path = full, Fault = ShellFault.Missing };

        /// <summary>Puts a read file on its line of the list, and gives
        /// whether the line has another name or family now.</summary>
        private static bool Take(Listed listed, ShellDefinition shell)
        {
            shell.Id = IdOf(listed.StoredPath);
            listed.Shell = shell;
            if (shell.Fault != ShellFault.None)
            {
                // The list keeps the name and the family the file last gave.
                if (!string.IsNullOrEmpty(listed.Name)) shell.Name = listed.Name;
                shell.Family ??= listed.Family;
                return false;
            }
            bool edited = listed.Name != shell.Name || listed.Family != shell.Family;
            listed.Name = shell.Name;
            listed.Family = shell.Family;
            return edited;
        }

        private static void Tell(bool edited)
        {
            ShellCatalog.RaiseChanged();
            if (edited) ListEdited?.Invoke(null, EventArgs.Empty);
        }

        // ─────────────────────────────────────────────
        //  Paths
        // ─────────────────────────────────────────────

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static string AppDir => AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');

        private static string StoredPathOf(string filePath)
        {
            string full = Path.GetFullPath(filePath), app = AppDir + Path.DirectorySeparatorChar;
            return full.StartsWith(app, StringComparison.OrdinalIgnoreCase) ? full.Substring(app.Length) : full;
        }

        private static (DateTime, long) StampOf(string path)
        {
            try { return new FileInfo(path) is { Exists: true } file ? (file.LastWriteTimeUtc, file.Length) : default; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                                           or System.Security.SecurityException or ArgumentException)
            {
                return default;
            }
        }

        /// <summary>A stored path in full, or null when it is no path.</summary>
        internal static string FullPath(string storedPath)
        {
            try { return Path.GetFullPath(Path.IsPathRooted(storedPath) ? storedPath : Path.Combine(AppDir, storedPath)); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
            {
                return null;
            }
        }

        /// <summary>Whether the path is on a drive of this PC that is there,
        /// which answers at once. A share can take half a minute.</summary>
        private static bool IsOnADriveHere(string full)
        {
            try { return new DriveInfo(Path.GetPathRoot(full)).DriveType is not (DriveType.Network or DriveType.NoRootDirectory); }
            // A share has no drive letter.
            catch (ArgumentException) { return false; }
        }

        // ─────────────────────────────────────────────
        //  Files that change
        // ─────────────────────────────────────────────

        /// <summary>Sees to it that a change of a file is heard of: in its
        /// own folder, or, while that is gone, in the nearest folder above it
        /// that is there, where the next folder on the way to the file will
        /// come back. Whatever asks a folder is outside the gate, since one on
        /// a share can take long to answer.</summary>
        private static void Watch(Listed listed, string full)
        {
            string own = Path.GetDirectoryName(full), folder;
            bool above;
            do
            {
                folder = NearestFolder(own);
                var watcher = folder == null ? null : NewWatcher(folder);
                lock (Gate)
                {
                    bool onTheList = s_files.Contains(listed);
                    if (watcher != null && !(onTheList && s_watchers.TryAdd(folder, watcher)))
                    {
                        watcher.Dispose();
                        watcher = null;
                    }
                    listed.Watched = folder != null && onTheList && s_watchers.ContainsKey(folder) ? folder : null;
                    LetGoOfIdleWatchers();
                }
                if (watcher != null) Start(folder, watcher);
                lock (Gate) above = listed.Watched != null && !Same(folder, own);
            }
            // A folder that came back before the one above it was watched
            // told nobody.
            while (above && !Same(NearestFolder(own), folder));
        }

        private static string NearestFolder(string folder)
        {
            while (!string.IsNullOrEmpty(folder) && !Directory.Exists(folder)) folder = Path.GetDirectoryName(folder);
            return string.IsNullOrEmpty(folder) ? null : folder;
        }

        private static void LetGoOfIdleWatchers()
        {
            foreach (string folder in s_watchers.Keys.Where(k => !s_files.Any(f => Same(f.Watched, k))).ToArray())
                if (s_watchers.Remove(folder, out var idle)) idle.Dispose();
        }

        /// <summary>A watcher for a folder, not started yet. Null when the
        /// folder is watched already, is gone, or cannot be watched: its
        /// files show as they were read.</summary>
        private static FileSystemWatcher NewWatcher(string folder)
        {
            lock (Gate) if (s_watchers.ContainsKey(folder) || s_ended.GetValueOrDefault(folder) >= 3) return null;
            FileSystemWatcher watcher;
            try
            {
                watcher = new FileSystemWatcher(folder)
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName
                        | NotifyFilters.Size | NotifyFilters.CreationTime,
                };
            }
            catch (ArgumentException) { return null; }
            watcher.Changed += (_, e) => FileChanged(e.FullPath);
            watcher.Created += (_, e) => FileChanged(e.FullPath);
            watcher.Deleted += (_, e) => FileChanged(e.FullPath);
            watcher.Renamed += (_, e) => { FileChanged(e.OldFullPath); FileChanged(e.FullPath); };
            long since = Environment.TickCount64;
            watcher.Error += (_, e) =>
            {
                lock (Gate)
                {
                    if (!s_watchers.TryGetValue(folder, out var held) || !ReferenceEquals(held, watcher)) return;
                    foreach (var listed in s_files.Where(f => Same(f.Watched, folder))) ReadAgain(listed);
                    // After more changes at once than it can hold a watcher goes
                    // on, with some of them lost. Any other error ends it: the
                    // folder is gone, as when its drive is taken out, or its
                    // file system tells of no changes. Such a one says so soon
                    // after every start, so the folder is not watched a fourth
                    // time.
                    if (e.GetException() is InternalBufferOverflowException) return;
                    s_ended[folder] = Environment.TickCount64 - since < FirstWait ? s_ended.GetValueOrDefault(folder) + 1 : 0;
                    Drop(folder, watcher);
                }
            };
            return watcher;
        }

        private static void Start(string folder, FileSystemWatcher watcher)
        {
            try { watcher.EnableRaisingEvents = true; }
            // ObjectDisposedException: no file on the list needs it any more.
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException
                                           or PlatformNotSupportedException or ObjectDisposedException)
            {
                Drop(folder, watcher);
            }
        }

        private static void Drop(string folder, FileSystemWatcher watcher)
        {
            lock (Gate)
            {
                watcher.Dispose();
                if (!s_watchers.TryGetValue(folder, out var held) || !ReferenceEquals(held, watcher)) return;
                s_watchers.Remove(folder);
                foreach (var listed in s_files.Where(f => Same(f.Watched, folder))) listed.Watched = null;
            }
        }

        // The file, or a folder on the way to it.
        private static void FileChanged(string path)
        {
            lock (Gate)
                foreach (var listed in s_files)
                    if (FullPath(listed.StoredPath) is { } full && (Same(full, path)
                        || full.StartsWith(path.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                        ReadAgain(listed);
        }

        // An editor saves in several writes. The file is read once they stop.
        private static void ReadAgain(Listed listed)
        {
            s_changed.Add(listed);
            s_reload ??= new Timer(_ => ReadChanged());
            s_reload.Change(300, Timeout.Infinite);
        }

        private static void ReadChanged()
        {
            Listed[] changed;
            lock (Gate)
            {
                changed = s_files.Where(s_changed.Contains).ToArray();
                s_changed.Clear();
            }
            ReadThem(changed);
        }

        /// <summary>Reads files outside the gate. A share whose computer is
        /// off takes half a minute to say so: it is asked once for all of its
        /// files, and the files elsewhere do not wait for it.</summary>
        private static void ReadThem(Listed[] files)
            => Parallel.ForEach(files.Select(f => (Listed: f, Full: FullPath(f.StoredPath)))
                .GroupBy(f => Path.GetPathRoot(f.Full), StringComparer.OrdinalIgnoreCase), drive =>
            {
                bool off = false;
                foreach (var (listed, full) in drive)
                {
                    bool there = IsOnADriveHere(full);
                    if (!there && !off)
                    {
                        long asked = Environment.TickCount64;
                        there = File.Exists(full);
                        off = !there && Environment.TickCount64 - asked > 2000;
                    }
                    ReadNow(listed, full, there);
                }
            });

        private static void ReadNow(Listed listed, string full, bool there)
        {
            if (there) Watch(listed, full);
            var stamp = there ? StampOf(full) : default;
            int read;
            lock (Gate)
            {
                // The file is the one that was read: the builder writes a file
                // and lists it at once.
                if (stamp != default && stamp == listed.Stamp && listed.Shell is { Fault: ShellFault.None }) return;
                read = ++listed.Reads;
            }
            var shell = there ? ShellFile.Read(full) : Away(full);
            bool edited;
            lock (Gate)
            {
                if (read != listed.Reads || !s_files.Contains(listed)) return;
                if (listed.Shell == null)
                {
                    // A look at a file nobody asked for yet, which is for the
                    // controller it is listed for. Its pictures need no memory.
                    if (shell.Fault != ShellFault.None || Same(shell.Family, listed.Family)) return;
                }
                // Still gone, or still not to be read.
                else if (shell.Fault is ShellFault.Missing or ShellFault.Unreadable && shell.Fault == listed.Shell.Fault)
                {
                    if (IsStuck(listed) && !s_trying) TryAgain(FirstWait);
                    return;
                }
                // Another program holds the file it saved a moment longer. The
                // shell stays as it was meanwhile.
                else if (shell.Fault == ShellFault.Unreadable && listed.Shell.Fault == ShellFault.None && ++listed.Held < 20)
                {
                    ReadAgain(listed);
                    return;
                }
                listed.Held = 0;
                listed.Stamp = stamp;
                edited = Take(listed, shell);
                if (IsStuck(listed)) TryAgain(FirstWait);
            }
            Tell(edited);
        }

        // ─────────────────────────────────────────────
        //  Files that nothing tells of
        // ─────────────────────────────────────────────

        /// <summary>The shortest and the longest pause before such files are
        /// tried again, in milliseconds.</summary>
        private const int FirstWait = 5000, LongestWait = 5 * 60 * 1000;

        /// <summary>Whether a file cannot be read and nothing will tell when
        /// it can: it is on a drive or a share that is away, or another
        /// program holds it.</summary>
        private static bool IsStuck(Listed listed)
            => listed.Shell != null && (listed.Shell.Fault == ShellFault.Unreadable || listed.Shell.Fault == ShellFault.Missing && listed.Watched == null);

        /// <summary>Plans a try of the files nothing tells of, on a pool
        /// thread. More follow for as long as there is such a file, and with
        /// none nothing runs.</summary>
        private static void TryAgain(int wait)
        {
            s_retry ??= new Timer(_ => TryNow());
            // A try that runs plans the next one when it is over.
            if (s_trying) s_wait = Math.Min(s_wait, wait);
            else s_retry.Change(wait, Timeout.Infinite);
        }

        /// <summary>Someone looks at the list, so a long pause ends. A card
        /// that shows a shell asks for it many times a second and leaves the
        /// pause as it is.</summary>
        private static void TryForTheList()
        {
            if (!s_trying && Environment.TickCount64 - s_tried >= FirstWait && s_files.Any(IsStuck)) TryAgain(0);
        }

        private static void TryNow()
        {
            Listed[] stuck;
            lock (Gate)
            {
                if (s_trying) return;
                s_trying = true;
                s_wait = LongestWait;
                stuck = s_files.Where(IsStuck).ToArray();
            }
            long began = Environment.TickCount64;
            ReadThem(stuck);
            lock (Gate)
            {
                s_trying = false;
                s_tried = Environment.TickCount64;
                // A share that is off holds the thread for the whole try, so
                // the pause is ten times as long.
                if (s_files.Any(IsStuck)) s_retry.Change(Math.Min(s_wait, Math.Max(FirstWait, 10 * (s_tried - began))), Timeout.Infinite);
            }
        }
    }
}
