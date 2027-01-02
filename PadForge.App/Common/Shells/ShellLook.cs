using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using PadForge.Models3D;

namespace PadForge.Common.Shells
{
    /// <summary>
    /// What a shell paints a model with: the finished atlases as frozen
    /// materials. This is the one place that turns an appearance id into
    /// them. A model made for a shell takes them in place of the pictures in
    /// its folder (ControllerModelBase.TryLoadTexturedMaterial).
    ///
    /// <para>A look is put together once and kept for as long as a model
    /// wears it: the model on the controller's page holds its look, and so
    /// does the one a Home card shows (LiveModel). The two so share one look
    /// of some 40 MB, and a shell nobody shows costs nothing, though the
    /// list of the user's files keeps its definition.</para>
    /// </summary>
    public sealed class ShellLook
    {
        /// <summary>The highest share of the light a shell's gloss gives
        /// back, and how narrow its highlight is.</summary>
        private const double GlossShare = 0.6, GlossPower = 40;

        private static readonly ConditionalWeakTable<ShellDefinition, WeakReference<ShellLook>> s_looks = new();

        internal readonly ShellDefinition Shell;

        /// <summary>The picture of the two halves of the shell, for a family
        /// without an atlas, with its width in texels.</summary>
        internal (Material Material, int Width) Halves;

        /// <summary>What the same meshes show from inside
        /// (ShellComposer.ComposeInside).</summary>
        internal Material Inside;

        /// <summary>The same picture for another region that a side picture
        /// names, by the region and the color under the picture.</summary>
        private readonly Dictionary<(int Region, Color Under), (Material Material, int Width)> _laidOn = new();

        /// <summary>The meshes of the shell with the coordinates of that
        /// picture, held here so that a model finds them made
        /// (ControllerModelBase.LayShell).</summary>
        private object _meshes;

        private readonly Material[] _atlases = new Material[Enum.GetValues<ShellAtlas>().Length];

        private ShellLook(ShellDefinition shell) => Shell = shell;

        /// <summary>The look of an appearance. Null when the model paints
        /// itself: the id is one of its own appearances or none, or the
        /// shell is gone, broken, of another family or has a picture that
        /// cannot be read. The model then takes the family's first
        /// appearance. Never throws. A shell that nothing has shown yet is
        /// put together on the thread that asks.</summary>
        internal static ShellLook For(string family, string appearance)
        {
            var shell = Wanted(family, appearance);
            if (shell == null) return null;
            if (Worn(shell) is { } worn) return worn;
            try
            {
                var look = Make(shell);
                if (look == null) return null;
                // Another thread may have been done with the same one first.
                var held = s_looks.GetValue(shell, static _ => new WeakReference<ShellLook>(null));
                lock (held)
                {
                    if (held.TryGetTarget(out var first)) return first;
                    held.SetTarget(look);
                }
                return look;
            }
            // A picture from a file can fail in the decoder in a dozen ways.
            // None of them may keep the controller's page from showing.
            catch (Exception ex)
            {
                Debug.WriteLine($"[{nameof(ShellLook)}] {family} {appearance}: {ex.Message}");
                return null;
            }
        }

        /// <summary>Whether a model in this appearance can be made at once:
        /// it wears no shell, or the shell's look is ready.</summary>
        internal static bool IsReady(string family, string appearance)
            => Wanted(family, appearance) is not { } shell || Worn(shell) != null;

        /// <summary>A shell's look while a model wears it, or null.</summary>
        private static ShellLook Worn(ShellDefinition shell)
        {
            if (!s_looks.TryGetValue(shell, out var held)) return null;
            lock (held) return held.TryGetTarget(out var look) ? look : null;
        }

