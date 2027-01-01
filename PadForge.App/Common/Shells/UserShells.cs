using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PadForge.Common.Shells
{
    /// <summary>
    /// The shell files the user listed (<see cref="ListedFiles{T}"/>).
    ///
    /// <para>Any thread may call this class. A Home card's picture is drawn
    /// on a thread of its own and asks for the same shells as the pages. The
    /// events come on the thread that made the change, which is a pool
    /// thread for a file that changed on disk.</para>
    /// </summary>
    internal static class UserShells
    {
        /// <summary>One line of the saved list. The name and the family are
        /// the ones the file last gave, so a file that is gone still has
        /// both.</summary>
        internal readonly record struct Entry(string Name, string Family, string Path);

        private sealed class ShellFiles : ListedFiles<ShellDefinition>
        {
            protected override ShellDefinition Read(string path) => ShellFile.Read(path);

            protected override ShellDefinition Away(string path)
                => new() { Name = Path.GetFileNameWithoutExtension(path), Path = path, Fault = ShellFault.Missing };

            protected override ListedState StateOf(ShellDefinition shell) => shell.Fault switch
            {
                ShellFault.None => ListedState.Whole,
                ShellFault.Missing => ListedState.Missing,
                ShellFault.Unreadable => ListedState.Unreadable,
                _ => ListedState.Other,
            };

            protected override string GroupOf(ShellDefinition shell) => shell.Family;

            protected override bool Take(Line line, ShellDefinition shell)
            {
                shell.Id = IdOf(line.StoredPath);
                if (shell.Fault != ShellFault.None)
                {
                    if (!string.IsNullOrEmpty(line.Name)) shell.Name = line.Name;
                    shell.Family ??= line.Group;
                    return false;
                }
                bool edited = line.Name != shell.Name || line.Group != shell.Family;
                line.Name = shell.Name;
                line.Group = shell.Family;
                return edited;
            }

            protected override void Tell(bool edited)
            {
                ShellCatalog.RaiseChanged();
                if (edited) ListEdited?.Invoke(null, EventArgs.Empty);
            }
        }

        private static readonly ShellFiles s_files = new();

        /// <summary>Raised when the user lists a file or takes one off the
        /// list, and when a file turns out to have another name or to be for
        /// another controller: the settings have a change to save. Loading the
        /// saved list does not raise it. <see cref="ShellCatalog.Changed"/>
        /// comes with every change, this one included.</summary>
        internal static event EventHandler ListEdited;

        /// <summary>The listed shells in the order they were listed, each
        /// read when it was not yet. A file that cannot be shown comes with
        /// its fault set.</summary>
        internal static IReadOnlyList<ShellDefinition> Files => s_files.All;

        /// <summary>The listed shells of one family. A file that is gone
        /// counts for the family it had.</summary>
        internal static IReadOnlyList<ShellDefinition> For(string family) => s_files.Of(family);

        /// <summary>The listed shell of an id, with or without "file:", or
        /// null when it is not on the list.</summary>
        internal static ShellDefinition Find(string id) => s_files.Find(StoredPathOf(id));

        /// <summary>Replaces the list from the saved settings. No file is
        /// read here.</summary>
        internal static void LoadRegistry(IEnumerable<Entry> entries)
        {
            if (s_files.Load(entries?.Select(e => (e.Name, ShellRegions.FamilyKey(e.Family), e.Path)))) ShellCatalog.RaiseChanged();
        }

        internal static List<Entry> SaveRegistry() => s_files.Save().ConvertAll(l => new Entry(l.Name, l.Group, l.Path));

        /// <summary>Lists a shell file where it is, and says why when it
        /// cannot: the file is not there, cannot be read, holds no shell or
        /// one for another PadForge. Listing a file that is already listed
        /// reads it again. Null when it was not listed.</summary>
        internal static ShellDefinition Register(string filePath, out ShellFault fault)
        {
            var shell = s_files.Register(filePath);
            fault = shell.Fault;
            return fault == ShellFault.None ? shell : null;
        }

        /// <summary>Takes a shell file off the list. The file stays where it
        /// is.</summary>
        internal static void Unregister(string id) => s_files.Unregister(StoredPathOf(id));

        /// <summary>The appearance id of a listed file's stored path.</summary>
        private static string IdOf(string storedPath) => ShellCatalog.FilePrefix + storedPath;

        private static string StoredPathOf(string id) => ShellCatalog.IsUserId(id) ? id.Substring(ShellCatalog.FilePrefix.Length) : id;
    }
}
