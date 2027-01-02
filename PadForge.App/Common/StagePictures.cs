using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Models2D;
using PadForge.Models3D;

namespace PadForge.Common
{
    /// <summary>The picture of a controller on its Home card's stage (#574,
    /// the world-class pass): what the controller's own page shows for its
    /// preset, in the finish chosen on that page, with a gray copy for a
    /// controller that is not forging. While the page shows the 3D view the
    /// picture is a still of the 3D model, and while it shows the 2D view
    /// it is the 2D art.
    ///
    /// <para>The rule for which controllers have a picture is the page's:
    /// an Xbox and a PlayStation controller always have a body, and where
    /// their preset is unknown they have their family's oldest one, as the
    /// page draws it. A Nintendo and an Extended controller have one only
    /// when PadForge ships that controller's own art, since another
    /// family's body under their name would be wrong. A Keyboard + Mouse, a
    /// MIDI and a VR controller have none, and the card shows the type's
    /// symbol.</para></summary>
    internal static class StagePictures
    {
        /// <summary>The art's path for a preset of a type, or empty when the
        /// type has no picture. <paramref name="finishOf"/> answers the
        /// finish chosen for a family of art, or null for none. The path has
        /// the finish in it (<see cref="Shells.FlatPicture.PathIn"/>).</summary>
        internal static string PathFor(string profileId, VirtualControllerType type, Func<string, string> finishOf)
        {
            if (!HasBody(profileId, type)) return string.Empty;
            var (folder, _) = HMaestroProfileCatalog.ResolveAssetFolders(profileId, type);
            return Shells.FlatPicture.PathIn(BasePath(folder), finishOf?.Invoke(Shells.ColorwayChoices.FamilyOf(folder)));
        }

        /// <summary>A controller's other ids: the same pad on another link
        /// or through its own dongle, each with the preset whose body is
        /// its own. A preset is one device on one link, so these ids are in
        /// no preset, and a Steam Controller on Bluetooth had no picture
        /// where a Sony or a Microsoft pad had one on either link (owner,
        /// 2026-11-14). The ids and what each is are SDL's
        /// (src/joystick/controller_list.h).</summary>
        internal static readonly IReadOnlyDictionary<(ushort Vendor, ushort Product), string> SameController =
            new Dictionary<(ushort Vendor, ushort Product), string>
            {
                // The 2015 Steam Controller: its first hardware, Bluetooth
                // in both firmwares, and its wireless dongle.
                [(0x28DE, 0x1101)] = "steam-controller",
                [(0x28DE, 0x1105)] = "steam-controller",
                [(0x28DE, 0x1106)] = "steam-controller",
                [(0x28DE, 0x1142)] = "steam-controller",
                // The 2026 Steam Controller: Bluetooth and its two dongles.
                [(0x28DE, 0x1303)] = "steam-controller-2",
                [(0x28DE, 0x1304)] = "steam-controller-2",
                [(0x28DE, 0x1305)] = "steam-controller-2",
                // A DualShock 4 through Sony's wireless adaptor.
                [(0x054C, 0x0BA0)] = "dualshock-4-v2",
                // An Xbox One S pad on Bluetooth with its first firmware
                // and with its Bluetooth LE one.
                [(0x045E, 0x02E0)] = "xbox-one-s-bt",
                [(0x045E, 0x0B20)] = "xbox-one-s-bt",
                // The Adaptive Controller on Bluetooth and Bluetooth LE.
                [(0x045E, 0x0B0C)] = "xbox-adaptive",
                [(0x045E, 0x0B21)] = "xbox-adaptive",
            };

        /// <summary>The picture of a device on the Devices page: the art
        /// folder and the 3D model of the first preset in the catalog that
        /// has the device's own vendor and product ids and art of its own,
        /// or of the preset the device is on another link
        /// (<see cref="SameController"/>). Nothing for a device no such
        /// preset names, since another controller's body under its name
        /// would be wrong. A preset whose ids cannot be read names no
        /// device.</summary>
        internal static (string Folder, string Family) ForDevice(ushort vendorId, ushort productId)
        {
            if (vendorId == 0 && productId == 0) return (null, null);
            if (SameController.TryGetValue((vendorId, productId), out string same))
            {
                var (folder, family) = HMaestroProfileCatalog.ResolveAssetFolders(same, VirtualControllerType.Xbox, out bool own);
                if (own) return (folder, family);
            }
            foreach (var preset in HMaestroProfileCatalog.AllProfiles)
            {
                try
                {
                    if (preset.VendorId != vendorId || preset.ProductId != productId) continue;
                }
                catch (Exception error) when (error is FormatException or OverflowException or ArgumentException)
                {
                    continue;
                }
                var (folder, family) = HMaestroProfileCatalog.ResolveAssetFolders(preset.Id, VirtualControllerType.Xbox, out bool own);
                if (own) return (folder, family);
            }
            return (null, null);
        }

