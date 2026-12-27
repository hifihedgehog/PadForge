using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using PadForge.Common.Input.Peripherals;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Menus;
using PadForge.ViewModels;

namespace PadForge.Tests
{
    /// <summary>
    /// The quiet-pass inventory of the poll pass's Step 2, the menu runtime,
    /// the engage family, motion and DSU, and the files beside them
    /// (C:/tmp/padforge6-build/eng/I1-inventory.md). A pass whose device
    /// snapshots and configuration equal the last pass's may skip the derived
    /// work only when nothing else can change its output. Every clock read,
    /// every random draw, every OS state call and every classifier member in
    /// these files is in the inventory's table. This test fails when one
    /// appears that the table does not hold, so a new one is classified
    /// before it ships.
    /// </summary>
    public class QuietPassInventoryI1Tests
    {
        // ── (a) classifiers ─────────────────────────────────────────────

        private const string TimeFree = "time-free";
        private const string Time = "time-dependent";
        private const string External = "external input";

        /// <summary>Each classifier's members and their class, the
        /// inventory's classifier table.</summary>
        private static readonly (System.Type Type, (string Member, string Class)[] Members)[] Classifiers =
        {
            (typeof(MenuKind), new[]
            {
                ("Radial", Time), ("Grid", Time), ("Keyboard", External), ("Hotbar", Time),
            }),
            (typeof(MenuFireType), new[]
            {
                ("Click", TimeFree), ("ClickRelease", Time), ("TouchRelease", Time), ("Always", TimeFree),
            }),
            (typeof(HotbarControl), new[]
            {
                ("Show", TimeFree), ("Previous", TimeFree), ("Next", TimeFree), ("Fire", Time),
            }),
            (typeof(VirtualControllerType), new[]
            {
                ("Xbox", TimeFree), ("PlayStation", External), ("Extended", TimeFree), ("Midi", TimeFree),
                ("KeyboardMouse", TimeFree), ("Nintendo", TimeFree), ("Vr", TimeFree),
            }),
            (typeof(PeripheralRowKind), new[]
            {
                ("RazerChroma", External), ("LogitechLightsync", External), ("RazerSensa", External),
                ("SteelSeriesGG", External), ("AsusAura", External), ("MsiMysticLight", External),
                ("CorsairIcue", External),
            }),
            (typeof(SimulatedGyro.Axes), new[]
            {
                ("None", TimeFree), ("Pitch", Time), ("Yaw", Time), ("Roll", Time),
            }),
            (typeof(SourceKindRuntime.LockEdge), new[]
            {
                ("None", TimeFree), ("Enter", Time), ("Exit", TimeFree),
            }),
            (typeof(MacroLightbarHoldMode), new[]
            {
                ("Reactive", Time), ("Sticky", TimeFree),
            }),
            (typeof(MacroLightbarColorSource), new[]
            {
                ("Fixed", TimeFree), ("RandomHue", External), ("PaletteStep", TimeFree),
            }),
            (typeof(InputDeviceType), new[]
            {
                ("Mouse", Time), ("Keyboard", TimeFree), ("Joystick", TimeFree), ("Gamepad", TimeFree),
                ("Driving", TimeFree), ("Flight", TimeFree), ("FirstPerson", TimeFree), ("Supplemental", TimeFree),
                ("Touchpad", Time), ("Midi", TimeFree), ("Nfc", TimeFree), ("ConsumerControl", TimeFree),
                ("HeadsetMotion", TimeFree), ("Microphone", TimeFree), ("HandheldButtons", TimeFree),
                ("SystemMotion", TimeFree), ("HeadTracker", TimeFree), ("Tablet", TimeFree),
                ("VrController", TimeFree), ("LogitechGKeys", TimeFree), ("AnalogKeyboard", TimeFree),
                ("WebMenus", External), ("PeripheralLighting", TimeFree), ("PeripheralHaptics", TimeFree),
                ("KeyboardScreenKeys", TimeFree), ("NovintFalcon", External), ("GameTelemetry", External),
                ("TwitchChat", External), ("Program", External),
            }),
            (typeof(FfbEffectTypes), new[]
            {
                ("None", External), ("Const", External), ("Ramp", External), ("Square", External),
                ("Sine", External), ("Triangle", External), ("SawUp", External), ("SawDown", External),
                ("Spring", External), ("Damper", External), ("Inertia", External), ("Friction", External),
            }),
        };

