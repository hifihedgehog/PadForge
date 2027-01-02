using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PadForge.Models3D;
using PadForge.Views;

namespace PadForge.Common.Shells
{
    /// <summary>
    /// Puts a controller's flat 2D picture together in any colorway. The art
    /// scripts draw the picture once, in the controller's first colorway, and
    /// keep beside it what each pixel is made of (<see cref="FlatArt"/>).
    /// tools/flat_look.py does the same as this class, to look at.
    ///
    /// <para>For each pixel its two paints are worked out and mixed. A paint
    /// in a fixed color is that color. A paint of a region has the color the
    /// colorway gives the region (<see cref="ShellRegions.ColorOf"/>), and
    /// its own plain color when there is none. A light sign can have a dark
    /// one for a part that the colorway makes light. Where the pixel shows a
    /// place of that region, the colorway's pictures lie over the color: the
    /// front picture, then the back one, both read at the place on the model
    /// as one looks straight at its front, and then the layout picture, read
    /// at the place on the atlas. The fine shading of the model has no part
    /// in this. Then the color is lifted, so that black is the charcoal of
    /// the flat pictures, and the paint's step is laid on.</para>
    ///
    /// <para>A sign that the colorway leaves out gives way to what it is
    /// printed on. Where the colorway brings a picture of the signs, every
    /// sign that is painted there gives way, and the picture's own lies over
    /// that, in the colorway's color for its region or in its own.</para>
    ///
    /// <para>Any thread may call this. The work is spread over the
    /// processors, and the result is frozen. A picture stands in memory as
    /// long as somebody shows it. What was used last is kept for
    /// <see cref="Seconds"/> seconds, so that the next colorway and the next
    /// picture of the same one are quick, and it takes no more room than
    /// <see cref="Most"/>.</para>
    /// </summary>
    internal static class FlatPicture
    {
        /// <summary>Whether a picture of a 2D folder changes with the
        /// colorway. Nothing is made for the answer.</summary>
        internal static bool Has(string folder, string file) => FlatArt.Of(folder)?.PaintsOf(NameOf(file)) != null;

        /// <summary>The picture of a file of a 2D folder in a colorway,
        /// frozen: a look the model brings itself, a shell of the catalog or
        /// a file of the user's, by its id. Null when the file shows it as it
        /// is: nothing of it changes with the colorway, or the id is that of
        /// the look the file has or none of this family's. Whoever asks for a
        /// picture while it is made waits for it and gets the same
        /// one.</summary>
        internal static BitmapSource Of(string folder, string file, string family, string look)
        {
            string name = NameOf(file);
            if (FlatArt.Of(folder)?.PaintsOf(name) is not { } paints || ShellOf(family, look) is not { } shell) return null;
            Made made;
            lock (s_made)
            {
                var key = (folder + "/" + name, shell.Family, look);
                if (!s_made.TryGetValue(key, out made)) s_made[key] = made = new Made(ShellCatalog.IsUserId(look));
            }
            lock (made)
            {
                if (made.In(shell) is not { } picture)
                {
                    if ((picture = Compose(folder + "/" + name, 1, paints, shell)) == null) return null;
                    made.Take(picture, shell);
                }
                Recent.Keep(picture, 4L * picture.PixelWidth * picture.PixelHeight);
                return picture;
            }
        }

        /// <summary>Every picture of a folder that changes with the
        /// colorway, in one, by file. They are made on a thread of their own.
        /// The answer is there at once when somebody shows them all already,
        /// and it is empty when the colorway cannot be shown.</summary>
        internal static Task<Dictionary<string, BitmapSource>> Prepare(string folder, string family, string look)
        {
            var made = new Dictionary<string, BitmapSource>(StringComparer.OrdinalIgnoreCase);
            if (FlatArt.Of(folder) is not { } art || ShellOf(family, look) is not { } shell) return Task.FromResult(made);
            foreach (string name in art.Names)
                if (Standing(folder + "/" + name, shell, look) is { } picture) made[name + ".png"] = picture;
            if (made.Count == art.Names.Count) return Task.FromResult(made);

            var done = new TaskCompletionSource<Dictionary<string, BitmapSource>>(TaskCreationOptions.RunContinuationsAsynchronously);
            Start(() =>
            {
                try
                {
                    foreach (string name in art.Names)
                        if (Of(folder, name, family, look) is { } picture) made[name + ".png"] = picture;
                }
                finally { done.TrySetResult(made); }
            });
            return done.Task;
        }

