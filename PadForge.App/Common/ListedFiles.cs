using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PadForge.Common
{
    /// <summary>What a listed file gave when it was read last: what the list
    /// is for, nothing because it is not there, nothing because it cannot be
    /// read now, or something else.</summary>
    internal enum ListedState { Whole, Missing, Unreadable, Other }

    /// <summary>
    /// Files the user listed, each where it is: nothing is copied. A path
    /// under PadForge's folder is stored relative, so PadForge, its settings
    /// and the files move together. The themes and the shells are listed so.
    ///
    /// <para>A listed file is read when something first asks for it, not
    /// when the settings load: a list costs the start nothing. From then on
    /// its folder is watched, so an edit shows the moment it is saved and a
    /// file that was gone shows when it is back. Whatever is read after that
    /// first time, and every file that is not on a drive of this PC, is read
    /// on a pool thread: a computer that is off takes half a minute to say
    /// so. Until it was read such a file counts as missing.</para>
    ///
    /// <para>Any thread may call this class, and nothing asks a share for
    /// anything while it holds the gate.</para>
    /// </summary>
    internal abstract class ListedFiles<T> where T : class
    {
        /// <summary>One file on the list.</summary>
        internal sealed class Line
        {
            /// <summary>The name and the group the file last gave, so a file
            /// that is gone still has both.</summary>
            internal string Name, Group;
            /// <summary>Relative when under PadForge's folder, absolute
            /// otherwise.</summary>
            internal string StoredPath;
            /// <summary>The path in full, or null when it is no path.</summary>
            internal string Full;
            /// <summary>Null until the file is first asked for.</summary>
            internal T Item;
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

        private readonly object _gate = new();
        private readonly List<Line> _lines = new();
        private readonly Dictionary<string, FileSystemWatcher> _watchers = new(StringComparer.OrdinalIgnoreCase);
        // How many watchers of a folder in a row ended within seconds of their
        // start.
        private readonly Dictionary<string, int> _ended = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<Line> _changed = new();
        private Timer _reload;

        /// <summary>Whether a path is on a drive of this PC that is there,
        /// and whether a file is there, asked of a share. A test gives its
        /// own.</summary>
        internal Func<string, bool> IsHere = IsOnADriveHere, Exists = File.Exists;

        // ─────────────────────────────────────────────
        //  What the files hold
        // ─────────────────────────────────────────────

        /// <summary>Reads a file. One that cannot be shown comes back with
        /// its fault. Never throws.</summary>
        protected abstract T Read(string path);

        /// <summary>What stands for a file that is out of reach.</summary>
        protected abstract T Away(string path);

        protected abstract ListedState StateOf(T item);

        /// <summary>What the list can be asked by (<see cref="Of"/>), as the
        /// family of a shell.</summary>
        protected virtual string GroupOf(T item) => null;

        /// <summary>Takes what a file gave onto its line: gives it its id,
        /// and a file that cannot be shown the name the line has. Gives
        /// whether the line has another name or group now, which the settings
        /// have to keep.</summary>
        protected abstract bool Take(Line line, T item);

        /// <summary>The list changed, or a file on it was read again.
        /// <paramref name="edited"/> when the settings have a change to save.
        /// Comes on the thread that made the change, which is a pool thread
        /// for a file that changed on disk.</summary>
        protected abstract void Tell(bool edited);

        // ─────────────────────────────────────────────
        //  The list
        // ─────────────────────────────────────────────

        /// <summary>What the files hold, in the order they were listed, each
        /// read when it was not yet.</summary>
        internal IReadOnlyList<T> All
        {
            get
            {
                lock (_gate)
                {
                    var items = _lines.Select(ItemOf).ToArray();
                    TryForTheList();
                    return items;
                }
            }
        }

        /// <summary>The files of one group. A file that is gone counts for
        /// the group it had.</summary>
        internal IReadOnlyList<T> Of(string group)
        {
            lock (_gate)
            {
                var items = _lines.Where(l => l.Item != null || l.Group == null || Same(l.Group, group)).Select(ItemOf)
                    .Where(item => Same(GroupOf(item), group)).ToArray();
                // A file of another group can have taken a file's place while
                // PadForge was closed. The files listed for the other groups
                // are looked at once, on a pool thread.
                var others = _lines.Where(l => l.Reads == 0).ToArray();
                if (others.Length > 0)
                {
                    foreach (var other in others) other.Reads++;
                    ThreadPool.QueueUserWorkItem(_ => ReadThem(others));
                }
                TryForTheList();
                return items;
            }
        }

        /// <summary>What the file of a stored path holds, or null when it is
        /// not on the list.</summary>
        internal T Find(string storedPath)
        {
            lock (_gate)
            {
                var line = _lines.FirstOrDefault(l => Same(l.StoredPath, storedPath));
                return line == null ? null : ItemOf(line);
            }
        }

        /// <summary>Replaces the list from the saved settings, and gives
        /// whether it is another one. No file is read here.</summary>
        internal bool Load(IEnumerable<(string Name, string Group, string Path)> entries)
        {
            lock (_gate)
            {
                bool changed = _lines.Count > 0;
                _lines.Clear();
                foreach (var watcher in _watchers.Values) watcher.Dispose();
                _watchers.Clear();
                _ended.Clear();
                if (entries != null)
                    foreach (var (name, group, path) in entries)
                    {
                        if (string.IsNullOrWhiteSpace(path) || _lines.Any(l => Same(l.StoredPath, path))) continue;
                        _lines.Add(new Line { Name = name, Group = group, StoredPath = path, Full = FullPath(path) });
                        changed = true;
                    }
                return changed;
            }
        }

        internal List<(string Name, string Group, string Path)> Save()
        {
            lock (_gate) return _lines.Select(l => (l.Name, l.Group, l.StoredPath)).ToList();
        }

        /// <summary>Lists a file where it is and gives what it holds. One
        /// that cannot be shown is given with its fault and not listed.
        /// Listing a file that is already listed reads it again.</summary>
        internal T Register(string filePath)
        {
            var stamp = StampOf(filePath);
            var item = Read(filePath);
            if (StateOf(item) != ListedState.Whole) return item;
            string full = Path.GetFullPath(filePath);
            Line line;
            lock (_gate)
            {
                line = _lines.FirstOrDefault(l => Same(l.Full, full));
                if (line == null) _lines.Add(line = new Line());
                line.StoredPath = StoredPathOf(full);
                line.Full = full;
                line.Reads++;
                line.Stamp = stamp;
                Put(line, item);
            }
            Watch(line);
            Tell(edited: true);
            return item;
        }

        /// <summary>Takes a file off the list. The file stays where it
        /// is.</summary>
        internal void Unregister(string storedPath)
        {
            int removed;
            lock (_gate)
            {
                removed = _lines.RemoveAll(l => Same(l.StoredPath, storedPath));
                LetGoOfIdleWatchers();
            }
            if (removed > 0) Tell(edited: true);
        }

        /// <summary>What a line's file holds, read at the first ask when the
        /// file is on a drive of this PC.</summary>
        private T ItemOf(Line line)
        {
            if (line.Item != null) return line.Item;
            bool here = IsHere(line.Full);
            line.Reads++;
            // The watcher comes first, so a change while the file is read is
            // heard of.
            if (here) Watch(line);
            line.Stamp = here ? StampOf(line.Full) : default;
            bool edited = Put(line, here ? Read(line.Full) : Away(line.Full ?? line.StoredPath));
            if (IsStuck(line)) TryAgain(PlaceOf(line), here ? FirstWait : 0);
            // The caller is in the gate, so another thread tells.
            if (edited) ThreadPool.QueueUserWorkItem(_ => Tell(edited: true));
            return line.Item;
        }

        private bool Put(Line line, T item)
        {
            line.Item = item;
            return Take(line, item);
        }

        // ─────────────────────────────────────────────
        //  Paths
        // ─────────────────────────────────────────────

        private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

        private static string AppDir => AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\', '/');

        private static string StoredPathOf(string full)
        {
            string app = AppDir + Path.DirectorySeparatorChar;
            return full.StartsWith(app, StringComparison.OrdinalIgnoreCase) ? full.Substring(app.Length) : full;
        }

        private static string FullPath(string storedPath)
        {
            try { return Path.GetFullPath(Path.IsPathRooted(storedPath) ? storedPath : Path.Combine(AppDir, storedPath)); }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
            {
                return null;
            }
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
        private void Watch(Line line)
        {
            string own = Path.GetDirectoryName(line.Full), folder;
            bool above;
            do
            {
                folder = NearestFolder(own);
                var watcher = folder == null ? null : NewWatcher(folder);
                lock (_gate)
                {
                    bool onTheList = _lines.Contains(line);
                    if (watcher != null && !(onTheList && _watchers.TryAdd(folder, watcher)))
                    {
                        watcher.Dispose();
                        watcher = null;
                    }
                    line.Watched = folder != null && onTheList && _watchers.ContainsKey(folder) ? folder : null;
                    LetGoOfIdleWatchers();
                }
                if (watcher != null) Start(folder, watcher);
                lock (_gate) above = line.Watched != null && !Same(folder, own);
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

        private void LetGoOfIdleWatchers()
        {
            foreach (string folder in _watchers.Keys.Where(k => !_lines.Any(l => Same(l.Watched, k))).ToArray())
                if (_watchers.Remove(folder, out var idle)) idle.Dispose();
        }

        /// <summary>A watcher for a folder, not started yet. Null when the
        /// folder is watched already, is gone, or cannot be watched: its
        /// files show as they were read.</summary>
        private FileSystemWatcher NewWatcher(string folder)
        {
            lock (_gate) if (_watchers.ContainsKey(folder) || _ended.GetValueOrDefault(folder) >= 3) return null;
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
                lock (_gate)
                {
                    if (!_watchers.TryGetValue(folder, out var held) || !ReferenceEquals(held, watcher)) return;
                    foreach (var line in _lines.Where(l => Same(l.Watched, folder))) ReadAgain(line);
                    // After more changes at once than it can hold a watcher goes
                    // on, with some of them lost. Any other error ends it: the
                    // folder is gone, as when its drive is taken out, or its
                    // file system tells of no changes. Such a one says so soon
                    // after every start, so the folder is not watched a fourth
                    // time.
                    if (e.GetException() is InternalBufferOverflowException) return;
                    _ended[folder] = Environment.TickCount64 - since < FirstWait ? _ended.GetValueOrDefault(folder) + 1 : 0;
                    Drop(folder, watcher);
                }
            };
            return watcher;
        }

        private void Start(string folder, FileSystemWatcher watcher)
        {
            try { watcher.EnableRaisingEvents = true; }
            // ObjectDisposedException: no file on the list needs it any more.
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException
                                           or PlatformNotSupportedException or ObjectDisposedException)
            {
                Drop(folder, watcher);
            }
        }

        private void Drop(string folder, FileSystemWatcher watcher)
        {
            lock (_gate)
            {
                watcher.Dispose();
                if (!_watchers.TryGetValue(folder, out var held) || !ReferenceEquals(held, watcher)) return;
                _watchers.Remove(folder);
                foreach (var line in _lines.Where(l => Same(l.Watched, folder))) line.Watched = null;
            }
        }

        // The file, or a folder on the way to it.
        private void FileChanged(string path)
        {
            lock (_gate)
                foreach (var line in _lines)
                    if (line.Full is { } full && (Same(full, path)
                        || full.StartsWith(path.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                        ReadAgain(line);
        }

        // An editor saves in several writes. The file is read once they stop.
        private void ReadAgain(Line line)
        {
            _changed.Add(line);
            _reload ??= new Timer(_ => ReadChanged());
            _reload.Change(300, Timeout.Infinite);
        }

        private void ReadChanged()
        {
            Line[] changed;
            lock (_gate)
            {
                changed = _lines.Where(_changed.Contains).ToArray();
                _changed.Clear();
            }
            ReadThem(changed);
        }

        /// <summary>Reads files outside the gate. A share whose computer is
        /// off takes half a minute to say so: it is asked once for all of its
        /// files, and the files elsewhere do not wait for it.</summary>
        private void ReadThem(Line[] lines)
            => Parallel.ForEach(lines.GroupBy(l => Path.GetPathRoot(l.Full), StringComparer.OrdinalIgnoreCase), drive =>
            {
                bool off = false;
                foreach (var line in drive)
                {
                    bool there = IsHere(line.Full);
                    if (!there && !off)
                    {
                        long asked = Environment.TickCount64;
                        there = Exists(line.Full);
                        off = !there && Environment.TickCount64 - asked > 2000;
                    }
                    ReadNow(line, there);
                }
            });

        private void ReadNow(Line line, bool there)
        {
            if (there) Watch(line);
            var stamp = there ? StampOf(line.Full) : default;
            int read;
            lock (_gate)
            {
                // The file is the one that was read: a builder writes a file
                // and lists it at once.
                if (stamp != default && stamp == line.Stamp && line.Item != null && StateOf(line.Item) == ListedState.Whole) return;
                read = ++line.Reads;
            }
            var item = there ? Read(line.Full) : Away(line.Full ?? line.StoredPath);
            var state = StateOf(item);
            bool edited;
            lock (_gate)
            {
                if (read != line.Reads || !_lines.Contains(line)) return;
                if (line.Item == null)
                {
                    // A look at a file nobody asked for yet, which is of the
                    // group it is listed for. What it holds needs no memory.
                    if (state != ListedState.Whole || Same(GroupOf(item), line.Group)) return;
                }
                // Still gone, or still not to be read.
                else if (state is ListedState.Missing or ListedState.Unreadable && state == StateOf(line.Item))
                {
                    if (IsStuck(line) && PlaceOf(line) is { Trying: false } place) TryAgain(place, FirstWait);
                    return;
                }
                // Another program holds the file it saved a moment longer. What
                // it held stays as it was meanwhile.
                else if (state == ListedState.Unreadable && StateOf(line.Item) == ListedState.Whole && ++line.Held < 20)
                {
                    ReadAgain(line);
                    return;
                }
                line.Held = 0;
                line.Stamp = stamp;
                edited = Put(line, item);
                if (IsStuck(line)) TryAgain(PlaceOf(line), FirstWait);
            }
            Tell(edited);
        }

        // ─────────────────────────────────────────────
        //  Files that nothing tells of
        // ─────────────────────────────────────────────

        /// <summary>The shortest and the longest pause before such files are
        /// tried again, in milliseconds.</summary>
        private const int FirstWait = 5000, LongestWait = 5 * 60 * 1000;

        /// <summary>A drive or a share with such files. Each has tries of its
        /// own, so one that does not answer holds no other.</summary>
        private sealed class Place
        {
            /// <summary>Starts the next try.</summary>
            internal Timer Next;
            /// <summary>Whether a try runs now, and when the last one was
            /// over.</summary>
            internal bool Trying;
            internal long Tried;
            /// <summary>The pause that was asked for while a try
            /// ran.</summary>
            internal int Wait;
        }

        private readonly Dictionary<string, Place> _places = new(StringComparer.OrdinalIgnoreCase);

        private Place PlaceOf(Line line)
        {
            string root = Path.GetPathRoot(line.Full);
            if (_places.TryGetValue(root, out var place)) return place;
            place = new Place();
            place.Next = new Timer(_ => TryNow(place));
            return _places[root] = place;
        }

        /// <summary>Whether a file cannot be read and nothing will tell when
        /// it can: it is on a drive or a share that is away, or another
        /// program holds it.</summary>
        private bool IsStuck(Line line)
            => line.Item != null && line.Full != null && StateOf(line.Item) is var state
                && (state == ListedState.Unreadable || state == ListedState.Missing && line.Watched == null);

        /// <summary>Plans a try of a place's files, on a pool thread. More
        /// follow for as long as there is such a file, and with none nothing
        /// runs.</summary>
        private static void TryAgain(Place place, int wait)
        {
            // A try that runs plans the next one when it is over.
            if (place.Trying) place.Wait = Math.Min(place.Wait, wait);
            else place.Next.Change(wait, Timeout.Infinite);
        }

        /// <summary>Someone looks at the list, so a long pause ends. A card
        /// that shows a shell asks for it many times a second and leaves the
        /// pause as it is.</summary>
        private void TryForTheList()
        {
            foreach (var line in _lines)
                if (IsStuck(line) && PlaceOf(line) is { Trying: false } place && Environment.TickCount64 - place.Tried >= FirstWait) TryAgain(place, 0);
        }

        private void TryNow(Place place)
        {
            bool IsStuckHere(Line line) => IsStuck(line) && PlaceOf(line) == place;
            Line[] stuck;
            lock (_gate)
            {
                if (place.Trying) return;
                place.Trying = true;
                place.Wait = LongestWait;
                stuck = _lines.Where(IsStuckHere).ToArray();
            }
            long began = Environment.TickCount64;
            ReadThem(stuck);
            lock (_gate)
            {
                place.Trying = false;
                place.Tried = Environment.TickCount64;
                // A share that is off holds the thread for the whole try, so
                // the pause is ten times as long.
                if (_lines.Any(IsStuckHere)) place.Next.Change(Math.Min(place.Wait, Math.Max(FirstWait, 10 * (place.Tried - began))), Timeout.Infinite);
            }
        }
    }
}