        /// <summary>Puts a look together on a thread of its own. Whoever
        /// asks holds the result until the model is made: the model holds it
        /// from then on. Null as <see cref="For"/> answers it.</summary>
        internal static Task<ShellLook> Prepare(string family, string appearance)
        {
            var done = new TaskCompletionSource<ShellLook>(TaskCreationOptions.RunContinuationsAsynchronously);
            // A picture is a dispatcher object, and making one gives the
            // thread a dispatcher with a hidden window. The thread ends with
            // it, where a thread of the pool would keep it.
            var thread = new Thread(() =>
            {
                ShellLook look = null;
                try { look = For(family, appearance); }
                finally
                {
                    done.TrySetResult(look);
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            })
            { IsBackground = true, Name = "Shell look" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return done.Task;
        }

        /// <summary>The shell an appearance id asks for, or null. A model's
        /// own appearances come before a shell of the same id.</summary>
        private static ShellDefinition Wanted(string family, string appearance)
            => string.IsNullOrEmpty(appearance) || ControllerModelBase.HasOwnAppearance(family, appearance)
                ? null : ShellCatalog.Usable(family, appearance);

        private static ShellLook Make(ShellDefinition shell)
        {
            var look = new ShellLook(shell);
            if (ShellAtlasMap.Of(shell.Family)?.Body == null)
            {
                // A family without an atlas has a picture of its shell and of
                // the parts a side picture names. Its other parts take their
                // colors one by one (ControllerModelBase.PaintParts).
                if (ShellComposer.ComposeHalves(shell) is not { } halves) return null;
                look.Halves = (Shine(Textured(halves), shell.Gloss), halves.PixelWidth);
                look.Inside = Textured(ShellComposer.ComposeInside(shell, halves.PixelWidth));
                for (int region = ShellRegions.IndexOfBack; region < ShellRegions.Names.Length; region++)
                    if (region != ShellRegions.IndexOfBack || ShellAtlasMap.Of(shell.Family).Rear != null)
                        if (ShellRegions.ColorOf(shell, region) is { } color) look.On(region, color);
                look._meshes = ControllerModelBase.LayShell(shell.Family, look.Halves.Width);
                return look;
            }
            if (ShellComposer.Compose(shell) is not { } body) return null;
            look._atlases[(int)ShellAtlas.Body] = Shine(Textured(body), shell.Gloss);
            foreach (var atlas in new[] { ShellAtlas.Signs, ShellAtlas.Clear, ShellAtlas.Sticks })
                if (ShellComposer.Compose(shell, atlas) is { } picture) look._atlases[(int)atlas] = Textured(picture);
                // The shell's own signs that are no picture. Another atlas
                // that is not there keeps the family's.
                else if (atlas == ShellAtlas.Signs && shell.SignsBytes != null && !ShellAtlasMap.Of(shell.Family).Printed
                    && ShellAtlasMap.For(shell.Family, atlas) != null) return null;
            return look;
        }

        /// <summary>The picture of the two halves of a region's parts, for a
        /// region that a side picture names. Nothing for any other.
        /// <paramref name="own"/> is the color the part has by itself, which
        /// counts when the shell gives the region none. A region with a
        /// color was put together with the look, and one without is on the
        /// first call.</summary>
        internal (Material Material, int Width) On(int region, Color own)
        {
            if (!ShellComposer.LiesOn(Shell.Front, region) && !ShellComposer.LiesOn(Shell.Back, region)) return default;
            var key = (region, ShellRegions.ColorOf(Shell, region) ?? own);
            lock (_laidOn)
            {
                if (!_laidOn.TryGetValue(key, out var laid))
                {
                    if (ShellComposer.ComposeHalves(Shell, region, own) is { } halves)
                        laid = (Shine(Textured(halves), Shell.Gloss), halves.PixelWidth);
                    _laidOn[key] = laid;
                }
                return laid;
            }
        }

        /// <summary>The material that stands in for one of the pictures in
        /// the model's folder, or null for one the shell leaves as it
        /// is.</summary>
        internal Material For(string stem) => stem switch
        {
            "Body" or "SwitchPro_Diffuse" or "Switch2Pro_Diffuse" => _atlases[(int)ShellAtlas.Body],
            "Decal" => _atlases[(int)ShellAtlas.Signs],
            "Transparent" => _atlases[(int)ShellAtlas.Clear],
            "StickModule" => _atlases[(int)ShellAtlas.Sticks],
            _ => null,
        };

        /// <summary>A picture over the whole of a mesh's coordinates, as the
        /// textures in the program are laid (ControllerModelBase).</summary>
        internal static Material Textured(BitmapSource picture)
        {
            var brush = new ImageBrush(picture)
            {
                TileMode = TileMode.None,
                Stretch = Stretch.Fill,
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, 1, 1),
            };
            brush.Freeze();
            var material = new DiffuseMaterial(brush);
            material.Freeze();
            return material;
        }

        /// <summary>A material with the shell's gloss over it.</summary>
        internal static Material Shine(Material material, double gloss)
            => gloss > 0 ? ControllerModelBase.AddGloss(material, gloss * GlossShare, GlossPower) : material;
    }
}