        /// <summary>A picture that somebody shows, or null. One that is being
        /// made is not waited for.</summary>
        private static BitmapSource Standing(string name, ShellDefinition shell, string look)
        {
            Made made;
            lock (s_made)
                if (!s_made.TryGetValue((name, shell.Family, look), out made)) return null;
            if (!Monitor.TryEnter(made)) return null;
            try { return made.In(shell); }
            finally { Monitor.Exit(made); }
        }

        /// <summary>The same picture small: of each <paramref name="every"/>
        /// pixels across and down the middle one. Such a picture is not
        /// kept.</summary>
        internal static BitmapSource Small(string folder, string file, string family, string look, int every)
            => FlatArt.Of(folder)?.PaintsOf(NameOf(file)) is { } paints && ShellOf(family, look) is { } shell
                ? Compose(folder + "/" + NameOf(file), every, paints, shell) : null;

        /// <summary>The recipe a controller's flat picture is put together
        /// with for an appearance id. Null for the look the files have and
        /// for an id that is none of this family's.</summary>
        internal static ShellDefinition ShellOf(string family, string look)
        {
            family = ColorwayChoices.LentBy(ColorwayChoices.KeyOf(family), look);
            return ControllerModelBase.HasOwnAppearance(family, look) ? ShellCatalog.FlatLook(family, look) : ShellCatalog.Usable(family, look);
        }

        // ─────────────────────────────────────────────
        //  The art's path with a colorway
        // ─────────────────────────────────────────────

        /// <summary>The path of a picture of the 2D art in a colorway, for
        /// <see cref="Load"/>: the file's own, and the appearance id behind a
        /// question mark, which no file's name can have. It is the file's own
        /// path where the file shows the colorway as it is. No recipe of the
        /// catalog is read for it.</summary>
        internal static string PathIn(string path, string look)
        {
            string folder = StagePictures.FolderOf(path);
            if (string.IsNullOrEmpty(look) || !Has(folder, path)) return path;
            look = ColorwayChoices.DrawnId(folder, look);
            string family = ColorwayChoices.LentBy(ColorwayChoices.FamilyOf(folder), look);
            bool drawn = ShellCatalog.IsUserId(look) ? ShellCatalog.Usable(family, look) != null
                : ControllerModelBase.HasOwnAppearance(family, look) ? ShellCatalog.HasFlatLook(family, look) : ShellCatalog.IsShell(family, look);
            return drawn ? path + "?" + look : path;
        }

        /// <summary>The colorway in such a path, or null for the file as it
        /// is.</summary>
        internal static string LookIn(string path) => path?.IndexOf('?') is > 0 and int mark ? path.Substring(mark + 1) : null;

        /// <summary>The picture of a path, with a colorway or without. A
        /// colorway that cannot be shown leaves the file as it is.</summary>
        internal static BitmapSource Load(string path)
        {
            if (LookIn(path) is not { } look) return EmbeddedBitmaps.Load(path);
            string file = path.Substring(0, path.IndexOf('?')), folder = StagePictures.FolderOf(file);
            return Of(folder, file, ColorwayChoices.FamilyOf(folder), look) ?? EmbeddedBitmaps.Load(file);
        }

        private static string NameOf(string file) => Path.GetFileNameWithoutExtension(file) ?? string.Empty;

        // ─────────────────────────────────────────────
        //  What is kept
        // ─────────────────────────────────────────────

        /// <summary>How long what a picture is made of stays after its last
        /// use, in seconds.</summary>
        private const int Seconds = 20;

        /// <summary>The most room in bytes of what stays. The maps of any
        /// controller and a colorway with a picture on every side fit
        /// in.</summary>
        internal const long Most = 96L << 20;

        private static readonly Dictionary<(string Picture, string Family, string Look), Made> s_made = new();

        /// <summary>A finished picture as long as somebody has it, and the
        /// recipe it was made with. One of the user's files that was saved
        /// again is another recipe under the same id.</summary>
        private sealed class Made(bool isFile)
        {
            private WeakReference<BitmapSource> _picture;
            private WeakReference<ShellDefinition> _shell;

            internal BitmapSource In(ShellDefinition shell)
                => _picture != null && _picture.TryGetTarget(out var picture)
                   && (!isFile || _shell.TryGetTarget(out var from) && ReferenceEquals(from, shell)) ? picture : null;