        /// <summary>The first finish of a family's 3D model, or null for a
        /// family that lists no finish.</summary>
        internal static string FirstFinish(string family) => ControllerStill.FinishFor(family, null);

        /// <summary>Whether a controller of this preset and type has a body
        /// to show: the rule in this class's summary.</summary>
        internal static bool HasBody(string profileId, VirtualControllerType type)
        {
            if (type is VirtualControllerType.Xbox or VirtualControllerType.PlayStation) return true;
            if (type is not (VirtualControllerType.Nintendo or VirtualControllerType.Extended)) return false;
            return HMaestroProfileCatalog.HasDedicatedArt(profileId, type);
        }

        /// <summary>The 3D model a preset of a type is drawn with, and the
        /// finish it takes: the family's own name for the choice
        /// <paramref name="finishOf"/> answers, or its first. A null family
        /// when the type has no picture.</summary>
        internal static (string Family, string Finish) StillFor(string profileId, VirtualControllerType type, Func<string, string> finishOf)
        {
            if (!HasBody(profileId, type)) return (null, null);
            var (_, family) = HMaestroProfileCatalog.ResolveAssetFolders(profileId, type);
            return (family, ControllerStill.FinishFor(family, finishOf?.Invoke(family)));
        }

        /// <summary>A still, and the model it was drawn from. A model in a
        /// finish of its own is kept (<paramref name="Live"/>). One in a
        /// shell is lent (<paramref name="Lent"/>): its pictures take some
        /// 40 MB, there are shells without number, and so it lasts only as
        /// long as a card shows it.</summary>
        private readonly record struct Still(ImageSource Color, ImageSource Gray, StillMark[] Marks, StillMark[] MarksWithoutExtras,
            LiveModel Live, WeakReference<LiveModel> Lent)
        {
            internal LiveModel Model => Live ?? (Lent != null && Lent.TryGetTarget(out var lent) ? lent : null);
            internal bool IsModelLetGo => Lent != null && !Lent.TryGetTarget(out _);
        }

        private static readonly ConcurrentDictionary<(string, string), Still> s_stills = new();

        /// <summary>How many times in a row a model could not be drawn. Gone
        /// once its still is made.</summary>
        private static readonly ConcurrentDictionary<(string, string), int> s_failed = new();

        /// <summary>What draws a model's still. A test puts its own here.</summary>
        internal static Func<string, string, BitmapSource> DrawStill = ControllerStill.Render;

        /// <summary>The still of a family's model in a finish, as the stage
        /// shows it, when it has been made. A model that could not be drawn
        /// in three tries has been made too, as nothing, and the stage keeps
        /// its 2D art.</summary>
        internal static bool TryGetStill(string family, string finish, out ImageSource color, out ImageSource gray)
        {
            bool made = s_stills.TryGetValue((family, finish ?? string.Empty), out var still);
            color = still.Color;
            gray = still.Gray;
            return made;
        }

        /// <summary>Where each control of a preset is drawn on its model's
        /// still, in parts of the still's width and height: every control
        /// the still marks, less the model's extra controls when the preset
        /// lacks them (ControllerModelBase.HasExtraControls). The same list
        /// for every ask, so a card that asks again sees no change. Nothing
        /// for a still that has not been made or could not be.</summary>
        internal static IReadOnlyList<StillMark> StillMarksFor(string family, string finish, string profileId)
        {
            if (!s_stills.TryGetValue((family, finish ?? string.Empty), out var still)) return StillMarks.None;
            var marks = ControllerModelBase.HasExtraControls(family, profileId) ? still.Marks : still.MarksWithoutExtras;
            return marks ?? StillMarks.None;
        }

