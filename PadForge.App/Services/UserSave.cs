using System;
using System.IO;
using System.Threading.Tasks;
using PadForge.Services.Plugins;

namespace PadForge.Services
{
    /// <summary>
    /// The Automation and Plugins pages' saves (#600): Export Activity…,
    /// Save the Skill as a ZIP… and Save the Plugin Kit…, each written in
    /// this process.
    /// </summary>
    internal static class UserSave
    {
        /// <summary>Test seam: whether this process has rights the shell does
        /// not. Null reads both tokens.</summary>
        internal static Func<bool> RightsSeam;

        /// <summary>Writes what <paramref name="write"/> writes to
        /// <paramref name="target"/>. False when it could not be
        /// written.</summary>
        internal static Task<bool> FileAsync(Action<Stream> write, string target)
        {
            if (write == null || string.IsNullOrWhiteSpace(target)) return Task.FromResult(false);
            try
            {
                using var file = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
                write(file);
                return Task.FromResult(true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                return Task.FromResult(false);
            }
        }

        /// <summary>Writes the plugin kit into a new folder in
        /// <paramref name="parent"/> and gives its path, or null.</summary>
        internal static Task<string> KitAsync(string parent)
            => Task.FromResult(string.IsNullOrWhiteSpace(parent) ? null : KitHere(parent));

        private static string KitHere(string parent)
        {
            try { return PluginKit.Save(parent); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return null;
            }
        }

        /// <summary>Whether this process has administrator rights the
        /// desktop shell lacks, which the Plugins page's file drop
        /// reads.</summary>
        internal static bool RunsWithRightsTheShellLacks()
        {
            var seam = RightsSeam;
            if (seam != null) return seam();
            if (PluginLauncher.ThisProcessHasAdministratorRights() == false) return false;
            using var shell = PluginLauncher.OpenShell();
            return shell != null && PluginLauncher.HasAdministratorRights(shell) == false;
        }
    }
}
