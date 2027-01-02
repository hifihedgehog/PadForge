using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;

namespace PadForge.Common.Shells
{
    /// <summary>
    /// The shells PadForge knows: the ones inside it, and through
    /// <see cref="UserShell"/> the files the user listed.
    ///
    /// <para>The shells inside PadForge are resources, one shell file each
    /// and a list, catalog.json, that names them in their order
    /// (tools/gen_shells.py). The list is read when something first asks for
    /// a family's appearances. A shell itself is read when it is asked for
    /// and let go when nothing uses it.</para>
    /// </summary>
    internal static class ShellCatalog
    {
        /// <summary>What a slot's appearance starts with when it is one of
        /// the user's shell files. The listed file's stored path follows.</summary>
        internal const string FilePrefix = "file:";

        private const string ResourcePrefix = "PadForge.Shells.", FlatPrefix = "PadForge.FlatLooks.";

        /// <summary>One shell inside PadForge, by the list. A special
        /// edition stands under its own heading, apart from the colors the
        /// controller is sold in.</summary>
        internal readonly record struct Listing(string Id, string Name, bool IsEdition = false);

        private static readonly object Gate = new();
        private static Dictionary<string, Listing[]> s_list;
        private static readonly Dictionary<(string Family, string Id), WeakReference<ShellDefinition>> s_read = new();

        /// <summary>The ids and names of a family's shells inside PadForge,
        /// in their order. No shell is read for it.</summary>
        internal static IReadOnlyList<Listing> List(string family)
        {
            lock (Gate)
            {
                s_list ??= ReadList(Resource(ResourcePrefix + "catalog.json"));
                return family != null && s_list.TryGetValue(family, out var listed) ? listed : Array.Empty<Listing>();
            }
        }

        /// <summary>The shells inside PadForge for a family, in the list's
        /// order.</summary>
        internal static IReadOnlyList<ShellDefinition> For(string family)
            => List(family).Select(l => Builtin(ResourcePrefix, family, l.Id)).Where(s => s != null).ToArray();

        /// <summary>The shell of an appearance id, or null when the id is
        /// none of a shell's. One of the user's files may come with a fault
        /// set, or be made for another family.</summary>
        internal static ShellDefinition Find(string family, string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            if (IsUserId(id)) return UserShell?.Invoke(id.Substring(FilePrefix.Length));
            foreach (var listing in List(family))
                if (string.Equals(listing.Id, id, StringComparison.Ordinal)) return Builtin(ResourcePrefix, family, listing.Id);
            return null;
        }

        /// <summary>A look the model brings itself, as a recipe for the flat
        /// picture (<see cref="FlatPicture"/>). The 3D view has textures for
        /// it (tools/flat_own_looks.py). Null for the look that the files of
        /// the flat pictures show, and for one the model does not
        /// bring.</summary>
        internal static ShellDefinition FlatLook(string family, string id) => HasFlatLook(family, id) ? Builtin(FlatPrefix, family, id) : null;

        /// <summary>Whether there is one. None is read for it.</summary>
        internal static bool HasFlatLook(string family, string id)
            => !string.IsNullOrEmpty(id) && typeof(ShellCatalog).Assembly.GetManifestResourceInfo(FlatPrefix + FileOf(family, id)) != null;

        /// <summary>The shell a family's model can be painted with for an
        /// appearance id. Null when there is none: the id is one of the
        /// model's own appearances, or the file is gone, broken or made for
        /// another controller. The model then takes the family's first
        /// appearance.</summary>
        internal static ShellDefinition Usable(string family, string id)
            => Find(family, id) is { Fault: ShellFault.None } shell
               && string.Equals(shell.Family, family, StringComparison.OrdinalIgnoreCase) ? shell : null;

        /// <summary>Whether an appearance id is one of a shell's, inside
        /// PadForge or the user's. No shell is read for it.</summary>
        internal static bool IsShell(string family, string id)
            => IsUserId(id) || List(family).Any(l => string.Equals(l.Id, id, StringComparison.Ordinal));

        /// <summary>Whether the id is one of the user's files.</summary>
        internal static bool IsUserId(string id)
            => id != null && id.StartsWith(FilePrefix, StringComparison.OrdinalIgnoreCase);

        /// <summary>The user's shell of an id without "file:", or null. It
        /// is the list of the user's own files (<see cref="UserShells"/>). A
        /// test and another program with the same files put their own
        /// here.</summary>
        internal static Func<string, ShellDefinition> UserShell = UserShells.Find;

        /// <summary>Raised when the user's list or one of its files changes,
        /// on whatever thread made the change. A view that shows one of them
        /// builds its model again.</summary>
        internal static event EventHandler Changed;

        /// <summary>Tells the views that the user's shells changed.</summary>
        internal static void RaiseChanged()
        {
            Interlocked.Increment(ref s_changes);
            Changed?.Invoke(null, EventArgs.Empty);
        }

        /// <summary>How many times the user's shells changed, for whoever
        /// looks now and then and does not listen.</summary>
        internal static int Changes => Volatile.Read(ref s_changes);

        private static int s_changes;

        /// <summary>A family in the spelling of the files. The model of the
        /// Xbox 360 controller calls it XBOX360, and a resource is found by
        /// its exact name alone.</summary>
        internal static string FileOf(string family, string id)
            => (ShellRegions.FamilyKey(family) ?? family) + "." + id + ShellFile.Extension;

        private static ShellDefinition Builtin(string prefix, string family, string id)
        {
            family = ShellRegions.FamilyKey(family) ?? family;
            lock (Gate)
            {
                if (s_read.TryGetValue((family, id), out var held) && held.TryGetTarget(out var kept)) return kept;
                byte[] data = Resource(prefix + FileOf(family, id));
                if (data == null) return null;
                var shell = ShellFile.Parse(data);
                if (shell.Fault != ShellFault.None) return null;
                shell.Id = id;
                s_read[(family, id)] = new WeakReference<ShellDefinition>(shell);
                return shell;
            }
        }

        private static byte[] Resource(string name)
        {
            using var stream = typeof(ShellCatalog).Assembly.GetManifestResourceStream(name);
            if (stream == null) return null;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }

        /// <summary>The list in catalog.json: an array of id and name per
        /// family. No file is an empty list.</summary>
        internal static Dictionary<string, Listing[]> ReadList(byte[] json)
        {
            var lists = new Dictionary<string, Listing[]>(StringComparer.OrdinalIgnoreCase);
            if (json == null) return lists;
            using var document = JsonDocument.Parse(json);
            foreach (var family in document.RootElement.EnumerateObject())
                lists[family.Name] = family.Value.EnumerateArray()
                    .Select(s => new Listing(s.GetProperty("id").GetString(), s.GetProperty("name").GetString(),
                        s.TryGetProperty("edition", out var edition) && edition.ValueKind == JsonValueKind.True)).ToArray();
            return lists;
        }
    }
}