        /// <summary>The model a still was drawn from, frozen, for a card to
        /// show moving (<see cref="LiveModel"/>), or null: for a still not
        /// made yet, for a model whose parts could not be frozen, and for one
        /// that was let go (<see cref="IsModelLetGo"/>).</summary>
        internal static LiveModel LiveModelFor(string family, string finish)
            => s_stills.TryGetValue((family, finish ?? string.Empty), out var still) ? still.Model : null;

        /// <summary>Whether a still stands whose model was let go, since no
        /// card showed it any longer. <see cref="MakeStill"/> makes both
        /// again.</summary>
        internal static bool IsModelLetGo(string family, string finish)
            => s_stills.TryGetValue((family, finish ?? string.Empty), out var still) && still.IsModelLetGo;

        /// <summary>Makes a model's still: draws the model, cuts the
        /// picture to the controller, fits it to the stage and makes its
        /// gray copy, once for each model and finish, and again for a card
        /// that asks for a model that was let go. A model takes up to
        /// a second and a half to draw, so the interface asks through
        /// <see cref="MakeStillOnAWorker"/>. One that fails, as while the
        /// displays are set up after sign-in, leaves nothing the first two
        /// times, and the card asks again. Returns the live model it made,
        /// which whoever asked holds until the cards have it, or
        /// null.</summary>
        internal static LiveModel MakeStill(string family, string finish)
        {
            var key = (family, finish ?? string.Empty);
            if (s_stills.TryGetValue(key, out var stands) && !stands.IsModelLetGo) return null;
            BitmapSource fit = null;
            StillMark[] marks = StillMarks.None, withoutExtras = StillMarks.None;
            LiveModel live = null;
            var file = Shells.ShellCatalog.IsUserId(finish) ? Shells.ShellCatalog.Find(family, finish) : null;
            try
            {
                BitmapSource drawn = DrawStill(family, finish);
                fit = Fit(drawn, BoxWidth, BoxHeight, out var cut);
                if (fit != null)
                {
                    live = ControllerStill.LiveModelOf(drawn);
                    if (live != null) live.Cut = cut;
                    marks = StillMarks.Place(ControllerStill.MarksOf(drawn), cut);
                    var extras = ControllerStill.ExtraRolesOf(drawn);
                    withoutExtras = extras.Count == 0
                        ? marks
                        : System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Where(marks, m => !System.Linq.Enumerable.Contains(extras, m.Role)));
                }
            }
            catch (Exception error)
            {
                System.Diagnostics.Debug.WriteLine("[StagePictures] no still of " + family + ": " + error.Message);
                if (s_failed.AddOrUpdate(key, 1, static (_, times) => times + 1) < 3) return null;
            }
            s_failed.TryRemove(key, out _);
            // The user saved the shell's file again while it was drawn. The
            // card asks again and gets the new one.
            if (file != null && !ReferenceEquals(file, Shells.ShellCatalog.Find(family, finish))) return null;
            // A model that could be drawn once and now cannot leaves the card
            // its still.
            if (fit == null && stands.Color != null) s_stills[key] = stands with { Lent = null };
            else if (live is { WearsShell: true }) s_stills[key] = new Still(fit, MakeGray(fit), marks, withoutExtras, null, new WeakReference<LiveModel>(live));
            else s_stills[key] = new Still(fit, MakeGray(fit), marks, withoutExtras, live, null);
            return live;
        }

        /// <summary>Makes a model's still on a thread of its own and then
        /// tells <paramref name="tell"/>'s thread, so the interface never
        /// waits for the drawing. Everything the still is made of belongs
        /// to that thread or is frozen: a model reads its meshes and its
        /// textures from the program itself, and what it reads of the
        /// theme is a color and a frozen brush. The still is frozen, so any
        /// thread may show it. <paramref name="made"/> gives the cards their
        /// pictures, and the live model is held until it has.</summary>
        internal static void MakeStillOnAWorker(string family, string finish, Dispatcher tell, Action made)
            => OnAWorker(() =>
            {
                using var device = SceneDevice.Open();
                return MakeStill(family, finish);
            }, tell, made);

