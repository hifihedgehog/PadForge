using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace PadForge.Common
{
    /// <summary>
    /// Manages PadForge's launch-at-logon entry via a Task Scheduler task.
    /// PadForge runs with administrator rights, which it asks Windows for
    /// at its own start (StartWithRights), and a Run key entry would raise
    /// that prompt at every logon. A logon task that runs with the highest
    /// rights its user holds starts PadForge with them, and Windows asks
    /// nothing.
    ///
    /// <para>The task is registered from a definition (<see cref="TaskXml"/>).
    /// schtasks' <c>/SC ONLOGON /RL HIGHEST</c> switches, which earlier
    /// versions used, leave the rest to Task Scheduler's defaults: the task
    /// does not start while the PC runs on battery, it is stopped when the PC
    /// goes on battery and after 72 hours, it runs at below normal priority,
    /// and PadForge starts in System32.</para>
    ///
    /// <para>schtasks output is locale-dependent, so this helper drives it by
    /// exit code only (0 = task exists / created / deleted; non-zero = not
    /// found or error). Same lesson as HM #17 and PadForge #69: never grep
    /// the human-readable text on a localized Windows install.</para>
    /// </summary>
    public static class StartupHelper
    {
        private const string LegacyRunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string AppName = "PadForge";
        private const string TaskName = "PadForge";

        /// <summary>Set by the test assembly for the life of its process
        /// (PadForge.Tests StartupOffLimits), never by the app. The task is
        /// made for the running program and replaces the one of that name,
        /// so a test host that created it would put itself in place of the
        /// PadForge its PC starts at logon. While this is set, schtasks is
        /// never started and the legacy Run value is not deleted: the task
        /// reads as absent, as when schtasks fails. False in production,
        /// where every path is as it was.</summary>
        internal static bool OffLimitsForTest;

        /// <summary>
        /// True when PadForge is configured to launch at logon. Reports the
        /// scheduled task as the source of truth, but also reports the legacy
        /// HKCU\Run entry as enabled so a user who had startup on under an
        /// older build sees the toggle accurately reflect their intent until
        /// the migration runs.
        /// </summary>
        public static bool IsStartupEnabled()
        {
            return ScheduledTaskExists() || LegacyRunEntryExists();
        }

        /// <summary>
        /// Creates or removes the launch-at-logon entry. Always purges the
        /// legacy HKCU\Run entry as well — that mechanism never worked for
        /// elevated PadForge, so leaving it around just confuses future
        /// IsStartupEnabled() probes.
        /// </summary>
        public static void SetStartupEnabled(bool enabled)
        {
            DeleteLegacyRunEntry();

            if (enabled) CreateScheduledTask();
            else DeleteScheduledTask();
        }

        /// <summary>
        /// Idempotent one-shot migration. Call once during app startup so a
        /// user who toggled launch-at-logon on under an older (HKCU\Run) build
        /// gets auto-upgraded to a working scheduled task without having to
        /// re-toggle the setting. Safe to call when no legacy entry exists.
        /// </summary>
        public static void MigrateLegacyEntryIfNeeded()
        {
            try
            {
                if (LegacyRunEntryExists() && !ScheduledTaskExists())
                    CreateScheduledTask();
                DeleteLegacyRunEntry();
            }
            catch
            {
                // Migration is best-effort; never fail the launch path.
            }
        }

        private static bool LegacyRunEntryExists()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(LegacyRunKeyPath, false);
                return key?.GetValue(AppName) != null;
            }
            catch { return false; }
        }

        private static void DeleteLegacyRunEntry()
        {
            if (OffLimitsForTest) return;
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(LegacyRunKeyPath, true);
                key?.DeleteValue(AppName, throwOnMissingValue: false);
            }
            catch { }
        }

        private static bool ScheduledTaskExists()
        {
            return RunSchtasks($"/Query /TN \"{TaskName}\"") == 0;
        }

        /// <summary>Registers the task for the running exe, replacing the one of
        /// its name. The settings load turns Start at Login on at every start
        /// where it is saved on, so the task follows the exe when it moves,
        /// and a task an earlier version registered gets this definition at
        /// the first start of this one.</summary>
        private static void CreateScheduledTask()
        {
            if (OffLimitsForTest) return;
            string exePath = Process.GetCurrentProcess().MainModule?.FileName;
            if (string.IsNullOrEmpty(exePath)) return;
            string user;
            using (var identity = WindowsIdentity.GetCurrent())
                user = identity.User?.Value;
            if (string.IsNullOrEmpty(user)) return;

            string xml = Path.Combine(Path.GetTempPath(), "PadForge", "StartAtLogin.xml");
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(xml));
                // The encoding the definition declares, with its byte order mark.
                File.WriteAllText(xml, TaskXml(exePath, user), Encoding.Unicode);
                RunSchtasks(CreateArguments(xml));
            }
            catch
            {
                // Best-effort, as every schtasks call here: the switch stays
                // as the user set it.
            }
            finally
            {
                try { File.Delete(xml); } catch { }
            }
        }

        /// <summary>schtasks' arguments that register the task from its
        /// definition. /F replaces the task of the name, and without /RU the
        /// task runs as the definition's principal.</summary>
        internal static string CreateArguments(string xmlPath)
            => $"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F";

        /// <summary>The task's definition. It starts PadForge at the sign-in of
        /// the user who turned the switch on, with the highest rights that user
        /// holds, and only in that user's own session (Microsoft, LogonTrigger
        /// UserId and LogonType InteractiveToken). It starts on battery too and
        /// is never stopped by Task Scheduler: a PC that goes on battery, or
        /// PadForge running for days, does not end it (Microsoft,
        /// DisallowStartIfOnBatteries, StopIfGoingOnBatteries, ExecutionTimeLimit
        /// PT0S). It runs at normal priority, where Task Scheduler's own default
        /// of 7 is below normal (Microsoft, Priority), and it starts in the
        /// exe's folder. A second start while one runs is not made
        /// (IgnoreNew).</summary>
        internal static string TaskXml(string exePath, string userSid)
        {
            string user = SecurityElement.Escape(userSid);
            string folder = Path.GetDirectoryName(exePath) ?? string.Empty;
            return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n"
                + "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n"
                + "  <Triggers>\r\n"
                + "    <LogonTrigger>\r\n"
                + "      <Enabled>true</Enabled>\r\n"
                + $"      <UserId>{user}</UserId>\r\n"
                + "    </LogonTrigger>\r\n"
                + "  </Triggers>\r\n"
                + "  <Principals>\r\n"
                + "    <Principal id=\"Author\">\r\n"
                + $"      <UserId>{user}</UserId>\r\n"
                + "      <LogonType>InteractiveToken</LogonType>\r\n"
                + "      <RunLevel>HighestAvailable</RunLevel>\r\n"
                + "    </Principal>\r\n"
                + "  </Principals>\r\n"
                + "  <Settings>\r\n"
                + "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n"
                + "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n"
                + "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n"
                + "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n"
                + "    <Priority>4</Priority>\r\n"
                + "  </Settings>\r\n"
                + "  <Actions Context=\"Author\">\r\n"
                + "    <Exec>\r\n"
                + $"      <Command>{SecurityElement.Escape(exePath)}</Command>\r\n"
                + $"      <WorkingDirectory>{SecurityElement.Escape(folder)}</WorkingDirectory>\r\n"
                + "    </Exec>\r\n"
                + "  </Actions>\r\n"
                + "</Task>\r\n";
        }

        private static void DeleteScheduledTask()
        {
            RunSchtasks($"/Delete /TN \"{TaskName}\" /F");
        }

        private static int RunSchtasks(string arguments)
        {
            if (OffLimitsForTest) return -1;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "schtasks.exe",
                    Arguments = arguments,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true
                };
                using var p = Process.Start(psi);
                if (p == null) return -1;
                p.WaitForExit();
                return p.ExitCode;
            }
            catch
            {
                return -1;
            }
        }
    }
}
