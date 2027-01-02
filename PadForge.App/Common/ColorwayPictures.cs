using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PadForge.Common.Shells;
using PadForge.Models3D;

namespace PadForge.Common
{
    /// <summary>The small pictures in the colorway list: the controller in
    /// each of its colorways. They are made when the list opens, one after
    /// another on a thread of their own, those the user looks at first, and
    /// kept. A picture of one of the user's files is made again when the
    /// file changed.</summary>
    internal static class ColorwayPictures
    {
        /// <summary>The room a picture has in a line of the list. It is made
        /// at twice that, for a screen at 200 percent.</summary>
        internal const int Width = 60, Height = 40;

        // The size the model is drawn at. The controller is cut out of it.
        private const int DrawWidth = 528, DrawHeight = 348;

        // With the user's file a picture was made of, whose own pictures can
        // take 24 MB. The list of the files holds it, and this does not.
        private static readonly ConcurrentDictionary<(string Family, string Id), (WeakReference<ShellDefinition> Of, ImageSource Picture)> s_made = new();

        // One list draws at a time.
        private static readonly object s_turn = new();

        // The number of the newest list, the thread that makes its pictures
        // and whether any were made since the memory was last given back.
        private static int s_list, s_used;
        private static Thread s_worker;

        /// <summary>What draws a colorway. A test puts its own here.</summary>
        internal static Func<string, string, BitmapSource> Draw = (family, id)
            => ControllerStill.Small(family, id, DrawWidth, DrawHeight);

        /// <summary>What gives the memory back. A test puts its own
        /// here.</summary>
        internal static Action Collect = () =>
        {
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        };

        /// <summary>Gives the lines the pictures that are made already and
        /// makes the others, until <paramref name="stop"/> says so. The next
        /// one is always the nearest to the line the user looks at, whose
        /// number <paramref name="at"/> tells on any thread. The lines are
        /// told on <paramref name="tell"/>'s thread.</summary>
        internal static void Fill(string family, IReadOnlyList<ColorwayChoice> choices, Func<int> at, Dispatcher tell, CancellationToken stop)
        {
            Interlocked.Increment(ref s_list);
            // The pictures of files that are on the list no more.
            foreach (var made in s_made)
                if (made.Value.Of?.TryGetTarget(out _) == false) s_made.TryRemove(made);
            var wanted = new List<(int Line, ColorwayChoice Choice)>();
            for (int i = 0; i < choices.Count; i++)
            {
                if (choices[i].Fault != ShellFault.None) continue;
                if (Kept(family, choices[i]) is { } kept) choices[i].Picture = kept;
                else wanted.Add((i, choices[i]));
            }
            if (wanted.Count == 0) return;
            var worker = new Thread(() =>
            {
                lock (s_turn)
                {
                    try
                    {
                        if (stop.IsCancellationRequested) return;
                        Volatile.Write(ref s_used, 1);
                        using var device = SceneDevice.Open();
                        var shared = wanted.Select(w => ColorwayChoices.PicturedOn(family, w.Choice)).Distinct().Select(Shared).ToArray();
                        while (wanted.Count > 0 && !stop.IsCancellationRequested)
                        {
                            int looked = at();
                            var next = wanted.MinBy(w => Math.Abs(w.Line - looked));
                            wanted.Remove(next);
                            var choice = next.Choice;
                            var picture = Kept(family, choice) ?? Make(family, choice);
                            if (picture != null) tell.BeginInvoke(DispatcherPriority.Background, () => choice.Picture = picture);
                        }
                        GC.KeepAlive(shared);
                    }
                    finally
                    {
                        // The drawing gave this thread a dispatcher, which
                        // ends with it.
                        Dispatcher.CurrentDispatcher.InvokeShutdown();
                    }
                }
            })
            { IsBackground = true, Name = "PadForge colorway pictures", Priority = ThreadPriority.BelowNormal };
            worker.SetApartmentState(ApartmentState.STA);
            Volatile.Write(ref s_worker, worker);
            worker.Start();
        }

        /// <summary>The list has closed. The pictures of a long one take
        /// some hundred megabytes to make, which the program would keep for
        /// a long while. They go back to Windows once the last picture is
        /// done, and not while a newer list is open. It stops the program for
        /// some 30 ms, once for a closing (105 colorways,
        /// 2026-12-31).</summary>
        internal static void Closed()
        {
            int list = Volatile.Read(ref s_list);
            var worker = Volatile.Read(ref s_worker);
            Task.Run(() =>
            {
                worker?.Join();
                if (list == Volatile.Read(ref s_list) && Interlocked.Exchange(ref s_used, 0) != 0) Collect();
            });
        }

        private static ImageSource Kept(string family, ColorwayChoice choice)
        {
            if (!s_made.TryGetValue((family, choice.Id), out var made)) return null;
            ShellDefinition of = null;
            if (made.Of != null && !made.Of.TryGetTarget(out of)) return null;
            return ReferenceEquals(of, FileOf(family, choice)) ? made.Picture : null;
        }

        /// <summary>The file a user's colorway is read from now. Another
        /// object once the file changed.</summary>
        private static ShellDefinition FileOf(string family, ColorwayChoice choice)
            => choice.IsFile ? ShellCatalog.Usable(family, choice.Id) : null;

        /// <summary>What all the pictures of a family are made from: its
        /// meshes, which a model holds, and the maps of its atlases. Both go
        /// with the last thing that uses them. Without a hold on them they
        /// were read again for each picture, which took up to three quarters
        /// of its time.</summary>
        private static object Shared(string family)
        {
            try
            {
                return (ControllerModelBase.Create(family, null, extraControls: true),
                    Enum.GetValues<ShellAtlas>().Select(atlas => ShellAtlasMap.For(family, atlas)).ToArray());
            }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine("[ColorwayPictures] " + family + ": " + error.Message);
                return null;
            }
        }

        private static ImageSource Make(string family, ColorwayChoice choice)
        {
            var of = FileOf(family, choice);
            if (choice.IsFile && of == null) return null;
            try
            {
                var picture = Shrink(StagePictures.Fit(Draw(ColorwayChoices.PicturedOn(family, choice), choice.Id)));
                if (picture != null) s_made[(family, choice.Id)] = (of == null ? null : new(of), picture);
                return picture;
            }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine("[ColorwayPictures] no picture of " + choice.Name + ": " + error.Message);
                return null;
            }
        }

        private static BitmapSource Shrink(BitmapSource picture)
        {
            if (picture == null) return null;
            double scale = Math.Min(1.0, Math.Min(Width * 2.0 / picture.PixelWidth, Height * 2.0 / picture.PixelHeight));
            var visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
            int w = Math.Max(1, (int)Math.Round(picture.PixelWidth * scale)), h = Math.Max(1, (int)Math.Round(picture.PixelHeight * scale));
            using (var dc = visual.RenderOpen()) dc.DrawImage(picture, new System.Windows.Rect(0, 0, w, h));
            var small = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            small.Render(visual);
            small.Freeze();
            return small;
        }

        /// <summary>Forgets every picture, for a test.</summary>
        internal static void Forget() => s_made.Clear();
    }
}