        /// <summary>An enum's names, or a constant set's public constants
        /// (InputDeviceType and FfbEffectTypes are static classes of
        /// constants used as enums).</summary>
        internal static string[] MembersOf(System.Type type)
            => type.IsEnum
                ? System.Enum.GetNames(type)
                : type.GetFields(BindingFlags.Public | BindingFlags.Static)
                    .Where(f => f.IsLiteral && !f.IsInitOnly)
                    .Select(f => f.Name)
                    .ToArray();

        [Fact]
        public void EveryClassifierMemberHasAClass()
        {
            var problems = new StringBuilder();
            foreach (var (type, members) in Classifiers)
            {
                var actual = MembersOf(type);
                var listed = members.Select(m => m.Member).ToArray();
                foreach (var name in actual.Except(listed))
                    problems.AppendLine($"{type.FullName}.{name} has no class in the quiet-pass table");
                foreach (var name in listed.Except(actual))
                    problems.AppendLine($"{type.FullName}.{name} is in the table but no longer exists");
                foreach (var (member, cls) in members)
                    if (cls != TimeFree && cls != Time && cls != External)
                        problems.AppendLine($"{type.FullName}.{member} has no known class");
            }
            Assert.True(problems.Length == 0, problems.ToString());
        }

        // ── (b) clock, randomness and OS state reads ────────────────────

        /// <summary>One read in the table: the file, the member it is in, a
        /// snippet of its line, and how many of the member's reads carry that
        /// snippet. The inventory row the read belongs to is named last.</summary>
        internal readonly record struct Listed(string File, string Member, string Snippet, int Count, string Row);

        /// <summary>The partial files of InputManager that are wholly in the
        /// inventory, by the name after "InputManager.".</summary>
        internal static readonly string[] WholeFiles =
        {
            "Step2.UpdateInputStates", "MenuRuntime", "OpenMenu", "MenuPublication", "GyroTilt", "GyroSimulation",
            "MouseTravel", "Touchpads", "TouchSenseMice", "PressureRows", "PeripheralRows", "Tablets",
            "Crosshairs", "MotionRows", "BlissBox", "Falcon", "WinUsbKeyboards", "GameTelemetry",
            "TwitchChat", "SteeringAngleRumble", "Step3.SteeringLockFeedback", "Step6.PublishSteeringAngles",
            "QuietCount", "SlotQuiet", "TouchController", "TouchControllerPress",
        };

        /// <summary>The members of InputManager.cs in the inventory: the
        /// engage family, the gesture walks, motion, DSU and the player
        /// numbers, and every InputManager.cs member they and Step 2 call.</summary>
        internal static readonly string[] InputManagerMembers =
        {
            "IsGyroEngaged", "UpdateDs3PlayerNumber", "UpdateMovePlayerNumber", "RefreshGyroEngageCfg", "AMacroSetsGyro", "EndGyroFromMacro",
            "UpdateGyroEngageStates", "UpdateHapticMirrorEngageStates", "UpdateTriggerRouteEngageStates",
            "FindRouteCell", "ParseRouteSource", "RouteSideActive", "ParseRouteScale", "ApplyTriggerRouting",
            "RouteMain", "MarkRedirect", "SettleRouteActivator", "GetAssignedSlotsSnapshot",
            "UpdateGestureContexts", "UpdateSwipeHaptics", "UpdateClickHaptics", "UpdateMouseGestureContexts", "HasRowForTarget",
            "SlotWantsDualSenseStatusBytes", "UpdateMotionSnapshots", "JoinMotionChannels",
            "ReconcileAssignedMotion", "ReadMotionChannel", "AppendMotionValues", "CombineMotionValues",
            "CaptureMotionSnapshot", "BuildMotionRowCandidates", "FindLayerRowForTarget",
            "ReconcileMappedMotion", "ReconcileMotionRow", "MotionRowInversionHeld", "BroadcastDsuMotion",
            "ReleaseSuspendedRead",
        };

