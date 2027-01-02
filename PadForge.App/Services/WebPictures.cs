using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PadForge.Common.Themes;

namespace PadForge.Services
{
    /// <summary>
    /// The pictures of the web controller's pages that are no file: a
    /// controller's art in a colorway, and the small pictures of the list of
    /// colorways. Each is made when a browser first asks for it, once however
    /// many ask at a time, and kept as the PNG file that goes out. When the
    /// kept ones are larger than <see cref="Most"/> together, the ones nobody
    /// has asked for the longest go.
    ///
    /// <para>They are made on threads of their own, two at a time. A page
    /// waits for the large ones, so these come first, and the small ones of a
    /// list take what the processor has to spare. A thread ends when nothing
    /// was asked for in a while, and the dispatcher that WPF gives every
    /// thread with a picture ends with it.</para>
    /// </summary>
    internal sealed class WebPictures
    {
        /// <summary>The most bytes the kept pictures have together.</summary>
        internal const long Most = 32L << 20;

        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

        private sealed class Entry
        {
            internal string Key;
            internal bool Small;
            internal Func<BitmapSource> Make;
            internal readonly TaskCompletionSource<byte[]> File = new(TaskCreationOptions.RunContinuationsAsynchronously);
            internal int Size;
            internal long Asked;
        }

        private readonly object _gate = new();
        private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
        private readonly Queue<Entry> _large = new(), _small = new();
        private readonly long _most;
        private readonly int _hands;
        private long _bytes, _asked;
        // The threads there are, and those of them that wait for work.
        private int _threads, _idle;

        internal WebPictures(long most = Most, int hands = 2) => (_most, _hands) = (most, hands);

        /// <summary>How many pictures were made so far.</summary>
        internal int Made { get; private set; }

        /// <summary>The picture of a name as a PNG file, made by
        /// <paramref name="make"/> when it is not kept. Null when that gives
        /// no picture or throws, and the next one who asks has it tried
        /// again.</summary>
        internal Task<byte[]> Get(string key, bool small, Func<BitmapSource> make)
        {
            lock (_gate)
            {
                if (!_entries.TryGetValue(key, out var entry))
                {
                    _entries[key] = entry = new Entry { Key = key, Small = small, Make = make };
                    (small ? _small : _large).Enqueue(entry);
                    if (_large.Count + _small.Count > _idle && _threads < _hands)
                    {
                        _threads++;
                        var thread = new Thread(Work) { IsBackground = true, Name = "Web pictures" };
                        thread.SetApartmentState(ApartmentState.STA);
                        thread.Start();
                    }
                    else Monitor.Pulse(_gate);
                }
                entry.Asked = ++_asked;
                return entry.File.Task;
            }
        }

        /// <summary>Lets go of every picture. Whoever waits for one gets
        /// none.</summary>
        internal void Clear()
        {
            Entry[] waiting;
            lock (_gate)
            {
                waiting = [.. _large, .. _small];
                _large.Clear();
                _small.Clear();
                _entries.Clear();
                _bytes = 0;
            }
            foreach (var entry in waiting) entry.File.TrySetResult(null);
        }

        private void Work()
        {
            try
            {
                while (Next() is { } entry)
                {
                    byte[] file = null;
                    Thread.CurrentThread.Priority = entry.Small ? ThreadPriority.BelowNormal : ThreadPriority.Normal;
                    try { file = ThemePicture.EncodePng(entry.Make()); }
                    // A picture of the user's can fail in the decoder in a
                    // dozen ways. The page then shows the controller's own look.
                    catch (Exception ex) { Debug.WriteLine($"[{nameof(WebPictures)}] {entry.Key}: {ex.Message}"); }
                    Keep(entry, file);
                    entry.File.TrySetResult(file);
                }
            }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }

        private Entry Next()
        {
            lock (_gate)
            {
                _idle++;
                while (_large.Count + _small.Count == 0)
                    if (!Monitor.Wait(_gate, Patience) && _large.Count + _small.Count == 0)
                    {
                        _idle--;
                        _threads--;
                        return null;
                    }
                _idle--;
                return _large.Count > 0 ? _large.Dequeue() : _small.Dequeue();
            }
        }

        private void Keep(Entry entry, byte[] file)
        {
            lock (_gate)
            {
                entry.Make = null;
                if (file != null) Made++;
                // The pictures were let go while this one was made.
                if (!_entries.TryGetValue(entry.Key, out var kept) || kept != entry) return;
                if (file == null)
                {
                    _entries.Remove(entry.Key);
                    return;
                }
                _bytes += entry.Size = file.Length;
                while (_bytes > _most)
                {
                    Entry oldest = null;
                    foreach (var other in _entries.Values)
                        if (other.Size > 0 && other != entry && (oldest == null || other.Asked < oldest.Asked)) oldest = other;
                    if (oldest == null) return;
                    _entries.Remove(oldest.Key);
                    _bytes -= oldest.Size;
                }
            }
        }
    }
}