        /// <summary>Does <paramref name="make"/> on a thread of its own, holds
        /// what it gives until <paramref name="made"/> has run on
        /// <paramref name="tell"/>'s thread, and lets it go.</summary>
        private static void OnAWorker(Func<object> make, Dispatcher tell, Action made)
        {
            var worker = new Thread(() =>
            {
                object live = null;
                try { live = make(); }
                finally
                {
                    // The drawing gave this thread a dispatcher, which
                    // ends with it.
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
                    tell.BeginInvoke(DispatcherPriority.Background, () =>
                    {
                        made();
                        GC.KeepAlive(live);
                    });
                }
            })
            { IsBackground = true, Name = "PadForge stills", Priority = ThreadPriority.BelowNormal };
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
        }

        /// <summary>Forgets the stills and the 2D art in the user's shell
        /// files, one of which changed.</summary>
        internal static void ForgetUserShells()
        {
            foreach (var key in s_stills.Keys)
                if (Shells.ShellCatalog.IsUserId(key.Item2)) s_stills.TryRemove(key, out _);
            foreach (string path in s_art.Keys)
                if (Shells.ShellCatalog.IsUserId(Shells.FlatPicture.LookIn(path)))
                {
                    s_art.TryRemove(path, out _);
                    s_gray.TryRemove(path, out _);
                }
            // The changed file has its three tries again.
            s_failed.Clear();
        }

        /// <summary>Forgets every still, for a test.</summary>
        internal static void ForgetStills()
        {
            s_stills.Clear();
            s_failed.Clear();
        }

        /// <summary>The base picture of a folder's 2D art, as the 2D view's
        /// own table has it (ControllerModel2DView.BuildCanvas).</summary>
        internal static string BasePath(string folder) => LayoutOf(folder).BasePath;

        /// <summary>A folder's 2D art: its base picture, the size the
        /// places of its controls are given in, those controls, and how far
        /// a stick's art shifts at full tilt.</summary>
        internal static (string BasePath, int Width, int Height, OverlayElement[] Overlays, double StickTravel) LayoutOf(string folder) => folder switch
        {
            "DS3" => (DualShock3Layout.BasePath, DualShock3Layout.BaseWidth, DualShock3Layout.BaseHeight, DualShock3Layout.Overlays, DualShock3Layout.StickMaxTravel),
            "DS4" => (DS4Layout.BasePath, DS4Layout.BaseWidth, DS4Layout.BaseHeight, DS4Layout.Overlays, DS4Layout.StickMaxTravel),
            "DualSense" => (DualSenseLayout.BasePath, DualSenseLayout.BaseWidth, DualSenseLayout.BaseHeight, DualSenseLayout.Overlays, DualSenseLayout.StickMaxTravel),
            "DUALSENSEEDGE" => (DualSenseEdgeLayout.BasePath, DualSenseEdgeLayout.BaseWidth, DualSenseEdgeLayout.BaseHeight, DualSenseEdgeLayout.Overlays, DualSenseEdgeLayout.StickMaxTravel),
            "XBOXONE" => (XboxOneSLayout.BasePath, XboxOneSLayout.BaseWidth, XboxOneSLayout.BaseHeight, XboxOneSLayout.Overlays, XboxOneSLayout.StickMaxTravel),
            "XBOXSERIES" => (XboxSeriesXLayout.BasePath, XboxSeriesXLayout.BaseWidth, XboxSeriesXLayout.BaseHeight, XboxSeriesXLayout.Overlays, XboxSeriesXLayout.StickMaxTravel),
            "SWITCHPRO" => (SwitchProLayout.BasePath, SwitchProLayout.BaseWidth, SwitchProLayout.BaseHeight, SwitchProLayout.Overlays, SwitchProLayout.StickMaxTravel),
            "SWITCH2PRO" => (Switch2ProLayout.BasePath, Switch2ProLayout.BaseWidth, Switch2ProLayout.BaseHeight, Switch2ProLayout.Overlays, Switch2ProLayout.StickMaxTravel),
            "STEAMDECK" => (SteamDeckLayout.BasePath, SteamDeckLayout.BaseWidth, SteamDeckLayout.BaseHeight, SteamDeckLayout.Overlays, SteamDeckLayout.StickMaxTravel),
            "STEAMCONTROLLER" => (SteamControllerLayout.BasePath, SteamControllerLayout.BaseWidth, SteamControllerLayout.BaseHeight, SteamControllerLayout.Overlays, SteamControllerLayout.StickMaxTravel),
            "STEAMCONTROLLER2" => (SteamController2Layout.BasePath, SteamController2Layout.BaseWidth, SteamController2Layout.BaseHeight, SteamController2Layout.Overlays, SteamController2Layout.StickMaxTravel),
            _ => (Xbox360Layout.BasePath, Xbox360Layout.BaseWidth, Xbox360Layout.BaseHeight, Xbox360Layout.Overlays, Xbox360Layout.StickMaxTravel),
        };

