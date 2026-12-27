using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Engine.Data;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Pins the inventory of what can change the mapping passes' result on a
    /// pass whose device snapshots and configuration equal the last pass's,
    /// in the Step 3 mapping files, the Step 4 combine and the output causes.
    /// A pass that skips that work is safe only while every such thing is
    /// known. Each enum those files classify sources, targets or triggers
    /// with has every member classified here, the string vocabularies the
    /// files switch on are pinned the same way, and every clock read, OS
    /// query and source of randomness in the files is listed by member and
    /// snippet. A new member, literal or read fails until it is classified.
    /// </summary>
    public class QuietPassInventoryI2aTests
    {
        private const string TF = "time-free", TD = "time-dependent", EX = "external input";

        private static readonly string[] Files =
        {
            "InputManager.Step3.MappingSetEval.cs",
            "InputManager.Step3.UpdateOutputStates.cs",
            "InputManager.Step4.CombineOutputStates.cs",
            "InputManager.OutputCauses.cs",
        };

        private const string Mse = "InputManager.Step3.MappingSetEval.cs";
        private const string Uos = "InputManager.Step3.UpdateOutputStates.cs";
        private const string Oc = "InputManager.OutputCauses.cs";

        // ── Enums ──────────────────────────────────────────────────────

        private static readonly Dictionary<Type, Dictionary<string, string>> EnumClasses = new()
        {
            [typeof(TargetKind)] = new()
            {
                ["Button"] = TF, ["BipolarAxis"] = TF, ["Trigger"] = TF, ["PovDirection"] = TF,
            },
            [typeof(MapType)] = new()
            {
                ["None"] = TF, ["Axis"] = TF, ["Button"] = TF, ["Slider"] = TF, ["POV"] = EX,
            },
            [typeof(DeadZoneShape)] = new()
            {
                ["Axial"] = TF, ["Radial"] = TF, ["ScaledRadial"] = TF,
                ["SlopedAxial"] = TF, ["SlopedScaledAxial"] = TF, ["Hybrid"] = TF,
            },
            [typeof(VirtualControllerType)] = new()
            {
                ["Xbox"] = TF, ["PlayStation"] = TD, ["Extended"] = TF, ["Midi"] = TF,
                ["KeyboardMouse"] = TD, ["Nintendo"] = TF, ["Vr"] = TF,
            },
            [typeof(MacroTriggerMode)] = new()
            {
                ["OnPress"] = EX, ["OnRelease"] = EX, ["WhileHeld"] = EX, ["HoldForMs"] = EX, ["DoublePress"] = EX,
                ["TriplePress"] = EX, ["SinglePress"] = EX, ["Toggle"] = EX, ["Turbo"] = EX, ["ShortPress"] = EX,
                ["Always"] = TF, ["CustomExpression"] = TF,
            },
            [typeof(MacroAxisTarget)] = new()
            {
                ["None"] = TF, ["LeftStickX"] = TF, ["LeftStickY"] = TF, ["RightStickX"] = TF,
                ["RightStickY"] = TF, ["LeftTrigger"] = TF, ["RightTrigger"] = TF,
                ["PressureButtonA"] = TF, ["PressureButtonB"] = TF, ["PressureButtonX"] = TF,
                ["PressureButtonY"] = TF, ["PressureLeftShoulder"] = TF, ["PressureRightShoulder"] = TF,
                ["PressureDPadUp"] = TF, ["PressureDPadDown"] = TF, ["PressureDPadLeft"] = TF,
                ["PressureDPadRight"] = TF,
            },
        };

        [Fact]
        public void EveryEnumMemberIsClassified()
        {
            var problems = new List<string>();
            foreach (var (type, table) in EnumClasses)
            {
                var names = Enum.GetNames(type);
                foreach (var n in names.Where(n => !table.ContainsKey(n)))
                    problems.Add($"{type.Name}.{n} has no class in the quiet-pass inventory");
                foreach (var n in table.Keys.Where(n => !names.Contains(n)))
                    problems.Add($"{type.Name}.{n} is classified but no longer exists");
            }
            Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
        }

        // ── How TargetKindResolver files names ─────────────────────────

        [Theory]
        [InlineData(null, TargetKind.Button)]
        [InlineData("", TargetKind.Button)]
        [InlineData("VrLStickX", TargetKind.BipolarAxis)]
        [InlineData("VrRStickY", TargetKind.BipolarAxis)]
        [InlineData("VrLTrigger", TargetKind.Trigger)]
        [InlineData("VrRGrip", TargetKind.Trigger)]
        [InlineData("VrLStickClick", TargetKind.Button)]
        [InlineData("PressureButtonA", TargetKind.Trigger)]
        [InlineData("PressureDPadRight", TargetKind.Trigger)]
        [InlineData("LeftTrigger", TargetKind.Trigger)]
        [InlineData("RightTrigger", TargetKind.Trigger)]
        [InlineData("LeftThumbAxisX", TargetKind.BipolarAxis)]
        [InlineData("LeftThumbAxisY", TargetKind.BipolarAxis)]
        [InlineData("RightThumbAxisX", TargetKind.BipolarAxis)]
        [InlineData("RightThumbAxisY", TargetKind.BipolarAxis)]
        [InlineData(MappingSetMigrator.MotionPitchTarget, TargetKind.BipolarAxis)]
        [InlineData(MappingSetMigrator.MotionYawTarget, TargetKind.BipolarAxis)]
        [InlineData(MappingSetMigrator.MotionRollTarget, TargetKind.BipolarAxis)]
        [InlineData("DPadUp", TargetKind.PovDirection)]
        [InlineData("DPadDown", TargetKind.PovDirection)]
        [InlineData("DPadLeft", TargetKind.PovDirection)]
        [InlineData("DPadRight", TargetKind.PovDirection)]
        [InlineData("DPad", TargetKind.Button)]
        [InlineData("ButtonA", TargetKind.Button)]
        [InlineData("KbmMouseX", TargetKind.Button)]
        [InlineData("RawAxis0", TargetKind.Button)]
        [InlineData("MidiCC0", TargetKind.Button)]
        [InlineData("TouchpadX1", TargetKind.Button)]
        public void TargetKindResolverFilesNamesAsTheInventorySays(string target, TargetKind expected)
            => Assert.Equal(expected, TargetKindResolver.Resolve(target));

        // ── String vocabularies ────────────────────────────────────────

        private static readonly Dictionary<string, string> ActivatorModes = new()
        {
            ["Hold"] = TD, ["Toggle"] = TD, ["Custom"] = TD, ["Cycle"] = EX, ["Sticky"] = TD, ["Passive"] = TF,
        };

        private static readonly Dictionary<string, string> ActivatorKinds = new()
        {
            ["Button"] = EX, ["Chord"] = EX, ["Axis"] = EX,
        };

        private static readonly Dictionary<string, string> SourceKinds = new()
        {
            ["Direct"] = TF, ["InvertOnHold"] = EX, ["Toggle"] = TD, ["RapidTrigger"] = TD,
            ["Incremental"] = TD, ["Ramped"] = TD,
            ["MotionLeanX"] = EX, ["MotionLeanAuxX"] = EX, ["MotionShake"] = EX, ["MotionShakeAux"] = EX,
            ["WindingStick"] = TD, ["AngleToAxisX"] = TD, ["AngleToAxisY"] = TD,
        };

        private static readonly Dictionary<string, string> CombineModes = new()
        {
            ["Custom"] = TF, ["StickTrim"] = TD,
        };

        // Members whose bodies hold the source-kind literals, by file.
        private static readonly (string File, string Member)[] SourceKindMembers =
        {
            (Mse, "KindReadsDescriptor"), (Mse, "ReadsStickPair"), (Mse, "IsRowModifierSource"),
            (Mse, "IsInvertOnHoldActive"), (Mse, "LayerExitCommitStandIn"), (Mse, "SyntheticDirect"),
            (Oc, "ReadsWithoutDescriptor"),
        };

        private static readonly Regex CaseLiteral = new(@"case\s+""(\w+)""\s*:", RegexOptions.Compiled);
        private static readonly Regex AnyLiteral = new(@"""(\w+)""", RegexOptions.Compiled);
        private static readonly Regex CombineLiteral =
            new(@"CombineMode\s*==\s*""(\w+)""|CombineMode\s*,\s*""(\w+)""", RegexOptions.Compiled);

        [Fact]
        public void EveryStringVocabularyLiteralIsClassified()
        {
            var problems = new List<string>();
            string mse = Code(ReadSource(Mse));

            var modes = new HashSet<string>(CaseLiteral.Matches(MemberText(mse, "UpdateActivatorState"))
                .Select(m => m.Groups[1].Value));
            modes.Add(Regex.Match(MemberText(mse, "UpdateActivatorState"), @"Mode\s*\?\?\s*""(\w+)""").Groups[1].Value);
            Compare("ShiftActivator.Mode", modes, ActivatorModes, problems);

            string read = MemberText(mse, "ReadActivatorInput");
            var kinds = new HashSet<string>(CaseLiteral.Matches(read).Select(m => m.Groups[1].Value));
            kinds.Add(Regex.Match(read, @"Kind\s*\?\?\s*""(\w+)""").Groups[1].Value);
            Compare("ShiftActivator.Kind", kinds, ActivatorKinds, problems);

            var sourceKinds = new HashSet<string>();
            foreach (var (file, member) in SourceKindMembers)
                foreach (Match m in AnyLiteral.Matches(MemberText(Code(ReadSource(file)), member)))
                    sourceKinds.Add(m.Groups[1].Value);
            Compare("MappingSource.Kind", sourceKinds, SourceKinds, problems);

            var combine = new HashSet<string>();
            foreach (var file in Files)
                foreach (Match m in CombineLiteral.Matches(Code(ReadSource(file))))
                    combine.Add(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
            Compare("MappingRow.CombineMode", combine, CombineModes, problems);

            Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
        }

        private static void Compare(string vocabulary, HashSet<string> found,
            Dictionary<string, string> table, List<string> problems)
        {
            foreach (var f in found.Where(f => !table.ContainsKey(f)))
                problems.Add($"{vocabulary} literal \"{f}\" has no class in the quiet-pass inventory");
            foreach (var t in table.Keys.Where(t => !found.Contains(t)))
                problems.Add($"{vocabulary} literal \"{t}\" is classified but the files no longer use it");
        }

        // ── Clock, OS and randomness reads ─────────────────────────────

        private static readonly Regex Token = new(
            @"\b(Stopwatch|GetTimestamp|Elapsed\w*|DateTime\.(?:Now|UtcNow|Today)|Environment\.TickCount64"
            + @"|Environment\.TickCount|TickCount64|TickCount|Random\w*|NewGuid|GetAsyncKeyState|GetKeyState"
            + @"|GetKeyboardState|GetCursorPos|GetForegroundWindow|GetSystemMetrics|MonitorFromPoint"
            + @"|MonitorFromWindow|GetMonitorInfo|GetWindowRect|GetLastInputInfo|GetMessageTime"
            + @"|QueryPerformanceCounter|QueryPerformanceFrequency|GetTickCount\w*|timeGetTime|MenuClock|NowMs"
            + @"|TryGetPrimarySize|CurrentFrameDelta|StampFrameDelta)\b",
            RegexOptions.Compiled);

        // A count of passes: a ...Seq field or member stepped or set. A quiet
        // pass skips the work that steps one, so each is listed.
        private static readonly Regex Counter = new(
            @"((?:\+\+|--)\s*(?:[\w\.]+\.)?\w*Seq\w*\b|\b(?:[\w\.]+\.)?\w*Seq\w*\s*(?:\+\+|--|[-+]?=(?![=>])))",
            RegexOptions.Compiled);

        // A member declaration at the partial class's member indent.
        private static readonly Regex Declaration = new(
            @"^\s{8}(?:\[[^\]]*\]\s*)*(?:(?:public|private|internal|protected|static|readonly|sealed|override"
            + @"|unsafe|extern|new|const|partial)\s+)+.*?([A-Za-z_]\w*)\s*(?:<[^>]*>)?\s*(?:\(|=|;|\{|$)",
            RegexOptions.Compiled);

        internal readonly record struct Read(string File, string Member, string Token, string Snippet, int Count);

        // The clock and OS rows of the quiet-pass inventory.
        private static readonly Read[] Listed =
        {
            new(Mse, "BeginFrameMultiSourceTracking", "StampFrameDelta", "StampFrameDelta();", 1),
            // The counts of passes: StickTrim's frame stamp
            // and the source-kind runtimes' copy of it, stepped at the top of
            // every Step 3 outside the quiet slots' skip. Only StickTrim and
            // the stateful kinds read them, and either makes a slot impure.
            new(Mse, "BeginFrameMultiSourceTracking", "pass counter", "_stickTrimFrameSeq++;", 1),
            new(Mse, "BeginFrameMultiSourceTracking", "pass counter", "rt.FrameSeq = _stickTrimFrameSeq;", 1),
            new(Mse, "StickTrimState", "pass counter", "public long LastSeq = -1;", 1),
            new(Mse, "EvaluateStickTrim", "pass counter", "st.LastSeq = seq;", 1),
            new(Mse, "StampFrameDelta", "StampFrameDelta", "private static void StampFrameDelta()", 1),
            new(Mse, "StampFrameDelta", "Stopwatch", "Stopwatch.GetTimestamp() / System.Diagnostics.Stopwatch.Frequency", 2),
            new(Mse, "StampFrameDelta", "GetTimestamp", "Stopwatch.GetTimestamp() / System.Diagnostics.Stopwatch.Frequency", 1),
            new(Mse, "CurrentFrameDelta", "CurrentFrameDelta", "private static double CurrentFrameDelta(int slot)", 1),
            new(Mse, "UpdateActivatorState", "DateTime.UtcNow", "long dpNow = ActivatorClockForTest?.Invoke() ?? System.DateTime.UtcNow.Ticks;", 1),
            new(Mse, "UpdateActivatorState", "DateTime.UtcNow", "long nowTicks = ActivatorClockForTest?.Invoke() ?? System.DateTime.UtcNow.Ticks;", 1),
            new(Mse, "UpdateActivatorState", "MenuClock", "MenuClock.NowMs);", 1),
            new(Mse, "UpdateActivatorState", "NowMs", "MenuClock.NowMs);", 1),
            new(Mse, "LayerExitCommitOpensActivator", "MenuClock", "long nowMs = MenuClock.NowMs;", 1),
            new(Mse, "LayerExitCommitOpensActivator", "NowMs", "long nowMs = MenuClock.NowMs;", 1),
            new(Mse, "StampLayerActivity", "DateTime.UtcNow", "rt.LayerOutputTicks[layer] = ActivatorClockForTest?.Invoke() ?? System.DateTime.UtcNow.Ticks;", 1),
            new(Mse, "ApplyMappingSetToGamepad", "CurrentFrameDelta", "? CurrentFrameDelta(slotIndex)", 1),
            new(Mse, "FindBaseRowForTarget", "Environment.TickCount64", "long nowMs = System.Environment.TickCount64;", 1),
            new(Mse, "ApplyLayerExitCommitRows", "MenuClock", "long nowMs = MenuClock.NowMs;", 1),
            new(Mse, "ApplyLayerExitCommitRows", "NowMs", "long nowMs = MenuClock.NowMs;", 1),
            new(Mse, "LayerExitCommitPressesButton", "MenuClock", "long nowMs = MenuClock.NowMs;", 1),
            new(Mse, "LayerExitCommitPressesButton", "NowMs", "long nowMs = MenuClock.NowMs;", 1),
            new(Mse, "TryLayerExitCommitAxis", "MenuClock", "long nowMs = MenuClock.NowMs;", 1),
            new(Mse, "TryLayerExitCommitAxis", "NowMs", "long nowMs = MenuClock.NowMs;", 1),
            new(Mse, "TryLayerExitCommitTrigger", "MenuClock", "long nowMs = MenuClock.NowMs;", 1),
            new(Mse, "TryLayerExitCommitTrigger", "NowMs", "long nowMs = MenuClock.NowMs;", 1),
            new(Mse, "TryLayerExitCommitTouchpadAxis", "MenuClock", "long nowMs = MenuClock.NowMs;", 1),
            new(Mse, "TryLayerExitCommitTouchpadAxis", "NowMs", "long nowMs = MenuClock.NowMs;", 1),
            new(Mse, "EvaluateButtonRow", "CurrentFrameDelta", "? CurrentFrameDelta(slotIndex) : 0;", 1),
            new(Mse, "EvaluateBipolarAxisRow", "CurrentFrameDelta", "? CurrentFrameDelta(slotIndex) : 0;", 1),
            new(Mse, "EvaluateTouchpadAxisRow", "CurrentFrameDelta", "? CurrentFrameDelta(slotIndex) : 0;", 1),
            new(Mse, "EvaluateRawTriggerRow", "CurrentFrameDelta", "? CurrentFrameDelta(slotIndex) : 0;", 1),
            new(Uos, "ApplyPointerMode", "TryGetPrimarySize", "CursorControlService.TryGetPrimarySize(out int scrW, out int scrH)", 1),
            new(Uos, "ReadMouseRowMotion", "CurrentFrameDelta", "float dt = (float)CurrentFrameDelta(slotIndex);", 1),
            new(Uos, "MouseMotionCounts", "Stopwatch", "long now = System.Diagnostics.Stopwatch.GetTimestamp();", 1),
            new(Uos, "MouseMotionCounts", "GetTimestamp", "long now = System.Diagnostics.Stopwatch.GetTimestamp();", 1),
            new(Uos, "MouseMotionCounts", "Stopwatch", "long freq = System.Diagnostics.Stopwatch.Frequency;", 1),
            new(Uos, "TickGyroMouseSources", "CurrentFrameDelta", "float dt = (float)CurrentFrameDelta(slotIndex);", 1),
            new(Uos, "TickTouchpadMouseSources", "CurrentFrameDelta", "float dt = (float)CurrentFrameDelta(slotIndex);", 1),
            new(Uos, "TickTouchpadMouseSources", "Stopwatch", "long now = System.Diagnostics.Stopwatch.GetTimestamp();", 1),
            new(Uos, "TickTouchpadMouseSources", "GetTimestamp", "long now = System.Diagnostics.Stopwatch.GetTimestamp();", 1),
            new(Uos, "TickTouchpadMouseSources", "Stopwatch", "long freq = System.Diagnostics.Stopwatch.Frequency;", 1),
            new(Uos, "TickFlickStickSources", "CurrentFrameDelta", "double dt = CurrentFrameDelta(slotIndex);", 1),
            new(Uos, "EvalTouchpadFinger", "CurrentFrameDelta", "double passSeconds = Math.Min(CurrentFrameDelta(slotIndex), 0.05);", 1),
            new(Uos, "MapInputToKbmRaw", "CurrentFrameDelta", "(float)CurrentFrameDelta(slotIndex),", 1),
            new(Uos, "MapInputToKbmRaw", "Stopwatch", "System.Diagnostics.Stopwatch.GetTimestamp(),", 1),
            new(Uos, "MapInputToKbmRaw", "GetTimestamp", "System.Diagnostics.Stopwatch.GetTimestamp(),", 1),
            new(Uos, "MapInputToKbmRaw", "Stopwatch", "System.Diagnostics.Stopwatch.Frequency,", 1),
        };

        internal readonly record struct Hit(string File, int Line, string Member, string Token, string Text);

        /// <summary>Every clock, OS or randomness token on a code line of
        /// <paramref name="text"/>, with the member it sits in. Comment
        /// lines and trailing comments are left out.</summary>
        internal static List<Hit> Scan(string file, string text)
        {
            var hits = new List<Hit>();
            string member = "?";
            var lines = text.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                string trimmed = line.TrimStart();
                if (trimmed.StartsWith("//", StringComparison.Ordinal) || trimmed.StartsWith("*", StringComparison.Ordinal))
                    continue;
                string code = StripTrailingComment(line);
                var decl = Declaration.Match(code);
                if (decl.Success) member = decl.Groups[1].Value;
                foreach (Match m in Token.Matches(code))
                    hits.Add(new Hit(file, i + 1, member, m.Groups[1].Value, code.Trim()));
                foreach (Match m in Counter.Matches(code))
                    hits.Add(new Hit(file, i + 1, member, "pass counter", code.Trim()));
            }
            return hits;
        }

        /// <summary>The hits no listed read accounts for, and the listed
        /// reads whose count no longer matches.</summary>
        internal static List<string> Unaccounted(IEnumerable<Hit> hits, IEnumerable<Read> listed)
        {
            var problems = new List<string>();
            var reads = listed.ToList();
            var claimed = new int[reads.Count];
            foreach (var h in hits)
            {
                int idx = reads.FindIndex(r => r.File == h.File && r.Member == h.Member && r.Token == h.Token
                    && h.Text.Contains(r.Snippet, StringComparison.Ordinal));
                if (idx < 0)
                {
                    problems.Add($"{h.File}:{h.Line} {h.Member}: {h.Token} is not in the quiet-pass inventory: {h.Text}");
                    continue;
                }
                claimed[idx]++;
            }
            for (int i = 0; i < reads.Count; i++)
                if (claimed[i] != reads[i].Count)
                    problems.Add($"{reads[i].File} {reads[i].Member}: {reads[i].Token} \"{reads[i].Snippet}\" "
                        + $"listed {reads[i].Count}, found {claimed[i]}");
            return problems;
        }

        [Fact]
        public void EveryClockOsAndRandomReadIsListed()
        {
            var hits = Files.SelectMany(f => Scan(f, ReadSource(f))).ToList();
            var problems = Unaccounted(hits, Listed);
            Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
        }

        /// <summary>The scanner itself: a read in a member is found and
        /// named, a read in a comment is not.</summary>
        [Fact]
        public void ANewPassCounterFails()
        {
            const string text =
                "    public partial class InputManager\n"
                + "    {\n"
                + "        private static void Probe(int slot)\n"
                + "        {\n"
                + "            _probeFrameSeq++;\n"
                + "            rt.ProbeSeq = 4;\n"
                + "        }\n"
                + "    }\n";
            var problems = Unaccounted(Scan("Probe.cs", text), Listed);
            Assert.Equal(2, problems.Count(p => p.Contains("Probe: pass counter")));
        }

        [Fact]
        public void TheScannerNamesAReadAndIgnoresComments()
        {
            const string text =
                "    public partial class InputManager\n"
                + "    {\n"
                + "        private static long Probe(int slot)\n"
                + "        {\n"
                + "            // DateTime.UtcNow in a comment\n"
                + "            long t = System.DateTime.UtcNow.Ticks; // Stopwatch in a trailing comment\n"
                + "            return t + System.Environment.TickCount64;\n"
                + "        }\n"
                + "    }\n";
            var hits = Scan("Probe.cs", text);
            Assert.Equal(2, hits.Count);
            Assert.All(hits, h => Assert.Equal("Probe", h.Member));
            Assert.Equal(new[] { "DateTime.UtcNow", "Environment.TickCount64" }, hits.Select(h => h.Token));
            var problems = Unaccounted(hits, new[] { new Read("Probe.cs", "Probe", "DateTime.UtcNow", "long t =", 1) });
            Assert.Single(problems);
            Assert.Contains("Probe.cs:7 Probe: Environment.TickCount64", problems[0]);
        }

        // ── Source access ──────────────────────────────────────────────

        private static string StripTrailingComment(string line)
        {
            bool inString = false;
            for (int j = 0; j + 1 < line.Length; j++)
            {
                char c = line[j];
                if (c == '"' && (j == 0 || line[j - 1] != '\\')) inString = !inString;
                else if (!inString && c == '/' && line[j + 1] == '/') return line.Substring(0, j);
            }
            return line;
        }

        /// <summary>The file's text with comment lines and trailing comments
        /// blanked, so literals and tokens are read from code alone.</summary>
        private static string Code(string text)
        {
            var sb = new StringBuilder(text.Length);
            foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
            {
                string t = line.TrimStart();
                sb.Append(t.StartsWith("//", StringComparison.Ordinal) || t.StartsWith("*", StringComparison.Ordinal)
                    ? "" : StripTrailingComment(line)).Append('\n');
            }
            return sb.ToString();
        }

        /// <summary>A member's body: its braces, or for an expression-bodied
        /// member the text from => to the closing semicolon.</summary>
        private static string MemberText(string code, string member)
        {
            var decl = new Regex(@"^\s{8}(?:(?:public|private|internal|protected|static|readonly)\s+)+[^\n=]*?\b"
                + Regex.Escape(member) + @"\s*\(", RegexOptions.Multiline).Match(code);
            Assert.True(decl.Success, $"member {member} not found");
            int i = decl.Index + decl.Length, depth = 1;
            while (depth > 0) { if (code[i] == '(') depth++; else if (code[i] == ')') depth--; i++; }
            while (char.IsWhiteSpace(code[i])) i++;
            int start = i;
            if (code[i] == '=' && code[i + 1] == '>')
            {
                int braces = 0;
                while (!(code[i] == ';' && braces == 0)) { if (code[i] == '{') braces++; else if (code[i] == '}') braces--; i++; }
                return code.Substring(start, i - start);
            }
            Assert.Equal('{', code[i]);
            depth = 0;
            do { if (code[i] == '{') depth++; else if (code[i] == '}') depth--; i++; } while (depth > 0);
            return code.Substring(start, i - start);
        }

        /// <summary>PADFORGE_QUIET_SCAN_ROOT points the scan at another
        /// tree holding the same relative paths (the mutation run uses a
        /// copy). Unset, it is the checkout that holds PadForge.sln.</summary>
        private static string ReadSource(string file)
        {
            string root = Environment.GetEnvironmentVariable("PADFORGE_QUIET_SCAN_ROOT");
            if (string.IsNullOrEmpty(root))
            {
                var d = new DirectoryInfo(AppContext.BaseDirectory);
                while (d != null && !File.Exists(Path.Combine(d.FullName, "PadForge.sln"))) d = d.Parent;
                Assert.NotNull(d);
                root = d.FullName;
            }
            return File.ReadAllText(Path.Combine(root, "PadForge.App", "Common", "Input", file));
        }
    }
}
