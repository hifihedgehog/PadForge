using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows.Media;
using System.Windows.Threading;
using PadForge.Common.Themes;

namespace PadForge.Common.Shells
{
    /// <summary>
    /// Reads and writes a shell file, <c>.pfshell</c>. With colors only it
    /// is plain JSON, which a text editor can change. With pictures it is a
    /// zip that holds <c>shell.json</c> and the pictures, as a theme file
    /// is. The two are told apart by the file's first bytes.
    /// </summary>
    internal static class ShellFile
    {
        internal const string Extension = ".pfshell";
        internal const string ManifestName = "shell.json";

        /// <summary>The most of a shell file PadForge reads, of its
        /// settings and of each of its pictures.</summary>
        internal const long MaxFileBytes = 24L * 1024 * 1024, MaxPictureBytes = 16L * 1024 * 1024;
        internal const int MaxManifestBytes = 64 * 1024;

        private const int MaxName = 80, MaxAuthor = 80, MaxAbout = 400;

        /// <summary>The longest name of a region PadForge does not know that
        /// it keeps, and how many colors a shell holds with such
        /// names.</summary>
        private const int MaxRegion = 40, MaxColors = 64;

        /// <summary>What a file says in the place of a color for a sign that
        /// the shell leaves out (<see cref="ShellDefinition.LeftOut"/>).</summary>
        private const string LeftOut = "none";