        /// <summary>The table: every clock read in the inventory's files and
        /// members, at 4702f18cb. A new one fails the test until it has a row
        /// here and in the inventory.</summary>
        internal static readonly Listed[] Reads =
        {
            new("Step2.UpdateInputStates", "UpdateInputStates", "long passNow = System.Diagnostics.Stopwatch.GetTimestamp();", 1, "S2-1"),
            new("Step2.UpdateInputStates", "UpdateInputStates", "newState, Environment.TickCount64);", 1, "S2-26"),
            new("Step2.UpdateInputStates", "UpdateInputStates", "long pokeNow = System.Environment.TickCount64;", 1, "S2-30"),
            new("Step2.UpdateInputStates", "UpdateIdleDisconnect", "long now = Environment.TickCount64;", 1, "S2-21"),
            new("Step2.UpdateInputStates", "ApplyForceFeedback", "long hapticNow = Environment.TickCount64;", 1, "FF-5"),
            new("Step2.UpdateInputStates", "ApplyForceFeedback", "long atNowMs = Environment.TickCount64;", 1, "FF-12"),
            new("Step2.UpdateInputStates", "ApplyForceFeedback", "bool blinkOn = (Environment.TickCount / 60) % 2 == 0;", 2, "FF-21"),
            new("Step2.UpdateInputStates", "StepWheelCentering", "WheelCenteringRuntime.NowMs(), out testing);", 1, "FF-20"),
            // A peer's wheel frame waits while its wheel rests. A pass reads the clock only when one waits.
            new("Step2.UpdateInputStates", "RemoteWheelRests", "WheelRests(devicePath, Environment.TickCount64);", 1, "FF-22"),
            new("Step2.UpdateInputStates", "OweRemoteWheel", "if (refused) WheelRefused(devicePath, Environment.TickCount64);", 1, "FF-22"),
            new("Step2.UpdateInputStates", "SendOwedRemoteWheel", "WheelRests(path, Environment.TickCount64)", 1, "FF-22"),
            // The same for a frame a pad refused.
            new("Step2.UpdateInputStates", "OweRemotePad", "_owedRemotePad[devicePath] = (Environment.TickCount64, again);", 1, "FF-22"),
            new("Step2.UpdateInputStates", "SendOwedRemotePad", "Environment.TickCount64 - owed.At < WheelRefusedPauseMs", 1, "FF-22"),
            new("Step2.UpdateInputStates", "ComputeFinalVibrationStates", "long meterNow = Environment.TickCount64;", 1, "S2-3"),
            new("Step2.UpdateInputStates", "UpdateInputStates", "long readStart = QuietPassCount.Armed ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;", 1, "Q-1"),
            new("Step2.UpdateInputStates", "UpdateInputStates", "_quietCount?.AddRead(System.Diagnostics.Stopwatch.GetTimestamp() - readStart);", 1, "Q-1"),
            new("SlotQuiet", "SlotQuietNowMs", "Environment.TickCount64", 1, "Q-2"),
            new("QuietCount", "QuietPassCount", "Stopwatch.GetTimestamp()", 6, "Q-3"),
            new("MenuRuntime", "UpdateMenuContexts", "long nowMs = MenuClock.NowMs;", 1, "MR-1"),
            new("MenuRuntime", "IsMenuItemFired", "long nowMs = MenuClock.NowMs;", 1, "MR-11"),
            new("MenuRuntime", "IsMenuItemFiredByUnrestricted", "long nowMs = MenuClock.NowMs;", 1, "MR-11"),
            new("MenuRuntime", "UpdateMenuDirectPresses", "long nowMs = MenuClock.NowMs;", 1, "MR-9"),
            new("MenuRuntime", "CollectMenuDirectOutputs", "long nowMs = MenuClock.NowMs;", 1, "MR-11"),
            new("MenuRuntime", "PurgeMenuContextsForDevice", "long nowMs = MenuClock.NowMs;", 1, "MR-13"),
            new("OpenMenu", "OpenMenuFromMacro", "OpenMenu(slot, sets[slot], menuId, Guid.Empty, MenuClock.NowMs);", 1, "MR-14"),
            new("GyroTilt", "PruneGyroTiltGravity", "long now = Environment.TickCount64;", 1, "GT-1"),
            new("GyroSimulation", "PruneGyroSimulation", "long now = Environment.TickCount64;", 1, "GS-1"),
            new("MouseTravel", "BeginTravelReadPass", "BeginTravelReadPass(System.Diagnostics.Stopwatch.GetTimestamp())", 1, "MT-1"),
            new("Touchpads", "TouchpadTreeTicks", "TouchpadTreeTicks = () => Environment.TickCount64;", 1, "P-1"),
            new("Touchpads", "LookUpMiceBeside", "long now = TouchpadTreeTicks();", 1, "P-1"),
            new("TouchSenseMice", "TouchSenseTicks", "TouchSenseTicks = () => Environment.TickCount64;", 1, "P-4"),
            new("TouchSenseMice", "SyncTouchSenseMice", "long now = TouchSenseTicks();", 1, "P-4"),
            new("TouchSenseMice", "SweepTouchSenseMice", "TouchSenseTicks()", 2, "P-4"),
            new("PressureRows", "PressureRowsActive", "long now = Environment.TickCount64;", 1, "PR-1"),
            new("Crosshairs", "NoteMagnifierHeld", "Environment.TickCount64 + MagnifierHoldMs", 1, "CH-1"),
            new("Crosshairs", "MagnifierHeld", "Environment.TickCount64 < Interlocked.Read(ref _magnifierHeldUntil)", 1, "CH-1"),
            new("TouchController", "NoteTouchControllerHeld", "Environment.TickCount64 + TouchControllerHoldMs", 1, "TC-1"),
            new("TouchController", "TouchControllerHeld", "Environment.TickCount64 < Interlocked.Read(ref _touchControllerHeldUntil)", 1, "TC-1"),
            new("BlissBox", "RetryPendingBlissBoxRows", "Environment.TickCount64", 2, "P-8"),
            new("Falcon", "UpdateFalconDevices", "long now = Environment.TickCount64;", 1, "P-6"),
            new("Falcon", "FalconSweep", "FalconRuntime.Acquire(Environment.TickCount64,", 1, "P-6"),
            new("Falcon", "QuiesceFalcons", "long until = Environment.TickCount64 + waitMs;", 1, "P-6"),
            new("WinUsbKeyboards", "WinUsbKeyboardTicks", "WinUsbKeyboardTicks = () => Environment.TickCount64;", 1, "P-5"),
            new("WinUsbKeyboards", "SyncWinUsbKeyboards", "long now = WinUsbKeyboardTicks();", 1, "P-5"),
            new("WinUsbKeyboards", "SweepWinUsbKeyboards", "WinUsbKeyboardTicks()", 2, "P-5"),
            new("Step3.SteeringLockFeedback", "FireSteeringLightbar", "DateTime now = DateTime.UtcNow;", 1, "SL-3"),
            new("InputManager", "UpdateDs3PlayerNumber", "long now = Environment.TickCount64;", 1, "IM-P1"),
            new("InputManager", "UpdateMovePlayerNumber", "long now = Environment.TickCount64;", 1, "IM-P1"),
            new("InputManager", "UpdateGyroEngageStates", "long nowCfg = Environment.TickCount64;", 1, "IM-1"),
            new("InputManager", "UpdateHapticMirrorEngageStates", "long now = Environment.TickCount64;", 1, "IM-5"),
            new("InputManager", "UpdateTriggerRouteEngageStates", "long now = Environment.TickCount64;", 1, "IM-7"),
            new("InputManager", "GetAssignedSlotsSnapshot", "long now = System.Environment.TickCount64;", 1, "IM-10"),
            new("InputManager", "UpdateGestureContexts", "long nowMs = System.Environment.TickCount64;", 1, "IM-G1"),
            new("InputManager", "UpdateGestureContexts", "hapticMs = System.Diagnostics.Stopwatch.GetTimestamp()", 1, "IM-G1"),
            new("InputManager", "UpdateMouseGestureContexts", "long nowMs = System.Environment.TickCount64;", 1, "IM-MG1"),
            new("InputManager", "UpdateMotionSnapshots", "long timestampUs = (long)(Stopwatch.GetTimestamp()", 1, "IM-M1"),
            new("InputManager", "UpdateMotionSnapshots", "long nowMotionTick = Environment.TickCount64;", 1, "IM-M3"),
            new("InputManager", "BroadcastDsuMotion", "? (long)(Stopwatch.GetTimestamp()", 1, "IM-M5"),
        };

