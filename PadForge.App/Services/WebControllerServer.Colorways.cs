using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using PadForge.Common.Shells;
using PadForge.Models2D;

namespace PadForge.Services
{
    /// <summary>The colorways on the web controller's pages (#555, #574):
    /// which ones a layout has, the addresses of its pictures in them, and
    /// the small pictures of the start page.</summary>
    public sealed partial class WebControllerServer
    {
        /// <summary>A colorway as the pages know it. <paramref name="Id"/> is
        /// what an address calls it, empty for the look the controller has
        /// without a choice, and <paramref name="Look"/> is what a slot stores
        /// for it.</summary>
        private sealed record PageColorway(string Id, string Name, ColorwayGroup Group, string Look);

        /// <summary>What the pages call a colorway. A file of the user's is
        /// stored by its path, which stays on this PC. The pages have a number
        /// made from it.</summary>
        internal static string PageIdOf(string look)
            => ShellCatalog.IsUserId(look)
                ? "mine-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(look.ToUpperInvariant())), 0, 5)
                : look;

        /// <summary>The colorways of a layout in the order they are listed,
        /// WLG among them where there is one. A file of the user's that cannot
        /// be shown is left out.</summary>
        private static List<PageColorway> ColorwaysOf(LayoutDef def)
        {
            var wlg = new ColorwayChoice(WlgLayouts.Id, WlgLayouts.Id, ColorwayGroup.Colors);
            return ColorwayChoices.ForPages(def.Family, def.Folder, def.Wlg == null ? [] : [wlg])
                .Where(c => c.Fault == ShellFault.None)
                .Select(c => new PageColorway(c.IsOwn ? string.Empty : PageIdOf(c.Id), c.Name, c.Kind, c.Id)).ToList();
        }