            internal void Take(BitmapSource picture, ShellDefinition shell)
            {
                _picture = new(picture);
                _shell = new(shell);
            }
        }

        /// <summary>The maps and the colorways somebody uses, by the name of
        /// a picture with the step of its pixels and by the family with the
        /// look.</summary>
        private static readonly Dictionary<object, PixelStock> s_stock = new();

        /// <summary>What stands under a key and still fits, or a new one. The
        /// caller uses it until it calls <see cref="Leave"/>.</summary>
        private static T Use<T>(object key, Func<T, bool> fits, Func<T> make) where T : PixelStock
        {
            lock (s_stock)
            {
                if (!s_stock.TryGetValue(key, out var stock) || !fits((T)stock))
                {
                    s_stock[key] = stock = make();
                    stock.Key = key;
                }
                stock.Users++;
                return (T)stock;
            }
        }

        private static void Leave(PixelStock stock)
        {
            lock (s_stock)
            {
                if (--stock.Users > 0) return;
                if (s_stock.TryGetValue(stock.Key, out var standing) && ReferenceEquals(standing, stock)) s_stock.Remove(stock.Key);
            }
            stock.Free();
        }

        /// <summary>Lets go of everything that is kept for the next
        /// picture.</summary>
        internal static void Forget() => Recent.End();

        /// <summary>Holds what was used last, up to <see cref="Most"/> bytes,
        /// until <see cref="Seconds"/> seconds after the last use. Its clock
        /// runs once after each use and not while nothing is asked
        /// for.</summary>
        private static class Recent
        {
            private static readonly LinkedList<(object What, long Size)> s_held = new();
            private static readonly Timer s_end = new(static _ => End());

            internal static void Keep(object what, long size)
            {
                lock (s_held)
                {
                    if (what is PixelStock stock)
                        lock (s_stock) stock.Users++;
                    long all = size;
                    for (var node = s_held.First; node != null;)
                    {
                        var next = node.Next;
                        if (ReferenceEquals(node.Value.What, what) || (all += node.Value.Size) > Most) Drop(node);
                        node = next;
                    }
                    s_held.AddFirst((what, size));
                    s_end.Change(Seconds * 1000, Timeout.Infinite);
                }
            }

            internal static void End()
            {
                lock (s_held)
                    while (s_held.First is { } node) Drop(node);
            }

            private static void Drop(LinkedListNode<(object What, long Size)> node)
            {
                s_held.Remove(node);
                if (node.Value.What is PixelStock stock) Leave(stock);
            }
        }

        // ─────────────────────────────────────────────
        //  What a colorway brings
        // ─────────────────────────────────────────────

        /// <summary>A recipe made ready: the color of each region, as it is
        /// and as the flat pictures show it, and its pictures, each read when
        /// something first asks for it. One that the recipe does not bring is
        /// null.</summary>
        private sealed class Dress : PixelStock
        {
            internal readonly ShellDefinition Shell;
            internal readonly Vector3?[] Colors = new Vector3?[ShellRegions.Names.Length], Lifted = new Vector3?[ShellRegions.Names.Length];
            internal readonly bool[] Gone = new bool[ShellRegions.Names.Length];
            internal readonly Lazy<Side> Front, Back, Layout, Signs;

            internal Dress(ShellDefinition shell)
            {
                Shell = shell;
                for (int r = 1; r < ShellRegions.Names.Length; r++)
                {
                    Gone[r] = ShellRegions.LeavesOut(shell, r);
                    if (ShellRegions.ColorOf(shell, r) is not { } color) continue;
                    Colors[r] = new Vector3(color.R, color.G, color.B);
                    Lifted[r] = Lift(Colors[r].Value);
                }
                Front = Read(shell.Front?.Bytes);
                Back = Read(shell.Back?.Bytes, mirrored: true);
                Layout = Read(shell.LayoutBytes);
                Signs = Read(shell.SignsBytes);
            }

            private static Lazy<Side> Read(byte[] bytes, bool mirrored = false)
                => bytes == null ? null : new(() => BoundedBitmap.BlockFromBytes(bytes, ShellComposer.PictureSide, ShellComposer.PictureSide, ShellComposer.LongestSide,
                    out int width, out int height) is { } texels ? new Side(texels, width, height, mirrored) : throw new FormatException("It brings a picture that is none."));