        /// <summary>Clock reads, randomness and OS state calls. A wrapper
        /// that reads a clock is caught by its shape: anything named NowMs,
        /// and any call of a member whose name ends in Ticks. Stopwatch's
        /// Frequency is a constant and is no read.</summary>
        internal static readonly Regex Hazard = new(
            @"Stopwatch\.GetTimestamp\(\)|Stopwatch\.StartNew\b|new\s+(?:System\.Diagnostics\.)?Stopwatch\b"
            + @"|\bStopwatch\b(?!\.Frequency)|\bGetTimestamp\b|\.Elapsed\w*"
            + @"|\bDateTime(?:Offset)?\.(?:Utc)?Now\b|\bEnvironment\.TickCount(?:64)?\b|\bTickCount64\b"
            + @"|\bRandom\b|\bGetAsyncKeyState\b|\bGetKeyState\b|\bGetKeyboardState\b|\bGetCursorPos\b"
            + @"|\bGetCursorInfo\b|\bGetForegroundWindow\b|\bGetLastInputInfo\b|\bGetMessageTime\b"
            + @"|\bQueryPerformanceCounter\b|\btimeGetTime\b|\bGetTickCount\b"
            + @"|\bNowMs\b|\b\w+Ticks\(\)",
            RegexOptions.CultureInvariant);

