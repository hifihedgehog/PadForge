using System;
using System.Xml.Linq;
using PadForge.Common;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>The logon task Start at Login registers (StartupHelper), and the
    /// tray icon of the PadForge it starts.</summary>
    public class StartAtLoginTaskTests
    {
        private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        private const string Sid = "S-1-5-21-1-2-3-1001";
        private const string Exe = @"C:\Games Folder\PadForge\PadForge.exe";

        private static XElement Task(string exe = Exe) => XDocument.Parse(StartupHelper.TaskXml(exe, Sid)).Root;

        /// <summary>A PC on battery at sign-in starts PadForge, and a PC that
        /// goes on battery, or a PadForge left running for days, keeps it
        /// running. It runs at normal priority, in its own folder. The task
        /// schtasks' /SC ONLOGON switches made did none of these.</summary>
        [Fact]
        public void TheTask_StartsOnBattery_RunsUntilPadForgeEnds_AtNormalPriority_InItsFolder()
        {
            Assert.StartsWith("<?xml version=\"1.0\" encoding=\"UTF-16\"?>", StartupHelper.TaskXml(Exe, Sid), StringComparison.Ordinal);
            var task = Task();
            var settings = task.Element(Ns + "Settings");
            Assert.Equal("false", settings.Element(Ns + "DisallowStartIfOnBatteries").Value);
            Assert.Equal("false", settings.Element(Ns + "StopIfGoingOnBatteries").Value);
            Assert.Equal("PT0S", settings.Element(Ns + "ExecutionTimeLimit").Value);
            Assert.Equal("4", settings.Element(Ns + "Priority").Value);
            Assert.Equal("IgnoreNew", settings.Element(Ns + "MultipleInstancesPolicy").Value);
            var exec = task.Element(Ns + "Actions").Element(Ns + "Exec");
            Assert.Equal(Exe, exec.Element(Ns + "Command").Value);
            Assert.Equal(@"C:\Games Folder\PadForge", exec.Element(Ns + "WorkingDirectory").Value);
            Assert.Null(exec.Element(Ns + "Arguments"));
        }

        /// <summary>The task starts at its own user's sign-in, in that user's
        /// session, with the highest rights the user holds, so Windows asks
        /// nothing. Another user's sign-in does not start it.</summary>
        [Fact]
        public void TheTask_StartsAtItsUsersSignIn_WithTheirHighestRights()
        {
            var task = Task();
            var trigger = task.Element(Ns + "Triggers").Element(Ns + "LogonTrigger");
            Assert.Equal(Sid, trigger.Element(Ns + "UserId").Value);
            Assert.Equal("true", trigger.Element(Ns + "Enabled").Value);
            var principal = task.Element(Ns + "Principals").Element(Ns + "Principal");
            Assert.Equal(Sid, principal.Element(Ns + "UserId").Value);
            Assert.Equal("InteractiveToken", principal.Element(Ns + "LogonType").Value);
            Assert.Equal("HighestAvailable", principal.Element(Ns + "RunLevel").Value);
            Assert.Equal(principal.Attribute("id").Value, task.Element(Ns + "Actions").Attribute("Context").Value);
        }

        /// <summary>A folder whose name holds characters XML reserves reaches
        /// Task Scheduler as written.</summary>
        [Fact]
        public void AnExePath_ReachesTheTaskAsWritten()
        {
            var exec = Task(@"C:\R&D's Pads\PadForge.exe").Element(Ns + "Actions").Element(Ns + "Exec");
            Assert.Equal(@"C:\R&D's Pads\PadForge.exe", exec.Element(Ns + "Command").Value);
            Assert.Equal(@"C:\R&D's Pads", exec.Element(Ns + "WorkingDirectory").Value);
        }

        /// <summary>The task is registered from its definition and replaces the
        /// one of its name, which a task an earlier version registered with
        /// /SC ONLOGON is.</summary>
        [Fact]
        public void TheTask_IsRegisteredFromItsDefinition()
            => Assert.Equal("/Create /TN \"PadForge\" /XML \"C:\\Temp\\PadForge\\StartAtLogin.xml\" /F",
                StartupHelper.CreateArguments(@"C:\Temp\PadForge\StartAtLogin.xml"));

        /// <summary>Explorer announces its taskbar to every window when it comes
        /// up, and the tray icon adds itself again on that. PadForge runs with
        /// rights Explorer lacks, so the announcement reaches it only once the
        /// filter lets it through, which is done before the icon exists.</summary>
        [Fact]
        public void TheTrayIcon_HearsTheTaskbarComeUp()
        {
            string body = FenceSource.Body(OffLimitsSource.Read("PadForge.App/MainWindow.xaml.cs"), "private void SetupNotifyIcon()");
            int allowed = body.IndexOf("ChangeWindowMessageFilter(RegisterWindowMessage(\"TaskbarCreated\"), MSGFLT_ADD);", StringComparison.Ordinal);
            int made = body.IndexOf("new System.Windows.Forms.NotifyIcon()", StringComparison.Ordinal);
            Assert.True(allowed >= 0, "the taskbar's message is not let through");
            Assert.True(made > allowed, "the icon is made before the taskbar's message is let through");
        }
    }
}