            /// <summary>What was read.</summary>
            private IEnumerable<PixelBlock> Blocks => new[] { Front, Back, Layout, Signs }.Where(side => side is { IsValueCreated: true }).Select(side => side.Value.Texels);

            internal override long Size => Blocks.Sum(block => block.Size);

            internal override void Free()
            {
                foreach (var block in Blocks) block.Free();
            }
        }

        /// <summary>One of a recipe's pictures. The back's runs from right to
        /// left.</summary>
        private sealed record Side(PixelBlock Texels, int Width, int Height, bool Mirrored)
        {
            internal Vector4 At(Vector2 place) => ShellComposer.Side.At(Texels.Pixels, Width, Height, Mirrored, place);
        }

        // ─────────────────────────────────────────────
        //  The picture
        // ─────────────────────────────────────────────

        /// <summary>A paint in a colorway.</summary>
        private struct Coat
        {
            internal int Region;
            internal float Step;
            /// <summary>The color of its region, and the finished one where
            /// nothing lies on it.</summary>
            internal Vector3 Color, Ready;
            internal bool IsGone, IsSign, OnFront, OnBack, OnLayout;
        }

        private static bool IsSign(int region) => region is >= ShellRegions.IndexOfSigns and <= ShellRegions.IndexOfArrows;

        /// <summary>Whether dark print shows better on a color than light
        /// print (flat_art.is_light).</summary>
        private static bool IsLight(Vector3? color) => color is { } on && Vector3.Dot(on, new Vector3(0.299f, 0.587f, 0.114f)) > 120;

        /// <summary>Puts a picture together, or answers null when something
        /// of it cannot be read.</summary>
        private static BitmapSource Compose(string name, int every, FlatArt.Paint[] paints, ShellDefinition shell)
        {
            var sheet = Use((name, every), static _ => true, () => new FlatArt.Sheet("2DModels/" + name, every));
            var dress = Use((shell.Family, shell.Id), d => ReferenceEquals(d.Shell, shell), () => new Dress(shell));
            try
            {
                var coats = new Coat[paints.Length];
                bool front = false, back = false, layout = false;
                for (int i = 0; i < paints.Length; i++)
                {
                    int region = paints[i].Region;
                    var color = dress.Colors[region] ?? (IsLight(dress.Colors[paints[i].On]) ? paints[i].Dark : paints[i].Color);
                    coats[i] = new Coat
                    {
                        Region = region,
                        Step = paints[i].Step,
                        Color = color,
                        Ready = region == 0 ? color : Stepped(Lift(color), paints[i].Step),
                        IsGone = dress.Gone[region],
                        IsSign = IsSign(region),
                        OnFront = ShellComposer.LiesOn(shell.Front, region),
                        OnBack = ShellComposer.LiesOn(shell.Back, region),
                        OnLayout = region != 0 && dress.Layout != null,
                    };
                    front |= coats[i].OnFront;
                    back |= coats[i].OnBack;
                    layout |= coats[i].OnLayout;
                }

                // Everything that is not in memory yet is read at once, each
                // file on a thread of its own.
                var reads = new List<Action>();
                void Want<T>(Lazy<T> what, bool wanted)
                {
                    if (wanted && !what.IsValueCreated) reads.Add(() => _ = what.Value);
                }
                Want(sheet.Shares, true);
                Want(sheet.Front, front || back);
                Want(sheet.Atlas, layout);
                Want(sheet.Signs, dress.Signs != null);
                Want(dress.Front, front);
                Want(dress.Back, back);
                Want(dress.Layout, layout);
                Want(dress.Signs, dress.Signs != null);
                Together(reads);

                BitmapSource picture = null;
                Paint(new Layers(sheet.Shares.Value, front || back ? sheet.Front.Value : null, layout ? sheet.Atlas.Value : null,
                    dress.Signs == null ? null : sheet.Signs.Value, dress, coats), made => picture = made);
                Recent.Keep(dress, dress.Size);
                Recent.Keep(sheet, sheet.Size);
                return picture;
            }
            // A picture from a file can fail in the decoder in a dozen ways.
            // The view then shows the file as it is.
            catch (Exception ex)
            {
                Debug.WriteLine($"[{nameof(FlatPicture)}] {name} in {shell.Id}: {ex.Message}");
                return null;
            }
            finally
            {
                Leave(dress);
                Leave(sheet);
            }
        }