        /// <summary>The colorway a page asks for. Null for the look the
        /// controller has without a choice: the page asks for none, or for
        /// one the layout does not have. One that a slot stores under another
        /// id than the art has is found too.</summary>
        private static PageColorway ColorwayOf(LayoutDef def, string asked)
        {
            if (string.IsNullOrEmpty(asked)) return null;
            string look = ColorwayChoices.DrawnId(def.Folder, asked);
            return ColorwaysOf(def).Find(c => c.Id.Length > 0
                && (c.Id.Equals(look, StringComparison.OrdinalIgnoreCase) || c.Look.Equals(look, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>What the pages call the colorway a slot stores, on the
        /// layout that shows the slot. Empty for the look the controller has
        /// without a choice, and for a colorway the layout does not
        /// have.</summary>
        internal static string PageFinishOf(string layout, string look) => ColorwayOf(ResolveLayout(layout), look)?.Id ?? string.Empty;

        // ─────────────────────────────────────────────
        //  Addresses
        // ─────────────────────────────────────────────

        /// <summary>Another build of PadForge has another one.</summary>
        private static readonly string BuildMark = typeof(WebControllerServer).Module.ModuleVersionId.ToString("N")[..8];

        private static readonly ConditionalWeakTable<ShellDefinition, string> s_fileMarks = new();

        /// <summary>The mark of a layout's pictures in a colorway, which
        /// their addresses carry. A browser keeps a picture for as long as
        /// its address stays the same. A file of the user's is read anew when
        /// it changes, and has another mark then.</summary>
        private static string MarkOf(LayoutDef def, PageColorway colorway)
            => colorway != null && ShellCatalog.IsUserId(colorway.Look)
               && ShellCatalog.Usable(ColorwayChoices.KeyOf(def.Family), colorway.Look) is { } shell
                ? s_fileMarks.GetValue(shell, static _ => Guid.NewGuid().ToString("N")[..8]) : BuildMark;

        /// <summary>The address, under /img/, of one of a layout's pictures
        /// in a colorway. One that changes with the colorway is asked for with
        /// its id. Any other is the file as it is. A part without a picture
        /// has the folder's alone.</summary>
        private static string AddressOf(LayoutDef def, string file, PageColorway colorway)
        {
            string folder = $"2DModels/{def.Folder}/";
            return string.IsNullOrEmpty(file) ? folder
                : folder + file + Asked(def, FlatPicture.Has(def.Folder, file) ? colorway : null);
        }

        private static string Asked(LayoutDef def, PageColorway colorway)
            => (colorway == null || colorway.Id.Length == 0 ? "?" : "?finish=" + Uri.EscapeDataString(colorway.Id) + "&") + "v=" + MarkOf(def, colorway);

        // ─────────────────────────────────────────────
        //  Pictures
        // ─────────────────────────────────────────────

        /// <summary>The pictures that were made for the pages.</summary>
        internal WebPictures Pictures { get; } = new();

        /// <summary>The small pictures of the colorways stand under this
        /// name, one for each layout.</summary>
        private const string SmallPictures = "colorways/";

        /// <summary>Answers a request under /img/: a file of the art, one of
        /// its pictures in a colorway, or the small picture of a layout in
        /// one. A picture is made when the first browser asks for it. False
        /// when there is none of that name.</summary>
        private bool ServePicture(HttpListenerContext ctx, string name)
        {
            bool small = name.StartsWith(SmallPictures, StringComparison.Ordinal);
            string file = Path.GetFileName(name);
            var def = Array.Find(LayoutDefs, d => name == (small ? $"{SmallPictures}{d.TypeKey}.png" : $"2DModels/{d.Folder}/{file}"));
            if (small && def == null) return false;
            var colorway = def == null ? null : ColorwayOf(def, ctx.Request.QueryString["finish"]);
            // The art shows the look without a choice as it is, and so it
            // does a part that no colorway changes. WLG has files of its own.
            if (!small && (colorway == null || colorway.Id == WlgLayouts.Id || !FlatPicture.Has(def.Folder, file))) return ServeFile(ctx, name);

            string mark = MarkOf(def, colorway);
            if (IsKept(ctx, mark, ctx.Request.QueryString["v"] == mark)) return true;
            string look = colorway?.Look;
            var making = small
                ? Pictures.Get($"{name}|{look}|{mark}", small: true, () => SmallPicture(def, colorway))
                : Pictures.Get($"{name}|{look}|{mark}", small: false, () => FlatPicture.Of(def.Folder, file, def.Family, look));
            _ = SendMadeAsync(ctx, making, name);
            return true;
        }

        /// <summary>Sends a file of the art as it is.</summary>
        private bool ServeFile(HttpListenerContext ctx, string name)
        {
            if (_imageCache == null || !_imageCache.TryGetValue(name, out byte[] file)) return false;
            if (!IsKept(ctx, BuildMark, ctx.Request.QueryString["v"] == BuildMark)) Send(ctx, file);
            return true;
        }

        /// <summary>Marks the answer, and ends it when the browser has the
        /// picture of this mark. A picture whose address names the mark is
        /// kept <paramref name="forGood"/>. For any other the browser asks
        /// again each time, and is told that its copy still holds.</summary>
        private static bool IsKept(HttpListenerContext ctx, string mark, bool forGood)
        {
            string quoted = "\"" + mark + "\"";
            ctx.Response.Headers["ETag"] = quoted;
            ctx.Response.Headers["Cache-Control"] = forGood ? "private, max-age=31536000, immutable" : "no-cache";
            if (ctx.Request.Headers["If-None-Match"]?.Contains(quoted, StringComparison.Ordinal) != true) return false;
            ctx.Response.StatusCode = (int)HttpStatusCode.NotModified;
            ctx.Response.Close();
            return true;
        }

        private static void Send(HttpListenerContext ctx, byte[] picture)
        {
            ctx.Response.ContentType = "image/png";
            ctx.Response.ContentLength64 = picture.Length;
            ctx.Response.StatusCode = 200;
            ctx.Response.OutputStream.Write(picture, 0, picture.Length);
            ctx.Response.Close();
        }

        /// <summary>Sends a picture once it is made. One that cannot be made
        /// shows the controller's own look, and the browser asks for it again
        /// the next time.</summary>
        private async Task SendMadeAsync(HttpListenerContext ctx, Task<byte[]> making, string name)
        {
            try
            {
                byte[] picture = await making.ConfigureAwait(false);
                if (picture == null)
                {
                    ctx.Response.Headers.Remove("ETag");
                    ctx.Response.Headers["Cache-Control"] = "no-store";
                    picture = _imageCache?.GetValueOrDefault(name);
                }
                if (picture != null) Send(ctx, picture);
                else
                {
                    ctx.Response.StatusCode = 404;
                    ctx.Response.Close();
                }
            }
            catch
            {
                try { ctx.Response.Abort(); } catch { }
            }
        }

        /// <summary>The most room a small picture takes. The start page shows
        /// it a third as large on a phone with three pixels to a
        /// point.</summary>
        private const int SmallWidth = 320, SmallHeight = 212;

        /// <summary>A layout in a colorway as its pages draw it at rest
        /// (layout_view.js), cut to the controller and made small.</summary>
        private static BitmapSource SmallPicture(LayoutDef def, PageColorway colorway)
        {
            string look = colorway?.Look;
            if (look == WlgLayouts.Id) (def, look) = (def.Wlg, null);
            return SmallArt.Of(def.BasePath, def.BaseWidth, def.BaseHeight, def.Overlays, look, SmallWidth, SmallHeight);
        }

        // ─────────────────────────────────────────────
        //  The list
        // ─────────────────────────────────────────────

        /// <summary>The colorways of every layout, for the start page: the
        /// ones with a dot, and all of them under their headings, each with
        /// the address of its small picture. Nothing in it says where a file
        /// of the user's lies or who made it.</summary>
        private static void ServeColorwaysApi(HttpListenerContext ctx)
        {
            try
            {
                var layouts = new Dictionary<string, object>();
                foreach (var def in LayoutDefs)
                {
                    var all = ColorwaysOf(def);
                    layouts[def.TypeKey] = new
                    {
                        dots = DotsOf(def, all),
                        groups = all.GroupBy(c => c.Group).Select(group => new
                        {
                            name = ColorwayChoices.HeadingInEnglish(group.Key),
                            colorways = group.Select(c => new { id = c.Id, name = c.Name, picture = SmallPictures + def.TypeKey + ".png" + Asked(def, c) }),
                        }),
                    };
                }
                byte[] answer = JsonSerializer.SerializeToUtf8Bytes(layouts);
                ctx.Response.ContentType = "application/json; charset=utf-8";
                ctx.Response.Headers["Cache-Control"] = "no-store";
                ctx.Response.ContentLength64 = answer.Length;
                ctx.Response.OutputStream.Write(answer, 0, answer.Length);
                ctx.Response.Close();
            }
            catch
            {
                try { ctx.Response.Abort(); } catch { }
            }
        }

        /// <summary>The dots of a layout: the look it has without a choice,
        /// and the others of its table that it has.</summary>
        private static object[] DotsOf(LayoutDef def, List<PageColorway> all)
        {
            var own = all.Find(c => c.Id.Length == 0);
            var dots = def.Dots
                .Select(dot => (Colorway: dot.Id.Length == 0 ? own : all.Find(c => c.Look == ColorwayChoices.DrawnId(def.Folder, dot.Id)), dot.Color))
                .Where(dot => dot.Colorway != null)
                .OrderBy(dot => dot.Colorway == own ? 0 : 1)
                .Select(dot => (object)new { id = dot.Colorway.Id, name = dot.Colorway.Name, color = dot.Color }).ToArray();
            return dots.Length > 1 ? dots : [];
        }
    }
}