        /// <summary>One hazard found: the file, the member it is in, the
        /// line number and the line.</summary>
        internal readonly record struct Found(string File, string Member, int Line, string Text);

        private static readonly Regex DeclStart = new(@"^(public|private|internal|protected|static|partial|readonly|const|\[)",
            RegexOptions.CultureInvariant);
        private static readonly Regex CallName = new(@"([A-Za-z_]\w*)\s*(<[^()]*>)?\s*\(", RegexOptions.CultureInvariant);
        private static readonly Regex Identifier = new(@"[A-Za-z_]\w*", RegexOptions.CultureInvariant);
        private static readonly string[] Keywords =
        {
            "if", "for", "foreach", "while", "switch", "using", "lock", "return", "new", "readonly", "static",
            "private", "public", "internal", "protected", "partial", "override", "sealed", "void", "catch",
            "nameof", "typeof", "sizeof", "default", "when", "async", "extern", "unsafe", "virtual", "const",
        };

        /// <summary>The name a member declaration line declares: the method
        /// before its parameter list, else the field, property or event
        /// before its initializer, body or semicolon.</summary>
        internal static string DeclaredName(string line)
        {
            string s = Regex.Replace(line, @"^\s*(\[[^\]]*\]\s*)+", "");
            int end = s.Length;
            foreach (var t in new[] { " = ", " => ", "{", ";" })
            {
                int i = s.IndexOf(t, System.StringComparison.Ordinal);
                if (i >= 0 && i < end) end = i;
            }
            foreach (Match m in CallName.Matches(s))
            {
                if (m.Index > end) break;
                if (System.Array.IndexOf(Keywords, m.Groups[1].Value) >= 0) continue;
                return m.Groups[1].Value;
            }
            var ids = Identifier.Matches(s.Substring(0, end));
            return ids.Count > 0 ? ids[ids.Count - 1].Value : "?";
        }

