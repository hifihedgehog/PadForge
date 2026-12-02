using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using PadForge.Engine;
using PadForge.Services.Automation;
using PadForge.Services.Plugins;
using Microsoft.Win32.SafeHandles;
using PadForge.Common;
using PadForge.Services;
using Xunit;
using Xunit.Abstractions;

namespace PadForge.Tests
{
    /// <summary>
    /// How a plugin is started (#597): its environment block, the command a
    /// file runs as, the fence, and real starts of the tests' own helper
    /// as the test host's child: it has the test host's rights, it reads
    /// its key and pipe name, it ends when its
    /// job closes, and the kit's plugin connects with its key and declares
    /// its controller.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public sealed class PluginLauncherTests
    {
        private readonly ITestOutputHelper _output;

        public PluginLauncherTests(ITestOutputHelper output) => _output = output;

        // ── The environment block ──

        [Fact]
        public void TheEnvironmentBlock_KeepsTheUsersVariables_AndAddsTheKeyAndThePipe()
        {
            var user = new[]
            {
                @"Path=C:\Windows;C:\Tools", @"USERPROFILE=C:\Users\someone", "PADFORGE_PLUGIN_TOKEN=stale",
                "__COMPAT_LAYER=RunAsAdmin", "zeta=last",
            };
            string block = UserVariables.Block(user, new Dictionary<string, string>
            {
                [PluginManager.TokenVariable] = "ABC123",
                [PluginManager.PipeVariable] = "PadForge.Automation",
            });
            Assert.EndsWith("\0\0", block);
            var entries = block.TrimEnd('\0').Split('\0');
            Assert.Contains(@"Path=C:\Windows;C:\Tools", entries);
            Assert.Contains(@"USERPROFILE=C:\Users\someone", entries);
            Assert.Contains("PADFORGE_PLUGIN_TOKEN=ABC123", entries);
            Assert.Contains("PADFORGE_PIPE=PadForge.Automation", entries);
            Assert.DoesNotContain(entries, e => e.StartsWith("__COMPAT_LAYER", StringComparison.OrdinalIgnoreCase));
            Assert.Single(entries, e => e.StartsWith("PADFORGE_PLUGIN_TOKEN=", StringComparison.Ordinal));
            // Sorted by name without regard to case, as CreateProcess wants.
            var names = entries.Select(e => e.Substring(0, e.IndexOf('='))).ToList();
            Assert.Equal(names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase), names);
            Assert.Equal("zeta", names[^1]);
        }

        // ── The shell's variables ──

        [Fact]
        public void AProgram_RunsItself_AndEveryFileRunsInItsOwnFolder()
        {
            var command = PluginFile.CommandFor(@"C:\Plugins\My Bridge\bridge.exe");
            Assert.Equal(@"C:\Plugins\My Bridge\bridge.exe", command.Program);
            Assert.Equal("\"C:\\Plugins\\My Bridge\\bridge.exe\"", command.CommandLine);
            Assert.Equal(@"C:\Plugins\My Bridge", command.Folder);
        }