        /// <summary>What a picture is put together from: its maps, of which
        /// one that is not needed or not there is null, and the
        /// colorway.</summary>
        private sealed record Layers(FlatArt.Map Shares, FlatArt.Map Front, FlatArt.Map Atlas, FlatArt.Map Signs, Dress Dress, Coat[] Coats);

        private static unsafe void Paint(Layers layers, Action<BitmapSource> done)
        {
            int width = layers.Shares.Width, height = layers.Shares.Height;
            // The picture takes a copy. What is transparent stays 0.
            uint* made = (uint*)NativeMemory.AllocZeroed((nuint)width * (nuint)height, sizeof(uint));
            try
            {
                Parallel.For(0, height, y => Row(layers, new Span<uint>(made + (long)y * width, width), y * width));
                Together(new List<Action>
                {
                    () =>
                    {
                        var picture = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, (IntPtr)made, width * height * 4, width * 4);
                        picture.Freeze();
                        done(picture);
                    },
                });
            }
            finally { NativeMemory.Free(made); }
        }

        private static void Row(Layers layers, Span<uint> made, int from)
        {
            var coats = layers.Coats;
            var dress = layers.Dress;
            var pixels = layers.Shares.Pixels.Slice(from, made.Length);
            for (int x = 0; x < pixels.Length; x++)
            {
                uint pixel = pixels[x];
                if (pixel >> 24 == 0) continue;
                ref Coat first = ref coats[pixel >> 16 & 255], second = ref coats[pixel >> 8 & 255];
                uint sign = layers.Signs == null ? 0 : layers.Signs.Pixels[from + x];
                int printed = (int)(sign >> 26);
                if (!IsSign(printed) || dress.Gone[printed]) printed = 0;

                // A sign that goes leaves the other paint alone.
                float share = (pixel & 255) * (1 / 255f);
                if (first.IsGone || printed != 0 && first.IsSign) share = 0;
                else if (second.IsGone || printed != 0 && second.IsSign) share = 1;

                Vector3 color;
                if (share <= 0) color = Laid(layers, ref second, from + x, out var only) ? Stepped(only, second.Step) : second.Ready;
                else if (share >= 1) color = Laid(layers, ref first, from + x, out var only) ? Stepped(only, first.Step) : first.Ready;
                else
                {
                    // Two shades of one region share what lies on it.
                    bool isLaid = Laid(layers, ref first, from + x, out var top), isLaidToo = isLaid;
                    var under = top;
                    if (second.Region != first.Region || second.Color != first.Color) isLaidToo = Laid(layers, ref second, from + x, out under);
                    color = (isLaid ? Stepped(top, first.Step) : first.Ready) * share + (isLaidToo ? Stepped(under, second.Step) : second.Ready) * (1 - share);
                }

                if (printed != 0 && dress.Signs.Value.At(PlaceOf(sign)) is { W: > 0 } own)
                    color = (dress.Lifted[printed] ?? Lift(own.AsVector3() / own.W)) * own.W + color * (1 - own.W);
                made[x] = pixel & 0xFF000000 | ShellComposer.Texel(color);
            }
        }

        /// <summary>The color of a paint at a pixel with the colorway's
        /// pictures over it, lifted. False where none of them covers
        /// it.</summary>
        private static bool Laid(Layers layers, ref Coat coat, int i, out Vector3 color)
        {
            color = coat.Color;
            bool laid = false;
            if ((coat.OnFront || coat.OnBack) && layers.Front != null)
            {
                uint on = layers.Front.Pixels[i];
                if (on >> 26 == coat.Region || on >> 26 == FlatArt.Any)
                {
                    var place = PlaceOf(on);
                    if (coat.OnFront) laid |= Over(layers.Dress.Front.Value.At(place), ref color);
                    if (coat.OnBack) laid |= Over(layers.Dress.Back.Value.At(place), ref color);
                }
            }
            if (coat.OnLayout && layers.Atlas != null)
            {
                uint at = layers.Atlas.Pixels[i];
                if (at >> 26 == coat.Region) laid |= Over(layers.Dress.Layout.Value.At(PlaceOf(at)), ref color);
            }
            if (laid) color = Lift(color);
            return laid;
        }

        private static bool Over(Vector4 top, ref Vector3 under)
        {
            if (top.W <= 0) return false;
            under = top.AsVector3() + under * (1 - top.W);
            return true;
        }