        /// <summary>The line without a // comment outside a string.</summary>
        internal static string Code(string line)
        {
            bool quoted = false;
            for (int i = 0; i < line.Length - 1; i++)
            {
                char c = line[i];
                if (c == '"') quoted = !quoted;
                else if (c == '\\' && quoted) i++;
                else if (!quoted && c == '/' && line[i + 1] == '/') return line.Substring(0, i);
            }
            return line;
        }

        /// <summary>Every hazard in one InputManager partial file's text,
        /// each with the class member it sits in. A member is declared on a
        /// line at the class's member indent. With <paramref name="onlyMembers"/>
        /// the hazards of other members are left out. A pure function of the
        /// text, so a test can scan a changed copy.</summary>
        internal static System.Collections.Generic.List<Found> Scan(string file, string text, string[] onlyMembers = null)
        {
            var found = new System.Collections.Generic.List<Found>();
            var lines = text.Replace("\r\n", "\n").Split('\n');
            int indent = -1;
            string member = "(file)";
            for (int n = 0; n < lines.Length; n++)
            {
                string line = lines[n];
                if (indent < 0)
                {
                    var head = Regex.Match(line, @"^(\s*)(public\s+)?partial class InputManager\b");
                    if (head.Success) indent = head.Groups[1].Value.Length + 4;
                    continue;
                }
                int lead = line.Length - line.TrimStart(' ').Length;
                string body = line.Trim();
                if (lead == indent && DeclStart.IsMatch(body) && !body.StartsWith("[", System.StringComparison.Ordinal))
                    member = DeclaredName(body);
                if (onlyMembers != null && System.Array.IndexOf(onlyMembers, member) < 0) continue;
                string code = Code(line);
                foreach (Match m in Hazard.Matches(code))
                    found.Add(new Found(file, member, n + 1, code.Trim()));
            }
            return found;
        }

        /// <summary>The hazards the table does not hold, and the table rows
        /// whose count no longer matches what the files hold.</summary>
        internal static string Unlisted(System.Collections.Generic.IEnumerable<Found> found)
        {
            var problems = new StringBuilder();
            var counts = new int[Reads.Length];
            foreach (var f in found)
            {
                int hit = -1;
                for (int i = 0; i < Reads.Length && hit < 0; i++)
                    if (Reads[i].File == f.File && Reads[i].Member == f.Member
                        && f.Text.Contains(Reads[i].Snippet, System.StringComparison.Ordinal))
                        hit = i;
                if (hit < 0)
                    problems.AppendLine($"InputManager.{f.File}.cs:{f.Line} in {f.Member} is in no row of the quiet-pass table: {f.Text}");
                else counts[hit]++;
            }
            for (int i = 0; i < Reads.Length; i++)
                if (counts[i] != Reads[i].Count)
                    problems.AppendLine($"Row {Reads[i].Row} ({Reads[i].File} {Reads[i].Member} \"{Reads[i].Snippet}\") lists {Reads[i].Count}, the source holds {counts[i]}");
            return problems.ToString();
        }

        internal static string SourcePath(string file)
            => Path.Combine("PadForge.App", "Common", "Input", "InputManager" + (file == "InputManager" ? "" : "." + file) + ".cs");

        internal static System.Collections.Generic.List<Found> ScanAll(System.Func<string, string> read)
        {
            var found = new System.Collections.Generic.List<Found>();
            foreach (var file in WholeFiles)
                found.AddRange(Scan(file, read(file)));
            found.AddRange(Scan("InputManager", read("InputManager"), InputManagerMembers));
            return found;
        }

        private static string ReadSource(string file)
            => AuditDelta20261002Tests.RepoText(SourcePath(file).Split(Path.DirectorySeparatorChar));

        [Fact]
        public void EveryClockRandomAndOsReadIsInTheTable()
        {
            string problems = Unlisted(ScanAll(ReadSource));
            Assert.True(problems.Length == 0, problems);
        }