        [Fact]
        public void APowerShellScript_RunsInWindowsPowerShell_WithNoProfile()
        {
            var command = PluginFile.CommandFor(@"C:\Plugins\pad.ps1");
            Assert.EndsWith(@"WindowsPowerShell\v1.0\powershell.exe", command.Program, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(" -NoProfile ", command.CommandLine);
            Assert.EndsWith(" -File \"C:\\Plugins\\pad.ps1\"", command.CommandLine);
        }

        /// <summary>A registry of the test's own: the desktop user's hive and
        /// the machine's, by key and value name (null for a key's
        /// default).</summary>
        private static PluginPrograms Programs(Dictionary<string, string> user, Dictionary<string, string> machine = null,
            params string[] files)
            => new PluginPrograms((inUser, subKey, name) =>
                (inUser ? user : machine ?? new Dictionary<string, string>()).TryGetValue(subKey + "|" + name, out var v) ? v : null,
                path => Array.IndexOf(files, path) >= 0, name => name == "SystemRoot" ? @"C:\Windows" : null);

        [Fact]
        public void AScript_RunsInTheProgramWindowsOpensItsKindWith()
        {
            var programs = Programs(new Dictionary<string, string>
            {
                [@"Software\Classes\.py|"] = "Python.File",
                [@"Software\Classes\Python.File\shell\open\command|"] = "\"C:\\Python\\python.exe\" \"%1\" %*",
            }, null, @"C:\Python\python.exe");
            var command = PluginFile.CommandFor(@"C:\Plugins\pad.py", programs);
            Assert.Equal(@"C:\Python\python.exe", command.Program);
            Assert.Equal("\"C:\\Python\\python.exe\" \"C:\\Plugins\\pad.py\"", command.CommandLine);
            Assert.Equal(PluginRefusal.NoProgram, PluginFile.CommandFor(@"C:\Plugins\pad.xyz", programs).Refusal);
            Assert.Null(PluginFile.CommandFor(@"C:\Plugins\pad.xyz", programs).Program);
            // A kind of file whose program is itself has none for a script.
            var itself = Programs(new Dictionary<string, string>
            {
                [@"Software\Classes\.xyz|"] = "x",
                [@"Software\Classes\x\shell\open\command|"] = "\"%1\" %*",
            });
            Assert.Null(PluginFile.CommandFor(@"C:\Plugins\pad.xyz", itself).Program);
            var batch = PluginFile.CommandFor(@"C:\Plugins\pad.cmd");
            Assert.EndsWith(@"\cmd.exe", batch.Program, StringComparison.OrdinalIgnoreCase);
            Assert.EndsWith(" /d /c \"\"C:\\Plugins\\pad.cmd\"\"", batch.CommandLine);
        }

        [Theory]
        [InlineData(@"C:\a b\c.exe", "\"C:\\a b\\c.exe\"")]
        [InlineData(@"C:\dir\", "\"C:\\dir\\\\\"")]
        [InlineData("say \"hi\"", "\"say \\\"hi\\\"\"")]
        public void AnArgument_IsQuotedAsWindowsReadsItBack(string argument, string quoted)
            => Assert.Equal(quoted, PluginFile.Quote(argument));

        /// <summary>AutoHotkey v2's installer opens a script through
        /// launcher.ahk (AutoHotkeyUX install.ahk, CmdStr('UX\launcher.ahk',
        /// '"%1" %*')), which exits once it has started the interpreter when
        /// its parent is explorer.exe, a plugin's parent (launcher.ahk,
        /// LaunchScript). The start runs the interpreter the command names
        /// with the script, so the process PadForge watches is the one that
        /// runs it.</summary>
        [Fact]
        public void AnAutoHotkeyScript_RunsInTheInterpreterItsCommandNames()
        {
            const string ux = @"C:\Program Files\AutoHotkey\UX\AutoHotkeyUX.exe";
            var programs = Programs(new Dictionary<string, string>(), new Dictionary<string, string>
            {
                [@"Software\Classes\.ahk|"] = "AutoHotkeyScript",
                [@"Software\Classes\AutoHotkeyScript\shell\open\command|"] =
                    "\"" + ux + "\" \"C:\\Program Files\\AutoHotkey\\UX\\launcher.ahk\" \"%1\" %*",
            }, ux);
            var command = PluginFile.CommandFor(@"C:\Plugins\pad.ahk", programs);
            Assert.Equal(ux, command.Program);
            Assert.Equal("\"" + ux + "\" \"C:\\Plugins\\pad.ahk\"", command.CommandLine);
            // A java-style command keeps its own words before the file.
            const string javaw = @"C:\Java\bin\javaw.exe";
            var jar = Programs(new Dictionary<string, string>
            {
                [@"Software\Classes\.jar|"] = "jarfile",
                [@"Software\Classes\jarfile\shell\open\command|"] = "\"" + javaw + "\" -jar \"%1\" %*",
            }, null, javaw);
            Assert.Equal("\"" + javaw + "\" -jar \"C:\\Plugins\\pad.jar\"", PluginFile.CommandFor(@"C:\Plugins\pad.jar", jar).CommandLine);
            // A command whose program is not on this PC is said as such.
            var gone = Programs(new Dictionary<string, string>
            {
                [@"Software\Classes\.jar|"] = "jarfile",
                [@"Software\Classes\jarfile\shell\open\command|"] = "\"" + javaw + "\" -jar \"%1\" %*",
            });
            Assert.Equal(PluginRefusal.ProgramMissing, PluginFile.CommandFor(@"C:\Plugins\pad.jar", gone).Refusal);
            Assert.Equal(PadForge.Resources.Strings.Strings.Instance.Plugins_Refused_ProgramMissing, PluginsController.RefusalText(PluginRefusal.ProgramMissing, 0));
        }

        /// <summary>A Python script runs with the py launcher when no program
        /// opens .py files, as the Python install manager leaves a PC, and
        /// the card says which was missing when neither is there.</summary>
        [Fact]
        public void APythonScriptWithNoProgram_RunsInThePyLauncher()
        {
            const string alias = @"C:\Users\u\AppData\Local\Microsoft\WindowsApps\py.exe";
            var user = new Dictionary<string, string> { [@"Volatile Environment|LOCALAPPDATA"] = @"C:\Users\u\AppData\Local" };
            var command = PluginFile.CommandFor(@"C:\Plugins\pad.py", Programs(user, null, alias));
            Assert.Equal(alias, command.Program);
            Assert.Equal("\"" + alias + "\" \"C:\\Plugins\\pad.py\"", command.CommandLine);
            // The legacy launcher for every user.
            Assert.Equal(@"C:\Windows\pyw.exe", PluginFile.CommandFor(@"C:\Plugins\pad.pyw", Programs(user, null, @"C:\Windows\pyw.exe")).Program);
            var none = PluginFile.CommandFor(@"C:\Plugins\pad.py", Programs(user));
            Assert.Null(none.Program);
            Assert.Equal(PluginRefusal.NoPython, none.Refusal);
            // A registry that cannot be read is said as such.
            var unread = new PluginPrograms((_, _, _) => throw new System.Security.SecurityException());
            Assert.Equal(PluginRefusal.ProgramUnreadable, PluginFile.CommandFor(@"C:\Plugins\pad.py", unread).Refusal);
            var s = PadForge.Resources.Strings.Strings.Instance;
            Assert.Equal(s.Plugins_Refused_NoPython, PluginsController.RefusalText(PluginRefusal.NoPython, 0));
            Assert.Equal(s.Plugins_Refused_ProgramUnreadable, PluginsController.RefusalText(PluginRefusal.ProgramUnreadable, 0));
        }

        /// <summary>The program is the desktop user's: the user's own choice
        /// first, then the user's classes, then the machine's, read in the
        /// shell user's hive, never PadForge's own account's.</summary>
        [Fact]
        public void TheProgram_IsTheDesktopUsersOwn()
        {
            const string mine = @"C:\Users\u\AppData\Local\Programs\Python\Python313\python.exe";
            const string machines = @"C:\Python311\python.exe";
            var machine = new Dictionary<string, string>
            {
                [@"Software\Classes\.py|"] = "Python.File",
                [@"Software\Classes\Python.File\shell\open\command|"] = "\"" + machines + "\" \"%1\" %*",
            };
            var user = new Dictionary<string, string>
            {
                [@"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.py\UserChoice|ProgId"] = "Mine.py",
                [@"Software\Classes\Mine.py\shell\open\command|"] = "%LOCALAPPDATA%\\Programs\\Python\\Python313\\python.exe \"%1\"",
                [@"Volatile Environment|LOCALAPPDATA"] = @"C:\Users\u\AppData\Local",
            };
            Assert.Equal(mine, PluginFile.CommandFor(@"C:\Plugins\pad.py", Programs(user, machine, mine, machines)).Program);
            Assert.Equal(machines, PluginFile.CommandFor(@"C:\Plugins\pad.py", Programs(new Dictionary<string, string>(), machine, mine, machines)).Program);
            // The start reads it for the desktop's user.
            string file = ExtrasPageTests.RepoText("PadForge.App", "Services", "Plugins", "PluginFile.cs");
            Assert.Contains("programs ??= PluginPrograms.OfShellUser();", file);
            string programsSource = ExtrasPageTests.RepoText("PadForge.App", "Services", "Plugins", "PluginPrograms.cs");
            Assert.Contains("WindowsLightingState.ShellUserSid()", programsSource);
            Assert.Contains("Registry.Users.OpenSubKey(sid)", programsSource);
            Assert.DoesNotContain("AssocQueryString", file);
        }

        /// <summary>With rights, as PadForge runs, the py launcher is looked
        /// for in the desktop user's own folder, read in that user's hive by
        /// the shell's SID, never from this process's variables.</summary>
        [ElevatedFact]
        public void WithRights_ThePyLauncher_IsLookedForInTheDesktopUsersFolder()
        {
            string sid = PadForge.Common.Input.Peripherals.WindowsLightingState.ShellUserSid();
            Assert.NotNull(sid);
            using var volatileEnvironment = Microsoft.Win32.Registry.Users.OpenSubKey(sid + @"\Volatile Environment");
            string local = volatileEnvironment?.GetValue("LOCALAPPDATA") as string;
            Assert.False(string.IsNullOrEmpty(local));
            string alias = Path.Combine(local, "Microsoft", "WindowsApps", "py.exe");
            string found = PluginPrograms.OfShellUser().PyLauncher(windowed: false);
            if (File.Exists(alias)) Assert.Equal(alias, found, ignoreCase: true);
            else if (found != null) Assert.StartsWith(local, found, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>On this PC, the bench: the Python install manager leaves
        /// .py with no default program and puts the py launcher in the
        /// user's WindowsApps folder, so a Python plugin starts here through
        /// it.</summary>
        [Fact]
        public void OnThisPc_APythonPlugin_FindsItsProgram()
        {
            string alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "py.exe");
            if (!File.Exists(alias)) return;
            var command = PluginFile.CommandFor(Path.Combine(Path.GetTempPath(), "bench.py"));
            Assert.True(command?.Program != null, "no program for a .py plugin on a PC with " + alias);
            Assert.True(File.Exists(command.Program), command.Program);
        }

        /// <summary>The program a script plugin runs in is read for the
        /// desktop's user, in that user's hive by the shell's SID, never
        /// through this process's own HKEY_CURRENT_USER.</summary>
        [Fact]
        public void ThePluginsProgram_IsReadForTheDesktopsUser()
        {
            string file = ExtrasPageTests.RepoText("PadForge.App", "Services", "Plugins", "PluginFile.cs");
            Assert.DoesNotContain("AssocQueryString", file);
            Assert.Contains("programs ??= PluginPrograms.OfShellUser();", file);
        }

        // ── The fence ──

        [Fact]
        public void TheTestHost_StartsNoProgramOutsideItsOwnFolder()
        {
            Assert.True(PluginLauncher.OffLimitsForTest);
            string notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe");
            var launch = new PluginLauncher().Start(new PluginCommand(notepad, "\"" + notepad + "\"", Path.GetTempPath()),
                new Dictionary<string, string>());
            Assert.Null(launch.Process);
            Assert.Equal(PluginRefusal.OffLimits, launch.Refusal);
            Assert.Equal(PluginRefusal.OffLimits, new PluginLauncher().Start(null, new Dictionary<string, string>()).Refusal);
        }

        /// <summary>The rights check reads this process's token as the test
        /// host's rights are, and the launcher starts a plugin with
        /// CreateProcessW alone.</summary>
        [Fact]
        public void TheRightsCheck_ReadsAToken_AsWindowsGivesIt()
        {
            using var self = System.Diagnostics.Process.GetCurrentProcess();
            using var handle = new Microsoft.Win32.SafeHandles.SafeProcessHandle(self.Handle, ownsHandle: false);
            Assert.Equal(Environment.IsPrivilegedProcess, PluginLauncher.HasAdministratorRights(handle));
            string source = ExtrasPageTests.RepoText("PadForge.App", "Services", "Plugins", "PluginLauncher.cs");
            Assert.Single(Regex.Matches(source, @"\bCreateProcessW\(command"));
            Assert.DoesNotContain("Process.Start", source);
            Assert.DoesNotContain("ShellExecute", source);
        }

        /// <summary>PadForge reads its own rights through the handle
        /// GetCurrentProcess gives, never by opening its own process again
        /// by its ID, which a copy PadForge started as the user could not do
        /// (2026-11-26, ElevatedProofTests): every read of this process's
        /// rights is ThisProcessHasAdministratorRights, and
        /// HasAdministratorRights is given only the desktop shell.</summary>
        [Fact]
        public void ThisProcessesRights_AreReadThroughItsOwnHandle_AndNoCallerOpensItsProcessAgain()
        {
            Assert.Equal(Environment.IsPrivilegedProcess, PluginLauncher.ThisProcessHasAdministratorRights());
            string launcher = OffLimitsSource.Read("PadForge.App/Services/Plugins/PluginLauncher.cs");
            Assert.Contains("internal static bool? ThisProcessHasAdministratorRights()\n"
                + "            => OpenProcessToken(GetCurrentProcess(), TokenQuery, out var token) ? RightsOf(token) : null;", launcher);

            // The control: the read the check made before is one the census
            // sees.
            Assert.Equal("self.SafeHandle", GivenRights.Match("return PluginLauncher.HasAdministratorRights(self.SafeHandle) != false;").Groups[1].Value);

            var own = new List<string>();
            var given = new List<string>();
            foreach (string path in OffLimitsSource.Sources("PadForge.App"))
            {
                string name = Path.GetFileName(path);
                foreach (string raw in File.ReadAllLines(path))
                {
                    string line = raw.Trim();
                    if (line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith("internal static", StringComparison.Ordinal)) continue;
                    // A call, or the method named as a seam's default.
                    if (OwnRightsRead.IsMatch(line)) own.Add(name + ": " + line);
                    foreach (Match m in GivenRights.Matches(line)) given.Add(name + ": " + m.Groups[1].Value);
                }
            }
            Assert.Equal(new[]
            {
                "UserSave.cs: if (PluginLauncher.ThisProcessHasAdministratorRights() == false) return false;",
            }, own.OrderBy(s => s, StringComparer.Ordinal));
            Assert.Equal(new[]
            {
                "UserSave.cs: shell",
            }, given.OrderBy(s => s, StringComparer.Ordinal));
        }

        /// <summary>A read of this process's rights: a call of
        /// ThisProcessHasAdministratorRights, or the method named as a
        /// seam's default.</summary>
        private static readonly Regex OwnRightsRead = new(@"\bThisProcessHasAdministratorRights\b");

        /// <summary>A call of HasAdministratorRights and what it is
        /// given.</summary>
        private static readonly Regex GivenRights = new(@"\bHasAdministratorRights\(([^)]*)\)");

        // ── Real starts of the tests' helper ──

        internal static string ProbeExe => Path.Combine(AppContext.BaseDirectory, "PluginProbe", "PadForge.PluginProbe.exe");

        private static bool TestHostIsElevated()
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        [Fact]
        public async Task TheHelper_StartsAsAChild_WithPadForgesRightsAndVariables_ItsKeyAndPipe_AndEndsWhenItsJobCloses()
        {
            Assert.True(File.Exists(ProbeExe), "the helper was not built beside the tests: " + ProbeExe);
            bool elevated = TestHostIsElevated();

            string dir = Path.Combine(Path.GetTempPath(), "PadForge.Tests.PluginStart." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            string report = Path.Combine(dir, "report.txt");
            string mine = "mine-" + Guid.NewGuid().ToString("N");
            // Set in this process only: the plugin takes a copy of this
            // process's variables, so it sees it. The report's path is given.
            Environment.SetEnvironmentVariable("PADFORGE_PROBE_MINE", mine);
            IPluginProcess process = null;
            try
            {
                Assert.Equal(mine, Environment.GetEnvironmentVariable("PADFORGE_PROBE_MINE"));
                var launch = new PluginLauncher().Start(
                    new PluginCommand(ProbeExe, PluginFile.Quote(ProbeExe) + " rights", Path.GetDirectoryName(ProbeExe)),
                    new Dictionary<string, string>
                    {
                        [PluginManager.TokenVariable] = "KEY42", [PluginManager.PipeVariable] = "Pipe.For.Test",
                        ["PADFORGE_PROBE_REPORT"] = report,
                    });
                Assert.True(launch.Process != null, "not started: " + launch.Refusal + " " + launch.Error);
                process = launch.Process;
                var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                process.Exited += code => exited.TrySetResult(code);

                var clock = Stopwatch.StartNew();
                while (!File.Exists(report) && clock.ElapsedMilliseconds < 20000) Thread.Sleep(50);
                Assert.True(File.Exists(report), "the helper wrote no report");
                var facts = File.ReadAllLines(report).Where(l => l.Contains('='))
                    .ToDictionary(l => l.Substring(0, l.IndexOf('=')), l => l.Substring(l.IndexOf('=') + 1));
                foreach (var pair in facts) _output.WriteLine(pair.Key + "=" + pair.Value);

                Assert.Equal(elevated ? "1" : "0", facts["privileged"]);
                Assert.Equal("KEY42", facts["token"]);
                Assert.Equal("Pipe.For.Test", facts["pipe"]);
                Assert.Equal(mine, facts["mine"]);
                Assert.Equal(Environment.GetEnvironmentVariable("Path"), facts["path"]);
                Assert.Equal(Path.GetDirectoryName(ProbeExe).TrimEnd('\\'), facts["folder"].TrimEnd('\\'), ignoreCase: true);

                using (var child = Process.GetProcessById(process.Id))
                    Assert.False(child.HasExited);
                Assert.True(process.Owns(process.Id));
                Assert.False(process.Owns(Environment.ProcessId));

                // It waits a minute by itself. Closing its job ends it now.
                Assert.False(exited.Task.IsCompleted);
                process.Stop();
                await exited.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Throws<ArgumentException>(() => Process.GetProcessById(process.Id).Dispose());
            }
            finally
            {
                Environment.SetEnvironmentVariable("PADFORGE_PROBE_MINE", null);
                process?.Stop();
                process?.Dispose();
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
        }

        /// <summary>STARTF_FORCEOFFFEEDBACK (STARTUPINFO, processthreadsapi.h).</summary>
        private const int ForceOffFeedback = 0x80;

        /// <summary>The flags the helper says it was started with, once its
        /// report is in.</summary>
        private static int StartFlagsOf(string report)
        {
            var clock = Stopwatch.StartNew();
            while (!File.Exists(report) && clock.ElapsedMilliseconds < 20000) Thread.Sleep(50);
            Assert.True(File.Exists(report), "the helper wrote no report");
            string line = File.ReadAllLines(report).Single(l => l.StartsWith("startflags=", StringComparison.Ordinal));
            return int.Parse(line.Substring("startflags=".Length), System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>A hidden helper PadForge starts on a user's action starts
        /// with Windows' launch feedback off, so the pointer does not show
        /// the busy cursor while it starts: the DSX stand-in showed it for
        /// about 4.5 s when Game Mods' switch turned it on (tutorial 17 on
        /// 6.1). The DSX stand-in's start (ShellLaunch.StartOwnHelper, here
        /// past its test fence) and a plugin's start both pass
        /// STARTF_FORCEOFFFEEDBACK.</summary>
        [Fact]
        public void AHiddenHelper_StartsWithLaunchFeedbackOff()
        {
            Assert.True(File.Exists(ProbeExe), "the helper was not built beside the tests: " + ProbeExe);
            string dir = Path.Combine(Path.GetTempPath(), "PadForge.Tests.StartFlags." + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            IPluginProcess plugin = null;
            try
            {
                string own = Path.Combine(dir, "own.txt");
                using (var helper = ShellLaunch.StartWithoutFeedback(new ProcessStartInfo(ProbeExe, "startup " + PluginFile.Quote(own))
                       {
                           UseShellExecute = false,
                           CreateNoWindow = true,
                           WorkingDirectory = Path.GetDirectoryName(ProbeExe),
                       }))
                {
                    Assert.NotNull(helper);
                    Assert.Equal(ForceOffFeedback, StartFlagsOf(own) & ForceOffFeedback);
                    Assert.True(helper.WaitForExit(10000), "the helper did not end");
                }

                string fromPlugin = Path.Combine(dir, "plugin.txt");
                var launch = new PluginLauncher().Start(
                    new PluginCommand(ProbeExe, PluginFile.Quote(ProbeExe) + " startup " + PluginFile.Quote(fromPlugin), Path.GetDirectoryName(ProbeExe)),
                    new Dictionary<string, string>());
                Assert.True(launch.Process != null, "not started: " + launch.Refusal + " " + launch.Error);
                plugin = launch.Process;
                Assert.Equal(ForceOffFeedback, StartFlagsOf(fromPlugin) & ForceOffFeedback);
            }
            finally
            {
                plugin?.Stop();
                plugin?.Dispose();
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
        }

        /// <summary>PadForge's own process keeps the variables it started
        /// with: Main, the protected start and the start with rights narrow
        /// none of them. A Run Program target, a plugin, the install copy and
        /// the web helper each take a copy of them (ShellLaunch, this
        /// launcher), so they see the user's Path, and the web helper reads
        /// the key and pipe it is given from its own variables.</summary>
        [Fact]
        public void PadForgesOwnVariables_AreNarrowedNowhere_SoEveryChildTakesThem()
        {
            foreach (string file in new[] { "PadForge.App/Program.cs", "PadForge.App/Services/StartWithRights.cs" })
            {
                string source = OffLimitsSource.Read(file);
                Assert.DoesNotContain("AllowListOnly", source, StringComparison.Ordinal);
                Assert.DoesNotContain("SetEnvironmentVariable(", source, StringComparison.Ordinal);
                Assert.DoesNotContain("RightsVariables.Build(", source, StringComparison.Ordinal);
            }
            string helper = OffLimitsSource.Read("PadForge.App/Services/Automation/Web/WebHelper.cs");
            Assert.Contains("string key = Environment.GetEnvironmentVariable(KeyVariable);", helper, StringComparison.Ordinal);
            Assert.Contains("string pipe = Environment.GetEnvironmentVariable(PipeVariable);", helper, StringComparison.Ordinal);
            Assert.Contains("UserVariables.Block(OwnVariables(), variables)",
                ExtrasPageTests.RepoText("PadForge.App", "Services", "Plugins", "PluginLauncher.cs"), StringComparison.Ordinal);
        }

        [Fact]
        public async Task TheKitsPlugin_StartedByTheManager_ConnectsWithItsKey_AndDeclaresItsController()
        {
            Assert.True(File.Exists(ProbeExe), "the helper was not built beside the tests: " + ProbeExe);
            // Automation's lowest level: a plugin's own devices need none.
            using var rig = new AutomationPipeRig(AutomationLevel.Commands);
            using var manager = new PluginManager(new PluginLauncher(), rig.PipeName,
                commandFor: path => new PluginCommand(path, PluginFile.Quote(path) + " kit", Path.GetDirectoryName(path)));
            rig.Host.AcceptPluginToken = manager.AcceptToken;
            var run = manager.Add(ProbeExe, PluginFile.Sha256(ProbeExe));
            manager.SetEngine(true);
            manager.SetPluginsOn(true);
            try
            {
                await AutomationPipeRig.Until(() => run.Status == PluginStatus.Running, 10000);
                ProgramDevices.Entry entry = null;
                await AutomationPipeRig.Until(() => (entry = rig.Host.Sessions.Devices.All().FirstOrDefault(e => e.Key == "kitpad")) != null, 20000);
                Assert.Equal("plugin", entry.Kind);
                Assert.Equal("PadForge.PluginProbe", entry.Program);
                Assert.Equal("Kit Pad", entry.Device.Name);
                Assert.True(entry.Owner.IsPlugin);
                Assert.Equal("Kit Plugin", run.ShownName);

                // It writes to its log, and its stick moves.
                await AutomationPipeRig.Until(() => manager.LogOf(run).Any(l => l.Kind == PluginLogKind.Wrote && l.Text.StartsWith("Declared Kit Pad as ", StringComparison.Ordinal)), 10000);
                int first = entry.Device.PeekState().Axis[0];
                await AutomationPipeRig.Until(() => entry.Device.PeekState().Axis[0] != first, 5000);

                // Its key was taken, once.
                Assert.True(run.TokenTaken);
            }
            finally
            {
                manager.SetPluginsOn(false);
            }
            await AutomationPipeRig.Until(() => manager.LogOf(run).Any(l => l.Kind == PluginLogKind.Exited), 10000);
            Assert.Equal(PluginStatus.Stopped, run.Status);
        }
    }
}
