using System.Windows.Media.Imaging;

namespace PadForge.Views
{
    /// <summary>Loads WPF Resource bitmaps (the 2DModels PNGs) from the
    /// assembly manifest resource stream directly, bypassing the pack://
    /// URI scheme entirely, which throws "Part URI cannot end with a
    /// forward slash" on .NET 10 single-file publish. WPF Resource items
    /// are stored as lowercase paths under the assembly's
    /// "&lt;assemblyname&gt;.g.resources" stream. Shared by
    /// ControllerModel2DView (full overlay rig) and the PadPage lightbar
    /// preview (#175).</summary>
    internal static class EmbeddedBitmaps
    {
        /// <summary>Decoded bitmaps, keyed by resource path. Every result is
        /// frozen and therefore safe to share, and the set is bounded by the
        /// art the app ships. Without this the mouse preview re-decoded ~10 MB
        /// of Bgra32 on each theme rebuild and the workshop preview decoded
        /// once per bound overlay inside a render pass.</summary>
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, BitmapImage> s_cache
            = new(System.StringComparer.OrdinalIgnoreCase);

        /// <summary>Returns a frozen BitmapImage for a Resource path like
        /// "2DModels/DS4/DS4_V2_base.png", or null when the resource does
        /// not exist (callers degrade to an empty placeholder rather than
        /// crash).</summary>
        internal static BitmapImage Load(string resourcePath)
        {
            if (resourcePath == null) return null;
            if (s_cache.TryGetValue(resourcePath, out var cached)) return cached;
            var loaded = LoadUncached(resourcePath);
            // Negative results are cached too: a missing resource stays missing
            // for the process, and callers degrade rather than retry per frame.
            s_cache[resourcePath] = loaded;
            return loaded;
        }

        /// <summary>The same for art that is read once and not shown
        /// (TouchZones): the decoded picture is not kept.</summary>
        internal static BitmapImage LoadUncached(string resourcePath)
        {
            using var stream = Open(resourcePath);
            return stream != null ? FromStream(stream) : null;
        }

        /// <summary>A file of the 2D art as it is packed, or null when the
        /// program has none of that name.</summary>
        internal static System.IO.Stream Open(string resourcePath)
        {
            var asm = System.Reflection.Assembly.GetExecutingAssembly();
            // WPF resources live in "<assemblyname>.g.resources" and are keyed
            // by the forward-slash lowercase path.
            //
            // This used to build a DOTTED name and then undo it with
            // Replace('.', '/') for the lookup. That second replace hit the
            // extension dot too, so "assets/icons/foo.png" went in as
            // "assets/icons/foo/png" and the first lookup could never match
            // anything with a file extension. Every call fell through to what
            // was labeled a fallback and was in fact the only working path.
            // One lookup now, in the form the resource table actually uses.
            var rm = new System.Resources.ResourceManager(
                asm.GetName().Name + ".g", asm);
            return rm.GetStream(
                resourcePath.Replace('\\', '/').ToLowerInvariant());
        }

        /// <summary>A picture that holds numbers and no colors, decoded as it
        /// was written: in the format its file has and with no color
        /// profile.</summary>
        internal static BitmapSource Decode(System.IO.Stream stream)
            => BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.OnLoad).Frames[0];

        private static BitmapImage FromStream(System.IO.Stream stream)
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.StreamSource = stream;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
    }
}