        /// <summary>Every member the table scans in InputManager.cs is still
        /// declared there, so a rename cannot drop a member out of the scan.</summary>
        [Fact]
        public void EveryScannedInputManagerMemberIsDeclared()
        {
            var declared = new System.Collections.Generic.HashSet<string>();
            string text = ReadSource("InputManager");
            var lines = text.Replace("\r\n", "\n").Split('\n');
            foreach (var line in lines)
            {
                string body = line.Trim();
                if (line.StartsWith("        ", System.StringComparison.Ordinal) && !line.StartsWith("         ", System.StringComparison.Ordinal)
                    && DeclStart.IsMatch(body) && !body.StartsWith("[", System.StringComparison.Ordinal))
                    declared.Add(DeclaredName(body));
            }
            var missing = InputManagerMembers.Where(m => !declared.Contains(m)).ToArray();
            Assert.True(missing.Length == 0, "not declared in InputManager.cs: " + string.Join(", ", missing));
        }

        /// <summary>The InputManager.cs members the scanned code calls that
        /// the scan leaves out, each with why it is not part of a quiet pass.</summary>
        internal static readonly (string Member, string Why)[] CalledNotScanned =
        {
            ("RaiseDeviceError", "the report of a pass that threw, a log line and the error event, after the pass failed"),
            ("RaiseEngineError", "the report of a pass that threw, a log line and the error event, after the pass failed"),
            ("RaiseSlotError", "the report of a pass that threw, a log line and the error event, after the pass failed"),
            ("ForgetTouchpadHaptics", "a device's drop to offline, once per drop, never on a pass that reads it"),
        };

        /// <summary>Each InputManager.cs method a scanned file or member
        /// calls, by name: those the code holds calls to.</summary>
        internal static System.Collections.Generic.HashSet<string> CalledInputManagerMembers(System.Func<string, string> read)
        {
            var declared = DeclaredMethods(read("InputManager"));
            var called = new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal);
            // A call on another object (x.Dispose()) is not a call of an
            // InputManager.cs member, a call through this. is, and a
            // member's own declaration is not a call of it.
            void Calls(string code, string own)
            {
                foreach (Match m in CallName.Matches(code))
                {
                    if (m.Groups[1].Value == own) continue;
                    int at = m.Index;
                    if (at > 0 && code[at - 1] == '.' && !(at >= 5 && code.Substring(at - 5, 5) == "this.")) continue;
                    if (declared.Contains(m.Groups[1].Value)) called.Add(m.Groups[1].Value);
                }
            }
            foreach (var file in WholeFiles)
                foreach (var line in read(file).Replace("\r\n", "\n").Split('\n'))
                {
                    string code = Code(line), trimmed = code.Trim();
                    Calls(code, DeclStart.IsMatch(trimmed) && !trimmed.StartsWith("[", System.StringComparison.Ordinal)
                        ? DeclaredName(trimmed) : null);
                }
            foreach (var (member, body) in MemberBodies(read("InputManager")))
                if (System.Array.IndexOf(InputManagerMembers, member) >= 0) Calls(body, member);
            return called;
        }

        /// <summary>The methods InputManager.cs declares at the class's
        /// member indent.</summary>
        private static System.Collections.Generic.HashSet<string> DeclaredMethods(string text)
        {
            var names = new System.Collections.Generic.HashSet<string>(System.StringComparer.Ordinal);
            foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
            {
                string body = line.Trim();
                if (line.StartsWith("        ", System.StringComparison.Ordinal) && !line.StartsWith("         ", System.StringComparison.Ordinal)
                    && DeclStart.IsMatch(body) && !body.StartsWith("[", System.StringComparison.Ordinal))
                {
                    string name = DeclaredName(body);
                    int at = body.IndexOf(name + "(", System.StringComparison.Ordinal);
                    if (at < 0) at = body.IndexOf(name + "<", System.StringComparison.Ordinal);
                    if (at >= 0) names.Add(name);
                }
            }
            return names;
        }