        /// <summary>Where each control of a folder's 2D art is drawn, in
        /// the pixels of a picture of that art <paramref name="pixelWidth"/>
        /// wide: the buttons, the triggers and the sticks, each under the
        /// role a Home card's picture lights it by.</summary>
        internal static List<StillMark> LayoutMarks(string folder, int pixelWidth, int pixelHeight)
        {
            var (_, width, height, overlays, _) = LayoutOf(folder);
            var marks = new List<StillMark>();
            if (width <= 0 || height <= 0) return marks;
            double sx = pixelWidth / (double)width, sy = pixelHeight / (double)height;
            foreach (var part in overlays)
            {
                string role = part.ElementType switch
                {
                    OverlayElementType.Button or OverlayElementType.StickClick or OverlayElementType.Trigger => part.TargetName,
                    OverlayElementType.StickRing when part.TargetName == "LeftThumbRing" => StillMarks.LeftStick,
                    OverlayElementType.StickRing when part.TargetName == "RightThumbRing" => StillMarks.RightStick,
                    _ => null,
                };
                if (role == null || !StillMarks.Reads(role)) continue;
                marks.Add(new StillMark(role, new System.Windows.Rect(part.X * sx, part.Y * sy, part.Width * sx, part.Height * sy)));
            }
            return marks;
        }

        /// <summary>The folder of a piece of 2D art, from its path.</summary>
        internal static string FolderOf(string path)
        {
            const string root = "2DModels/";
            if (path == null || !path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return string.Empty;
            int end = path.IndexOf('/', root.Length);
            return end < 0 ? string.Empty : path.Substring(root.Length, end - root.Length);
        }

        /// <summary>The most room a stage gives a picture, at twice its
        /// size on screen, so the copy stays sharp on a dense display.</summary>
        internal const int BoxWidth = 352, BoxHeight = 232;

        /// <summary>The art at a path as the stage shows it, made once: the
        /// 2D view's picture at rest, its body with the triggers, the sticks
        /// and the printed marks the view draws over it (<see cref="LiveArt"/>),
        /// cut to the controller and no larger than the stage needs. Null
        /// when there is none.</summary>
        internal static ImageSource Color(string path)
            => string.IsNullOrEmpty(path) ? null : s_art.GetOrAdd(path, MakeArt).Picture;

        /// <summary>Where each control is drawn on that picture, in parts
        /// of its width and height, made with it.</summary>
        internal static IReadOnlyList<StillMark> ArtMarks(string path)
            => string.IsNullOrEmpty(path) ? StillMarks.None : s_art.GetOrAdd(path, MakeArt).Marks;

        /// <summary>The layers that picture is made of, for a card to show
        /// moving, or null when there is no picture.</summary>
        internal static LiveArt LiveArtFor(string path)
            => string.IsNullOrEmpty(path) ? null : s_art.GetOrAdd(path, MakeArt).Art;

        /// <summary>The gray copy of that picture, made once.</summary>
        internal static ImageSource Gray(string path)
            => string.IsNullOrEmpty(path) ? null : s_gray.GetOrAdd(path, static p => MakeGray(Color(p) as BitmapSource));

        private static readonly ConcurrentDictionary<string, (ImageSource Picture, StillMark[] Marks, LiveArt Art)> s_art = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, ImageSource> s_gray = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Whether the art at a path can be shown at once. Art in a
        /// colorway that is put together takes up to a tenth of a second,
        /// and the interface has it made on a worker first
        /// (<see cref="MakeArtOnAWorker"/>).</summary>
        internal static bool IsArtReady(string path) => Shells.FlatPicture.LookIn(path) == null || s_art.ContainsKey(path);

        /// <summary>Makes the art at a path on a thread of its own and then
        /// runs <paramref name="made"/> on <paramref name="tell"/>'s.</summary>
        internal static void MakeArtOnAWorker(string path, Dispatcher tell, Action made)
            => OnAWorker(() =>
            {
                string look = Shells.FlatPicture.LookIn(path), family = Shells.ColorwayChoices.FamilyOf(FolderOf(path));
                var file = Shells.ShellCatalog.IsUserId(look) ? Shells.ShellCatalog.Find(family, look) : null;
                var art = MakeArt(path);
                // The user saved the file again meanwhile. The card asks again
                // and gets the new one.
                if (file == null || ReferenceEquals(file, Shells.ShellCatalog.Find(family, look))) s_art[path] = art;
                return art.Art;
            }, tell, made);

        private static (ImageSource Picture, StillMark[] Marks, LiveArt Art) MakeArt(string path)
        {
            var art = LiveArt.From(path);
            if (art == null) return (null, StillMarks.None, null);
            var (_, width, height, _, _) = LayoutOf(FolderOf(path));
            return (art.Still, StillMarks.Place(LayoutMarks(FolderOf(path), width, height), art.Cut), art);
        }

        /// <summary>A picture cut to what is drawn in it and made to fit a
        /// box. The art is some 1500 pixels wide with clear room around the
        /// controller, and a stage is 204: a copy of its own keeps the card
        /// from holding and rescaling the large one. <paramref name="cut"/>
        /// is the piece of the picture that was kept, in the picture's
        /// pixels: empty when nothing is drawn in it.</summary>
        internal static BitmapSource Fit(BitmapSource source, int boxWidth, int boxHeight, out System.Windows.Int32Rect cut)
        {
            cut = System.Windows.Int32Rect.Empty;
            if (source == null) return null;
            BitmapSource pixels = source.Format == PixelFormats.Pbgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
            int width = pixels.PixelWidth, height = pixels.PixelHeight, stride = width * 4;
            var data = new byte[stride * height];
            pixels.CopyPixels(data, stride, 0);
            var drawn = Drawn(data, width, height);
            if (drawn.IsEmpty) return null;
            cut = drawn;

            BitmapSource kept = new CroppedBitmap(pixels, drawn);
            double scale = Math.Min(1.0, Math.Min(boxWidth / (double)drawn.Width, boxHeight / (double)drawn.Height));
            if (scale < 1.0) kept = new TransformedBitmap(kept, new ScaleTransform(scale, scale));
            // A copy of its own pixels, so the large picture is not kept
            // alive behind it.
            int w = kept.PixelWidth, h = kept.PixelHeight;
            var own = new byte[w * 4 * h];
            kept.CopyPixels(own, w * 4, 0);
            var made = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, own, w * 4);
            made.Freeze();
            return made;
        }