        /// <summary>The shell in a file. Never throws: a file that is not
        /// there or is no shell comes back with its fault set and the
        /// file's name. One with a picture that cannot be painted is no
        /// shell either, since no controller could wear it.</summary>
        internal static ShellDefinition Read(string path)
        {
            var broken = new ShellDefinition { Name = FileStem(path), Path = path, Fault = ShellFault.Unreadable };
            try
            {
                var info = new FileInfo(path);
                if (!info.Exists)
                {
                    broken.Fault = ShellFault.Missing;
                    return broken;
                }
                if (info.Length > MaxFileBytes) return broken;
                // Another program may hold the file while it saves it.
                byte[] data;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    data = new byte[stream.Length];
                    int read = 0;
                    while (read < data.Length)
                    {
                        int got = stream.Read(data, read, data.Length - read);
                        if (got <= 0) break;
                        read += got;
                    }
                    if (read != data.Length) return broken;
                }
                var shell = Parse(data);
                if (shell.Fault == ShellFault.None && !PicturesOpen(shell))
                {
                    broken.Fault = ShellFault.NotAShell;
                    return broken;
                }
                shell.Path = path;
                if (string.IsNullOrEmpty(shell.Name)) shell.Name = FileStem(path);
                return shell;
            }
            // ArgumentException: a path from a settings file edited by hand that
            // is no path, such as one holding a null character.
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                                           or System.Security.SecurityException or ArgumentException)
            {
                broken.Fault = SafeExists(path) ? ShellFault.Unreadable : ShellFault.Missing;
                return broken;
            }
        }

        /// <summary>Whether every picture of a shell opens and has no side too
        /// long to be painted. Their headers alone are read.</summary>
        private static bool PicturesOpen(ShellDefinition shell)
        {
            if (!shell.HasPictures) return true;
            bool Open() => new[] { shell.Front?.Bytes, shell.Back?.Bytes, shell.LayoutBytes, shell.SignsBytes }
                .All(picture => picture == null || BoundedBitmap.Opens(picture, ShellComposer.LongestSide));
            if (!Thread.CurrentThread.IsThreadPoolThread) return Open();
            // A picture is a dispatcher object, and opening one gives the
            // thread a dispatcher with a hidden window. A file that changed is
            // read on a thread of the pool, which would keep it, so a thread
            // that ends with it opens the pictures.
            bool open = false;
            var opener = new Thread(() =>
            {
                open = Open();
                Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown();
            })
            { IsBackground = true, Name = "Shell pictures" };
            opener.SetApartmentState(ApartmentState.STA);
            opener.Start();
            opener.Join();
            return open;
        }

        private static string FileStem(string path)
        {
            try { return System.IO.Path.GetFileNameWithoutExtension(path); }
            catch (ArgumentException) { return path; }
        }

        private static bool SafeExists(string path)
        {
            try { return File.Exists(path); }
            catch (ArgumentException) { return false; }
        }

        /// <summary>The shell in a file's bytes. Never null and never
        /// throws: bytes that hold no shell come back with
        /// <see cref="ShellFault.NotAShell"/>, and a shell of a later
        /// version with <see cref="ShellFault.OtherVersion"/>.</summary>
        internal static ShellDefinition Parse(byte[] data)
        {
            var broken = new ShellDefinition { Fault = ShellFault.NotAShell };
            if (data == null || data.Length == 0 || data.Length > MaxFileBytes) return broken;
            try
            {
                bool zip = data.Length >= 4 && data[0] == 0x50 && data[1] == 0x4B && data[2] == 0x03 && data[3] == 0x04;
                return (zip ? ParsePackage(data) : ParseManifest(data, package: false)) ?? broken;
            }
            // InvalidOperationException is what a string or a name that holds
            // half of a surrogate pair raises when it is read.
            catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException or FormatException
                                           or ArgumentException or NotSupportedException or DecoderFallbackException
                                           or InvalidOperationException)
            {
                return broken;
            }
        }

        private static ShellDefinition ParsePackage(byte[] data)
        {
            using var archive = new ZipArchive(new MemoryStream(data, writable: false), ZipArchiveMode.Read);
            // The settings: the entry named shell.json, the shallowest when several are.
            var manifest = archive.Entries
                .Where(e => string.Equals(e.Name, ManifestName, StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.FullName.Length).FirstOrDefault();
            if (manifest == null) return null;
            byte[] json = ReadBounded(manifest, MaxManifestBytes);
            if (json == null) return null;
            var shell = ParseManifest(json, package: true);
            if (shell == null || shell.Fault != ShellFault.None) return shell;

            // A picture the settings name and the package does not hold makes
            // the file no shell: a half shell would look like a whole one.
            if (!Fill(archive, shell.Front) || !Fill(archive, shell.Back)) return null;
            if (shell.LayoutName != null)
            {
                shell.LayoutBytes = Picture(archive, shell.LayoutName);
                if (shell.LayoutBytes == null) return null;
            }
            if (shell.SignsName != null)
            {
                shell.SignsBytes = Picture(archive, shell.SignsName);
                if (shell.SignsBytes == null) return null;
            }
            return shell;

            static bool Fill(ZipArchive archive, ShellPicture picture)
                => picture == null || (picture.Bytes = Picture(archive, picture.Name)) != null;
        }

        private static byte[] Picture(ZipArchive archive, string name)
        {
            if (!IsPictureName(name)) return null;
            string wanted = name.Replace('\\', '/');
            var entry = archive.Entries.FirstOrDefault(e => string.Equals(e.FullName.Replace('\\', '/'), wanted, StringComparison.OrdinalIgnoreCase))
                        ?? archive.Entries.FirstOrDefault(e => string.Equals(e.Name, System.IO.Path.GetFileName(wanted), StringComparison.OrdinalIgnoreCase));
            return entry == null ? null : ReadBounded(entry, MaxPictureBytes);
        }

        private static bool IsPictureName(string name)
        {
            string ext = System.IO.Path.GetExtension(name);
            return ext.Equals(".png", StringComparison.OrdinalIgnoreCase) || ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>An entry's bytes, or null when it is larger than the
        /// limit. The entry's stated length is not trusted: the bytes are
        /// counted as they are read.</summary>
        private static byte[] ReadBounded(ZipArchiveEntry entry, long limit)
        {
            using var stream = entry.Open();
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > limit) return null;
            }
            return buffer.ToArray();
        }

        /// <summary>The settings in a manifest. Null when they are no
        /// shell. A plain JSON file cannot bring pictures, so one that names
        /// any is no shell either: its pictures would be missing without a
        /// word.</summary>
        private static ShellDefinition ParseManifest(byte[] json, bool package)
        {
            if (json.Length > MaxManifestBytes) return null;
            // A byte order mark is not JSON, and Notepad writes one.
            int start = json.Length >= 3 && json[0] == 0xEF && json[1] == 0xBB && json[2] == 0xBF ? 3 : 0;
            using var document = JsonDocument.Parse(new ReadOnlyMemory<byte>(json, start, json.Length - start),
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            // The mark of a shell file. Any other JSON is none.
            if (!TryProperty(root, "padforgeShell", out var mark) || mark.ValueKind != JsonValueKind.Number
                || !mark.TryGetInt32(out int version) || version < 1) return null;

            var shell = new ShellDefinition
            {
                Name = Text(root, "name", MaxName),
                Author = Text(root, "author", MaxAuthor),
                About = Text(root, "about", MaxAbout),
            };
            string family = Text(root, "family", 40);
            if (family == null) return null;
            shell.Family = ShellRegions.FamilyKey(family) ?? family;
            // A later format, or a controller this PadForge has no model of,
            // which a later one brings.
            if (version > ShellDefinition.Version || ShellRegions.FamilyKey(family) == null)
            {
                shell.Fault = ShellFault.OtherVersion;
                return shell;
            }

            if (TryProperty(root, "gloss", out var gloss) && gloss.ValueKind != JsonValueKind.Null)
            {
                if (gloss.ValueKind != JsonValueKind.Number || !gloss.TryGetDouble(out double shine) || double.IsNaN(shine)) return null;
                shell.Gloss = Math.Clamp(shine, 0, 1);
            }

            if (TryProperty(root, "colors", out var colors) && colors.ValueKind != JsonValueKind.Null)
            {
                if (colors.ValueKind != JsonValueKind.Object) return null;
                var read = new Dictionary<string, Color>(StringComparer.OrdinalIgnoreCase);
                var leftOut = new List<string>();
                foreach (var property in colors.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.Null) continue;
                    string known = ShellRegions.ColorName(property.Name);
                    if (ShellRegions.IsSign(known) && property.Value.ValueKind == JsonValueKind.String
                        && string.Equals(property.Value.GetString(), LeftOut, StringComparison.OrdinalIgnoreCase))
                    {
                        leftOut.Add(known);
                        continue;
                    }
                    // A color that is there and is no color makes the file no
                    // shell. Under a name this PadForge does not know it is
                    // left out.
                    if (property.Value.ValueKind != JsonValueKind.String
                        || !ThemeColor.TryParse(property.Value.GetString(), out Color color))
                    {
                        if (known != null) return null;
                        continue;
                    }
                    string name = known ?? Clean(property.Name, MaxRegion);
                    if (name != null && (known != null || read.Count < MaxColors)) read[name] = color;
                }
                shell.Colors = read;
                shell.LeftOut = leftOut;
            }

            if (!Side(root, "front", ShellRegions.Shell, out shell.Front) || !Side(root, "back", ShellRegions.Back, out shell.Back)) return null;
            if (!Named("layout", out shell.LayoutName) || !Named("signs", out shell.SignsName)) return null;
            if (!package && (shell.Front != null || shell.Back != null || shell.LayoutName != null || shell.SignsName != null)) return null;
            return shell;

            // A picture named alone. One left out is fine. One that is there
            // and is no name makes the file no shell.
            bool Named(string field, out string file)
            {
                file = Text(root, field, 260);
                return file != null || !TryProperty(root, field, out var value) || value.ValueKind == JsonValueKind.Null;
            }
        }

        /// <summary>One side's picture. A side left out is fine. One that is
        /// there and names no picture makes the file no shell.</summary>
        private static bool Side(JsonElement root, string name, string standard, out ShellPicture picture)
        {
            picture = null;
            if (!TryProperty(root, name, out var side) || side.ValueKind == JsonValueKind.Null) return true;
            // The short form names the picture alone.
            string file = side.ValueKind == JsonValueKind.String ? Text(root, name, 260)
                        : side.ValueKind == JsonValueKind.Object ? Text(side, "picture", 260) : null;
            if (file == null) return false;
            var on = new List<string>();
            if (side.ValueKind == JsonValueKind.Object && TryProperty(side, "on", out var regions) && regions.ValueKind != JsonValueKind.Null)
            {
                if (regions.ValueKind == JsonValueKind.String) Add(regions);
                else if (regions.ValueKind == JsonValueKind.Array)
                    foreach (var region in regions.EnumerateArray()) Add(region);
                else return false;
            }
            else on.Add(standard);
            picture = new ShellPicture { Name = file, On = on };
            return true;

            void Add(JsonElement region)
            {
                if (region.ValueKind != JsonValueKind.String || on.Count >= MaxColors) return;
                string given = Clean(region.GetString(), MaxRegion);
                int index = ShellRegions.IndexOf(given);
                string known = index > 0 ? ShellRegions.Names[index] : given;
                if (known != null && !on.Contains(known)) on.Add(known);
            }
        }

        // A file written by hand may capitalize a name.
        private static bool TryProperty(JsonElement owner, string name, out JsonElement value)
        {
            foreach (var property in owner.EnumerateObject())
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            value = default;
            return false;
        }

        private static string Text(JsonElement owner, string name, int max)
        {
            if (!TryProperty(owner, name, out var value) || value.ValueKind != JsonValueKind.String) return null;
            return Clean(value.GetString(), max);
        }

        /// <summary>One line, no control characters and no direction
        /// overrides, embeddings or isolates: the text goes into labels and
        /// into Save a Copy's file name. The three direction marks (U+200E,
        /// U+200F, U+061C) stay, since a right-to-left name may need them,
        /// and they place only the neutral characters beside them.</summary>
        internal static string Clean(string text, int max)
        {
            text = text?.Trim();
            if (string.IsNullOrEmpty(text)) return null;
            var clean = new StringBuilder(text.Length);
            foreach (char c in text) clean.Append(IsUnsafe(c) ? ' ' : c);
            text = clean.ToString().Trim();
            if (text.Length == 0) return null;
            if (text.Length <= max) return text;
            // The cut keeps a pair whole or leaves it out.
            int cut = char.IsHighSurrogate(text[max - 1]) ? max - 1 : max;
            return text.Substring(0, cut).TrimEnd();
        }

        /// <summary>A control character, a line or paragraph separator, or
        /// a direction override, embedding or isolate.</summary>
        private static bool IsUnsafe(char c)
            => char.IsControl(c) || c == '\u2028' || c == '\u2029'
               || (c >= '\u202A' && c <= '\u202E') || (c >= '\u2066' && c <= '\u2069');

        /// <summary>The shell's settings as the file's JSON.</summary>
        internal static byte[] ManifestBytes(ShellDefinition shell)
        {
            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
            {
                Indented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }))
            {
                writer.WriteStartObject();
                writer.WriteNumber("padforgeShell", ShellDefinition.Version);
                writer.WriteString("family", shell.Family ?? string.Empty);
                writer.WriteString("name", shell.Name ?? string.Empty);
                if (!string.IsNullOrEmpty(shell.Author)) writer.WriteString("author", shell.Author);
                if (!string.IsNullOrEmpty(shell.About)) writer.WriteString("about", shell.About);
                if (shell.Gloss > 0) writer.WriteNumber("gloss", Math.Round(shell.Gloss, 3));
                if (shell.Colors.Count > 0 || shell.LeftOut.Count > 0)
                {
                    writer.WriteStartObject("colors");
                    // A color comes before "none" under the same name: the
                    // builder gave it one.
                    foreach (var name in ShellRegions.ColorNames)
                        if (shell.Colors.TryGetValue(name, out Color color)) writer.WriteString(name, ThemeColor.Format(color));
                        else if (shell.LeftOut.Contains(name, StringComparer.OrdinalIgnoreCase)) writer.WriteString(name, LeftOut);
                    foreach (var (name, color) in shell.Colors)
                        if (ShellRegions.ColorName(name) == null) writer.WriteString(name, ThemeColor.Format(color));
                    writer.WriteEndObject();
                }
                Side("front", shell.Front);
                Side("back", shell.Back);
                if (shell.LayoutBytes != null) writer.WriteString("layout", EntryName(shell.LayoutName, shell.LayoutBytes, "layout"));
                if (shell.SignsBytes != null) writer.WriteString("signs", EntryName(shell.SignsName, shell.SignsBytes, "signs"));
                writer.WriteEndObject();

                void Side(string name, ShellPicture picture)
                {
                    if (picture?.Bytes == null) return;
                    writer.WriteStartObject(name);
                    writer.WriteString("picture", EntryName(picture.Name, picture.Bytes, name));
                    writer.WriteStartArray("on");
                    foreach (var region in picture.On) writer.WriteStringValue(region);
                    writer.WriteEndArray();
                    writer.WriteEndObject();
                }
            }
            return buffer.ToArray();
        }

        /// <summary>The name a picture goes into the package under: the
        /// side's own, with the ending its first bytes call for. Two sides
        /// that came with one name from two folders so never collide.</summary>
        private static string EntryName(string given, byte[] bytes, string side)
        {
            bool png = bytes.Length >= 4 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47;
            string ext = png ? ".png" : ".jpg";
            string stem = given == null ? null : System.IO.Path.GetFileNameWithoutExtension(given.Replace('\\', '/'));
            return string.Equals(stem, side, StringComparison.OrdinalIgnoreCase) ? stem + ext : side + ext;
        }

        /// <summary>The whole file: JSON alone, or a zip with the pictures.</summary>
        internal static byte[] Serialize(ShellDefinition shell)
        {
            byte[] manifest = ManifestBytes(shell);
            if (!shell.HasPictures) return manifest;
            using var buffer = new MemoryStream();
            using (var archive = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            {
                using (var entry = archive.CreateEntry(ManifestName, CompressionLevel.Optimal).Open())
                    entry.Write(manifest, 0, manifest.Length);
                Store(shell.Front?.Name, shell.Front?.Bytes, "front");
                Store(shell.Back?.Name, shell.Back?.Bytes, "back");
                Store(shell.LayoutName, shell.LayoutBytes, "layout");
                Store(shell.SignsName, shell.SignsBytes, "signs");

                // A PNG or a JPEG is packed already.
                void Store(string name, byte[] bytes, string side)
                {
                    if (bytes == null) return;
                    using var entry = archive.CreateEntry(EntryName(name, bytes, side), CompressionLevel.NoCompression).Open();
                    entry.Write(bytes, 0, bytes.Length);
                }
            }
            return buffer.ToArray();
        }
    }
}