        private static Vector2 PlaceOf(uint place) => new Vector2(place >> 13 & FlatArt.Places, place & FlatArt.Places) / FlatArt.Places;

        /// <summary>A paint's step on a color that is lifted already: toward
        /// white above zero and toward black below it.</summary>
        private static Vector3 Stepped(Vector3 color, float step)
            => step >= 0 ? color + (new Vector3(255) - color) * step : color * (1 + step);

        /// <summary>How much lighter black is drawn than it is.</summary>
        private const float LiftOfBlack = 0.184f;

        /// <summary>A real color as the flat pictures show it. In OKLab the
        /// lightness L becomes L + LIFT * (1 - L)^2 and the two color axes
        /// stay (flat_art.lift).</summary>
        internal static Vector3 Lift(Vector3 color)
        {
            // From red, green and blue to the three cone responses.
            var cones = Vector128.Create(0.4122214708f, 0.2119034982f, 0.0883024619f, 0) * Linear(color.X)
                      + Vector128.Create(0.5363325363f, 0.6806995451f, 0.2817188376f, 0) * Linear(color.Y)
                      + Vector128.Create(0.0514459929f, 0.1073969566f, 0.6299787005f, 0) * Linear(color.Z);
            cones = Vector128.Exp(Vector128.Log(cones) * (1 / 3f));
            // A change of the lightness alone moves all three by the same
            // amount.
            float dark = 1 - Vector128.Dot(cones, Vector128.Create(0.2104542553f, 0.7936177850f, -0.0040720468f, 0));
            cones += Vector128.Create(LiftOfBlack * dark * dark);
            cones = cones * cones * cones;
            var light = Vector128.Create(4.0767416621f, -1.2684380046f, -0.0041960863f, 0) * cones.GetElement(0)
                      + Vector128.Create(-3.3077115913f, 2.6097574011f, -0.7034186147f, 0) * cones.GetElement(1)
                      + Vector128.Create(0.2309699292f, -0.3413193965f, 1.7076147010f, 0) * cones.GetElement(2);
            light = Vector128.Min(Vector128.Max(light, Vector128<float>.Zero), Vector128<float>.One);
            var high = Vector128.Exp(Vector128.Log(light) * (1 / 2.4f)) * 1.055f - Vector128.Create(0.055f);
            return (Vector128.ConditionalSelect(Vector128.LessThanOrEqual(light, Vector128.Create(0.0031308f)), light * 12.92f, high) * 255).AsVector3();
        }

        /// <summary>The linear light of a stored value from 0 to 255, read
        /// between the two whole values beside it.</summary>
        private static float Linear(float stored)
        {
            int whole = (int)stored;
            return s_linear[whole] + (s_linear[whole + 1] - s_linear[whole]) * (stored - whole);
        }

        private static readonly float[] s_linear = MakeLinear();

        private static float[] MakeLinear()
        {
            var made = new float[257];
            for (int i = 0; i < 256; i++)
            {
                double v = i / 255.0;
                made[i] = (float)(v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4));
            }
            made[256] = made[255];
            return made;
        }

        // ─────────────────────────────────────────────
        //  Its threads
        // ─────────────────────────────────────────────

        /// <summary>Does some things at once, each on a thread of its own,
        /// and waits for them. On a thread that has a dispatcher already the
        /// first is done right there.</summary>
        private static void Together(List<Action> works)
        {
            Exception fault = null;
            void Try(Action work)
            {
                try { work(); }
                catch (Exception ex) { fault = ex; }
            }
            bool here = Dispatcher.FromThread(Thread.CurrentThread) != null;
            var threads = new List<Thread>();
            for (int i = here ? 1 : 0; i < works.Count; i++)
            {
                var work = works[i];
                threads.Add(Start(() => Try(work)));
            }
            if (here && works.Count > 0) Try(works[0]);
            foreach (var thread in threads) thread.Join();
            if (fault != null) ExceptionDispatchInfo.Throw(fault);
        }

        /// <summary>A picture is a dispatcher object, and reading or making
        /// one gives the thread a dispatcher with a hidden window. The thread
        /// ends with it, where a thread of the pool would keep it. It works
        /// with the priority of the one that asks.</summary>
        private static Thread Start(Action work)
        {
            var thread = new Thread(() =>
            {
                try { work(); }
                finally { Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown(); }
            })
            { IsBackground = true, Name = "Flat picture", Priority = Thread.CurrentThread.Priority };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return thread;
        }
    }
}
