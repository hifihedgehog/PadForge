using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace PadForge.Common
{
    /// <summary>
    /// The one way the app hands the user's shell something: a web page, a
    /// folder or a file to open, the program a Run Program macro names, and
    /// text for the clipboard. A program started here starts with
    /// Process.Start, with PadForge's rights and a copy of its variables.
    /// PadForge's own hidden helper starts through CreateProcess with the
    /// same rights and variables and Windows' launch feedback off
    /// (<see cref="StartWithoutFeedback"/>).
    ///
    /// <para>In the app every call goes straight through. The test host
    /// hands the shell nothing (ShellOffLimits in PadForge.Tests): a test
    /// that reached one of these, or a build of the code with a check
    /// removed, would open a browser tab, an Explorer window or a program on
    /// the desktop the tests run on, or replace what its owner had
    /// copied.</para>
    /// </summary>
    internal static class ShellLaunch
    {
        /// <summary>Set by the test assembly for the life of its process,
        /// never by the app. False in production, where every call is as it
        /// was.</summary>
        internal static bool OffLimitsForTest;

        /// <summary>Test seam: takes a start in the test host in place of
        /// Windows. Read only while <see cref="OffLimitsForTest"/> is set.</summary>
        internal static Func<ProcessStartInfo, Process> StartSeam;

        /// <summary>Starts what <paramref name="psi"/> names. The test host
        /// starts nothing and is answered no process, as the shell answers a
        /// launch it took over without starting one.</summary>
        internal static Process Start(ProcessStartInfo psi)
            => OffLimitsForTest ? StartSeam?.Invoke(psi) : Process.Start(psi);

        /// <summary>The same for a program and its arguments.</summary>
        internal static Process Start(string fileName, string arguments)
            => OffLimitsForTest ? StartSeam?.Invoke(new ProcessStartInfo(fileName, arguments)) : Process.Start(fileName, arguments);

        /// <summary>Starts what <paramref name="psi"/> names and says whether
        /// it started. <paramref name="why"/> is Windows' reason when it did
        /// not. The test host starts nothing.</summary>
        internal static bool TryStart(ProcessStartInfo psi, out string why)
        {
            if (OffLimitsForTest)
            {
                why = "the test host starts nothing";
                return false;
            }
            try
            {
                using var started = Process.Start(psi);
                why = null;
                return true;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or FileNotFoundException)
            {
                why = ex.Message;
                return false;
            }
        }

        /// <summary>Starts one of PadForge's own helpers, as the DSX
        /// stand-in is. The test host starts nothing.</summary>
        internal static Process StartOwnHelper(ProcessStartInfo psi)
            => OffLimitsForTest ? null : StartWithoutFeedback(psi);

        /// <summary>Starts a program as Process.Start does with no shell and
        /// no redirection: <paramref name="psi"/>'s file, arguments, folder
        /// and no-window choice, with PadForge's rights and variables. It
        /// passes STARTF_FORCEOFFFEEDBACK, which Process.Start cannot, so
        /// Windows shows no busy cursor while the program starts. A hidden
        /// helper never pumps a window's messages, so that cursor ran its
        /// whole timeout: about 4.5 s for the DSX stand-in when Game Mods'
        /// switch turned it on. Throws Win32Exception when Windows refuses
        /// the start, as Process.Start does, and returns null for a program
        /// that ended before it could be opened.</summary>
        internal static Process StartWithoutFeedback(ProcessStartInfo psi)
        {
            // The test host starts only a program in its own folder, the
            // helper the tests build, as the plugin launcher does.
            if (OffLimitsForTest && !Path.GetFullPath(psi.FileName ?? "").StartsWith(Path.GetFullPath(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase))
                return null;
            var startup = new StartupInfo { cb = Marshal.SizeOf<StartupInfo>(), dwFlags = StartfForceOffFeedback };
            var line = new StringBuilder("\"" + psi.FileName + "\"");
            if (!string.IsNullOrEmpty(psi.Arguments)) line.Append(' ').Append(psi.Arguments);
            string folder = string.IsNullOrEmpty(psi.WorkingDirectory) ? null : psi.WorkingDirectory;
            if (!CreateProcessW(psi.FileName, line, IntPtr.Zero, IntPtr.Zero, false, psi.CreateNoWindow ? CreateNoWindowFlag : 0,
                    IntPtr.Zero, folder, ref startup, out var info))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            try { return Process.GetProcessById(info.dwProcessId); }
            catch (ArgumentException) { return null; }
            finally
            {
                CloseHandle(info.hThread);
                CloseHandle(info.hProcess);
            }
        }

        /// <summary>STARTF_FORCEOFFFEEDBACK (STARTUPINFO, processthreadsapi.h).</summary>
        internal const int StartfForceOffFeedback = 0x80;
        private const uint CreateNoWindowFlag = 0x08000000;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct StartupInfo
        {
            public int cb;
            public IntPtr lpReserved, lpDesktop, lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2;
            public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessInformation
        {
            public IntPtr hProcess, hThread;
            public int dwProcessId, dwThreadId;
        }

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern bool CreateProcessW(string application, StringBuilder commandLine, IntPtr processAttributes,
            IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string folder,
            ref StartupInfo startup, out ProcessInformation information);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr handle);

        /// <summary>Explorer by its full path in Windows' folder.</summary>
        internal static string Explorer => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");

        /// <summary>Puts text on the clipboard. The test host leaves the
        /// clipboard as it is.</summary>
        internal static void SetClipboardText(string text)
        {
            if (OffLimitsForTest) return;
            System.Windows.Clipboard.SetText(text);
        }
    }
}