        /// <summary>The box around every pixel that is not clear, or empty
        /// when all of them are.</summary>
        internal static System.Windows.Int32Rect Drawn(byte[] data, int width, int height)
        {
            int left = width, top = height, right = -1, bottom = -1;
            for (int y = 0; y < height; y++)
            {
                int row = y * width * 4;
                for (int x = 0; x < width; x++)
                {
                    if (data[row + x * 4 + 3] <= 8) continue;
                    if (x < left) left = x;
                    if (x > right) right = x;
                    if (y < top) top = y;
                    bottom = y;
                }
            }
            return right < 0 ? System.Windows.Int32Rect.Empty : new System.Windows.Int32Rect(left, top, right - left + 1, bottom - top + 1);
        }

        /// <summary>A picture with its colors taken out and its shape kept:
        /// each pixel's three colors become its brightness, and how clear
        /// the pixel is stays as it was.</summary>
        internal static BitmapSource MakeGray(BitmapSource source)
        {
            if (source == null) return null;
            BitmapSource pixels = source.Format == PixelFormats.Pbgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
            int width = pixels.PixelWidth, height = pixels.PixelHeight, stride = width * 4;
            var data = new byte[stride * height];
            pixels.CopyPixels(data, stride, 0);
            for (int i = 0; i < data.Length; i += 4)
            {
                // Blue, green, red, each already scaled by the pixel's
                // opacity, so their weighted sum is the gray scaled the
                // same way. The weights are the television ones, in 256ths.
                byte gray = (byte)((data[i] * 29 + data[i + 1] * 150 + data[i + 2] * 77 + 128) >> 8);
                data[i] = data[i + 1] = data[i + 2] = gray;
            }
            var made = BitmapSource.Create(width, height, source.DpiX, source.DpiY, PixelFormats.Pbgra32, null, data, stride);
            made.Freeze();
            return made;
        }
    }
}