        /// <summary>Each member of InputManager.cs with its code, comments
        /// taken out.</summary>
        private static System.Collections.Generic.List<(string Member, string Body)> MemberBodies(string text)
        {
            var bodies = new System.Collections.Generic.List<(string, string)>();
            string member = "(file)";
            var code = new StringBuilder();
            foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
            {
                string body = line.Trim();
                if (line.StartsWith("        ", System.StringComparison.Ordinal) && !line.StartsWith("         ", System.StringComparison.Ordinal)
                    && DeclStart.IsMatch(body) && !body.StartsWith("[", System.StringComparison.Ordinal))
                {
                    bodies.Add((member, code.ToString()));
                    member = DeclaredName(body);
                    code.Clear();
                }
                code.AppendLine(Code(line));
            }
            bodies.Add((member, code.ToString()));
            return bodies;
        }

        /// <summary>Every InputManager.cs method the scanned files and members
        /// call is scanned too, or listed with why it is not, so a member
        /// Step 2 or a scanned member starts to call cannot carry a clock read
        /// past the table.</summary>
        [Fact]
        public void EveryInputManagerMemberTheScannedCodeCallsIsScanned()
        {
            var called = CalledInputManagerMembers(ReadSource);
            var left = called.Where(m => System.Array.IndexOf(InputManagerMembers, m) < 0
                && !CalledNotScanned.Any(c => c.Member == m)).OrderBy(m => m).ToArray();
            Assert.True(left.Length == 0, "called from the scanned code but neither scanned nor listed: " + string.Join(", ", left));
            var gone = CalledNotScanned.Where(c => !called.Contains(c.Member)).Select(c => c.Member).ToArray();
            Assert.True(gone.Length == 0, "listed but no longer called: " + string.Join(", ", gone));
        }

        [Fact]
        public void ANewCalleeOfTheScannedCodeFails()
        {
            string Read(string file) => file == "Step2.UpdateInputStates"
                ? ReadSource(file) + "\n// end\nclass X { void Y() { SomeNewInputManagerMember(); } }\n"
                : file == "InputManager"
                    ? new Regex(@"partial class InputManager[^\n]*\n\s*\{").Replace(ReadSource(file).Replace("\r\n", "\n"),
                        m => m.Value + "\n        private void SomeNewInputManagerMember() { }", 1)
                    : ReadSource(file);
            Assert.Contains("SomeNewInputManagerMember", CalledInputManagerMembers(Read));
        }

        /// <summary>The scan sees what it is for: a clock read added to a
        /// scanned member of a copy of the text, and one in a member outside
        /// the InputManager.cs list, which it leaves alone.</summary>
        [Fact]
        public void TheScanCatchesAReadTheTableLacks()
        {
            string step2 = ReadSource("Step2.UpdateInputStates");
            const string anchor = "            var devices = SettingsManager.UserDevices?.Items;\n            if (devices == null) return;";
            string normalized = step2.Replace("\r\n", "\n");
            Assert.Contains(anchor, normalized);
            string changed = normalized.Replace(anchor, anchor + "\n            long extra = System.Environment.TickCount64;");
            var found = Scan("Step2.UpdateInputStates", changed);
            string problems = Unlisted(found.Concat(ScanAll(ReadSource).Where(f => f.File != "Step2.UpdateInputStates")));
            Assert.Contains("long extra = System.Environment.TickCount64;", problems);

            string wrapper = normalized.Replace(anchor, anchor + "\n            long other = SomeClock.NowMs + OtherTicks();");
            string wrapped = Unlisted(Scan("Step2.UpdateInputStates", wrapper)
                .Concat(ScanAll(ReadSource).Where(f => f.File != "Step2.UpdateInputStates")));
            Assert.Contains("SomeClock.NowMs + OtherTicks()", wrapped);

            string im = ReadSource("InputManager").Replace("\r\n", "\n");
            Assert.DoesNotContain(Scan("InputManager", im, InputManagerMembers), f => f.Member == "PollingLoop");
            Assert.Contains(Scan("InputManager", im), f => f.Member == "PollingLoop");
        }
    }
}
