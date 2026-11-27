using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using PadForge.Engine.Common.Mapping;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The inventory a quiet-pass skip of the poll loop rests on, for the
    /// mapping library (PadForge.Engine/Common/Mapping). A skip reuses the
    /// last pass's result when every device snapshot and the configuration
    /// are unchanged, which is safe only while nothing else in the library
    /// can change an output or a state. These tests hold the library to the
    /// list that was checked: every enum member that classifies a source, a
    /// kind, a target or a read carries a class, every kind string the
    /// evaluator switches on carries one, and every clock read, random
    /// source and app or OS callback read in the seven files is listed by
    /// its member and its token with a count. A new one fails here until
    /// it is classified, so the skip's wake rules can be checked against it.
    /// </summary>
    public class QuietPassInventoryI2bTests
    {
        private const string TimeFree = "time-free";
        private const string TimeDependent = "time-dependent";
        private const string External = "external input";

        private static readonly string[] Files =
        {
            "SourceCoercion.cs", "SourceKindRuntime.cs", "BoundedReads.cs", "SourceEvaluator.cs",
            "MappingExpression.cs", "CombineHelper.cs", "TargetKind.cs",
        };

        // ── Enums ──────────────────────────────────────────────────────────

        /// <summary>Every enum declared in the seven files: its declared
        /// name, its runtime type name, and each member's class.</summary>
        private static readonly (string Declared, string Type, Dictionary<string, string> Members)[] Enums =
        {
            ("TargetKind", "PadForge.Engine.Common.Mapping.TargetKind", Classes(TimeFree,
                "Button", "BipolarAxis", "Trigger", "PovDirection")),
            ("ParseError", "PadForge.Engine.Common.Mapping.MappingExpression+ParseError", Classes(TimeFree,
                "UnexpectedTokenAtEnd", "InvalidNumber", "SingleEqualsNotSupported", "UnexpectedCharacter",
                "ExpectedColonInTernary", "ExpectedRParen", "ExpectedRParenAfterArgs",
                "ExpectedRBracketAfterIndex", "ExpectedTokenSuffix", "UnknownIdentifier", "UnexpectedToken",
                "UnexpectedParseError")),
            ("TokenKind", "PadForge.Engine.Common.Mapping.MappingExpression+TokenKind", Classes(TimeFree,
                "Number", "Identifier", "LParen", "RParen", "LBracket", "RBracket", "Comma",
                "Plus", "Minus", "Star", "Slash", "Percent", "Lt", "Le", "Gt", "Ge", "Eq", "Ne",
                "AndAnd", "OrOr", "Not", "Question", "Colon", "End")),
            ("MouseSteerFamily", "PadForge.Engine.Common.Mapping.SourceEvaluator+MouseSteerFamily", new()
            {
                ["None"] = TimeFree,
                ["Speed"] = TimeDependent,
                ["Position"] = TimeDependent + ", " + External,
            }),
            ("LockEdge", "PadForge.Engine.Common.Mapping.SourceKindRuntime+LockEdge", Classes(TimeFree,
                "None", "Enter", "Exit")),
            ("LockSide", "PadForge.Engine.Common.Mapping.SourceKindRuntime+LockSide", Classes(TimeFree,
                "None", "Left", "Right")),
            ("BoundedReadKind", "PadForge.Engine.Common.Mapping.BoundedReadKind", new()
            {
                ["Between"] = TimeFree,
                ["Sector"] = TimeFree,
                ["Stage"] = TimeDependent,
                ["Wedge"] = TimeDependent,
                ["Disc"] = TimeFree,
                ["Hold"] = TimeDependent,
                ["Ring"] = TimeDependent,
                ["Level"] = TimeFree + ", " + External,
                ["Pull"] = TimeDependent,
                ["Press"] = TimeDependent,
            }),
            ("TwoStageMode", "PadForge.Engine.Common.Mapping.TwoStageMode", Classes(TimeDependent,
                "HairTrigger", "HipFire", "HipFireExclusive")),
            ("Engaged", "PadForge.Engine.Common.Mapping.TwoStagePull+Engaged", Classes(TimeFree,
                "Both", "SoftOnly", "FullOnly")),
            ("BoundedGate", "PadForge.Engine.Common.Mapping.BoundedGate", new()
            {
                ["None"] = TimeFree,
                ["Click"] = TimeFree,
                ["Engaged"] = External,
            }),
            ("SourceType", "PadForge.Engine.Common.Mapping.SourceCoercion+SourceType", new()
            {
                ["Unmapped"] = TimeFree,
                ["Button"] = TimeFree,
                ["Axis"] = TimeFree + ", " + TimeDependent,
                ["Slider"] = TimeFree + ", " + TimeDependent,
                ["PovDirection"] = TimeFree,
                ["TouchpadButton"] = TimeFree + ", " + TimeDependent,
                ["Gyro"] = TimeDependent + ", " + External,
                ["TouchpadGesture"] = External,
                ["Motion"] = External,
                ["Midi"] = TimeFree,
                ["MouseCursor"] = External + ", " + TimeDependent,
                ["IrPointer"] = TimeDependent,
                ["BalanceBoard"] = TimeFree + ", " + External,
                ["JoyConIr"] = TimeFree,
                ["JoyCon2Mouse"] = TimeDependent,
                ["MouseGesture"] = External,
                ["IrOffscreen"] = TimeDependent,
                ["FlickStick"] = TimeDependent,
                ["TouchpadPointer"] = TimeFree,
                ["MenuItem"] = External,
                ["StickRing"] = TimeFree,
                ["GyroLean"] = TimeDependent + ", " + External,
                ["CapSense"] = TimeFree,
                ["Rumble"] = External,
                ["NfcTag"] = TimeFree,
                ["VoicePhrase"] = TimeFree,
                ["RingCon"] = TimeFree,
                ["AnalogKey"] = TimeFree,
                ["MouseTravel"] = TimeDependent + ", " + External,
            }),
            ("GyroSide", "PadForge.Engine.Common.Mapping.SourceCoercion+GyroSide", Classes(TimeDependent + ", " + External,
                "Fused", "Left", "Right")),
        };

        /// <summary>The kind strings SourceEvaluator reads, with their class.
        /// Kinds are strings, so the scan below takes them from the
        /// evaluator's own literals.</summary>
        private static readonly Dictionary<string, string> Kinds = new()
        {
            ["Direct"] = TimeFree,
            ["Incremental"] = TimeDependent,
            ["Ramped"] = TimeDependent,
            ["Toggle"] = TimeFree,
            ["RapidTrigger"] = TimeFree,
            ["WindingStick"] = TimeDependent,
            ["AngleToAxisX"] = TimeFree,
            ["AngleToAxisY"] = TimeFree,
            ["MotionLeanX"] = External,
            ["MotionLeanAuxX"] = External,
            ["MotionShake"] = External,
            ["MotionShakeAux"] = External,
            ["MouseTravel"] = TimeDependent + ", " + External,
        };

        private static Dictionary<string, string> Classes(string cls, params string[] members)
            => members.ToDictionary(m => m, _ => cls);

        // ── Clock, random and callback reads ──────────────────────────────

        /// <summary>One listed read: the file, the scan's category, the
        /// member that holds it, the token as written, how many times it
        /// appears there, and the inventory row it answers to.</summary>
        private readonly record struct Listed(string File, string Category, string Member, string Token, int Count, string Row);

        private static readonly Listed[] Reads =
        {
            // SourceCoercion.cs
            new("SourceCoercion.cs", "clock", "NoteJoyConIrReadRequest", "Environment.TickCount64", 1, "C19 keep-alive, 10 s"),
            new("SourceCoercion.cs", "clock", "NoteNfcReadRequest", "Environment.TickCount64", 1, "C19 keep-alive, 10 s"),
            new("SourceCoercion.cs", "clock", "NoteRingConReadRequest", "Environment.TickCount64", 1, "C19 keep-alive, 10 s"),
            new("SourceCoercion.cs", "clock", "ReadIrOffscreen", "Environment.TickCount64", 1, "C4 150 ms debounce"),
            new("SourceCoercion.cs", "clock", "ReadJoyCon2MouseMotion", "System.Diagnostics.Stopwatch.GetTimestamp", 1, "C6 velocity window"),
            new("SourceCoercion.cs", "os", "ApplyDualThresholdSmoothing", "PollHzProvider", 1, "C2 ring size, configuration"),
            new("SourceCoercion.cs", "os", "ApplySimulatedGyro", "SimulatedGyroProvider", 1, "C12 readout path"),
            new("SourceCoercion.cs", "os", "ApplySyntheticPressure", "TouchpadSyntheticPressureProvider", 1, "C26 configuration"),
            new("SourceCoercion.cs", "os", "BeginPollFrame", "Environment.CurrentManagedThreadId", 1, "C1 poll thread identity"),
            new("SourceCoercion.cs", "os", "GetGyroTuning", "GyroTuningProvider", 1, "C26 configuration"),
            new("SourceCoercion.cs", "os", "GetPassthroughGyro", "AimEngageStateProvider", 1, "C13 engage bit"),
            new("SourceCoercion.cs", "os", "PostIrForget", "Environment.CurrentManagedThreadId", 1, "C27 apply or queue"),
            new("SourceCoercion.cs", "os", "ReadAsBipolar", "AimEngageStateProvider", 1, "C23 engage bit"),
            new("SourceCoercion.cs", "os", "ReadAsBipolar", "MenuItemFiredProvider", 1, "C22 menu pulse"),
            new("SourceCoercion.cs", "os", "ReadAsBipolar", "MouseGestureFiredProvider", 1, "C22 gesture pulse"),
            new("SourceCoercion.cs", "os", "ReadAsBipolar", "TouchpadGestureAxisProvider", 1, "C22 gesture axis"),
            new("SourceCoercion.cs", "os", "ReadAsBipolar", "TouchpadGestureFiredProvider", 1, "C22 gesture pulse"),
            new("SourceCoercion.cs", "os", "ReadAsBool", "AimEngageStateProvider", 1, "C23 engage bit"),
            new("SourceCoercion.cs", "os", "ReadAsBool", "MenuItemFiredProvider", 1, "C22 menu pulse"),
            new("SourceCoercion.cs", "os", "ReadAsBool", "MouseGestureFiredProvider", 1, "C22 gesture pulse"),
            new("SourceCoercion.cs", "os", "ReadAsBool", "TouchpadGestureAxisProvider", 1, "C22 gesture axis"),
            new("SourceCoercion.cs", "os", "ReadAsBool", "TouchpadGestureFiredProvider", 1, "C22 gesture pulse"),
            new("SourceCoercion.cs", "os", "ReadAsUnipolar", "AimEngageStateProvider", 1, "C23 engage bit"),
            new("SourceCoercion.cs", "os", "ReadAsUnipolar", "MenuItemFiredProvider", 1, "C22 menu pulse"),
            new("SourceCoercion.cs", "os", "ReadAsUnipolar", "MouseGestureFiredProvider", 1, "C22 gesture pulse"),
            new("SourceCoercion.cs", "os", "ReadAsUnipolar", "TouchpadGestureAxisProvider", 1, "C22 gesture axis"),
            new("SourceCoercion.cs", "os", "ReadAsUnipolar", "TouchpadGestureFiredProvider", 1, "C22 gesture pulse"),
            new("SourceCoercion.cs", "os", "ReadCalibratedGyroRate", "GyroAuxBiasProvider", 1, "C12 calibration"),
            new("SourceCoercion.cs", "os", "ReadCalibratedGyroRate", "GyroBiasProvider", 1, "C12 calibration"),
            new("SourceCoercion.cs", "os", "ReadCalibratedGyroRate", "HasGyroAuxProvider", 1, "C12 device"),
            new("SourceCoercion.cs", "os", "ReadCalibratedGyroRate", "SimulatedGyroProvider", 1, "C12 accelerometer estimator"),
            new("SourceCoercion.cs", "os", "ReadGravity", "GravityProvider", 1, "C8 gravity EMA"),
            new("SourceCoercion.cs", "os", "ReadGravity", "GravityProviderAux", 1, "C8 gravity EMA"),
            new("SourceCoercion.cs", "os", "ReadGyroLean", "GyroTiltGravityProvider", 1, "C9 tilt estimator"),
            new("SourceCoercion.cs", "os", "ReadRumbleUnipolar", "SlotRumbleProvider", 1, "C21 game feedback"),
            new("SourceCoercion.cs", "os", "ReadShakeEnvelope", "ShakeEnvelopeProvider", 1, "C7 shake envelope"),
            new("SourceCoercion.cs", "os", "ReadShakeEnvelope", "ShakeEnvelopeProviderAux", 1, "C7 shake envelope"),
            new("SourceCoercion.cs", "os", "ReadTouchpadMouseCounts", "TouchpadMouseSettingsProvider", 1, "C26 configuration"),
            new("SourceCoercion.cs", "os", "ReadTunedBalanceBoard", "BalanceCalibrationProvider", 1, "C24 calibration"),
            new("SourceCoercion.cs", "os", "ReadTunedGyroRate", "AimEngageStateProvider", 1, "C11 engage bit"),
            new("SourceCoercion.cs", "os", "ReadTunedGyroRate", "CompassYawCorrectionProvider", 1, "C11 compass rate"),
            new("SourceCoercion.cs", "os", "ReadTunedIrPointer", "IrTuningProvider", 1, "C26 configuration"),
            new("SourceCoercion.cs", "os", "ReadTunedMouseCursor", "MouseCursorProvider", 1, "C14 OS cursor"),
            new("SourceCoercion.cs", "os", "ReadTunedTouchpadPointer", "TouchpadMouseSettingsProvider", 1, "C26 configuration"),
            new("SourceCoercion.cs", "os", "ReadingDevice", "GamepadPlacementProvider", 1, "C26 device placement"),
            new("SourceCoercion.cs", "os", "ResolveStickDeflection", "SlotStickDeflectionProvider", 1, "C11 mapped thumbs"),
            new("SourceCoercion.cs", "os", "TravelPosition", "TravelPositionProvider", 1, "C25 the app's wheel"),
            new("SourceCoercion.cs", "os", "TryReadTouchpadAxis", "TouchpadMouseSettingsProvider", 2, "C26 configuration"),
            // SourceKindRuntime.cs
            new("SourceKindRuntime.cs", "clock", "SteerStateFor", "System.Diagnostics.Stopwatch.Frequency", 1, "K10 constant, not a clock read"),
            new("SourceKindRuntime.cs", "clock", "TickMouseSpeed", "System.Diagnostics.Stopwatch.Frequency", 1, "K8 constant, not a clock read"),
            new("SourceKindRuntime.cs", "os", "FlickWindowSamples", "PollHzProvider", 1, "K15 configuration"),
            new("SourceKindRuntime.cs", "os", "ReadKey", "KeyHeldProvider", 1, "K13 another controller"),
            new("SourceKindRuntime.cs", "os", "ReadKeyOn", "KeyHeldBackProvider", 1, "K13 macro and activator state"),
            new("SourceKindRuntime.cs", "os", "ReadTravelRoad", "MouseTravelRoadProvider", 1, "K7d telemetry, keep-alive 3 s"),
            new("SourceKindRuntime.cs", "os", "RelativeAxisCounts", "RelativeAxisTotalProvider", 1, "K7b HID running total"),
            new("SourceKindRuntime.cs", "os", "TickMousePosition", "MouseCursorPointProvider", 1, "K9 OS pointer"),
            new("SourceKindRuntime.cs", "os", "TickMousePosition", "MouseCursorProvider", 1, "K9 OS pointer"),
            new("SourceKindRuntime.cs", "os", "TickMouseTravel", "MouseTravelForceProvider", 1, "K7e game force"),
            // BoundedReads.cs
            new("BoundedReads.cs", "clock", "Engaged", "System.Diagnostics.Stopwatch.Frequency", 1, "B5 constant, not a clock read"),
            new("BoundedReads.cs", "clock", "Engaged", "System.Diagnostics.Stopwatch.GetTimestamp", 1, "B5 1/120 s hold, due at Until"),
            new("BoundedReads.cs", "clock", "ReadRing", "System.Diagnostics.Stopwatch.Frequency", 1, "B6 constant, not a clock read"),
            new("BoundedReads.cs", "clock", "ReadRing", "System.Diagnostics.Stopwatch.GetTimestamp", 1, "B6 debounce, due at Until"),
            new("BoundedReads.cs", "os", "Position", "AimEngageStateProvider", 1, "B8 engage bit"),
            new("BoundedReads.cs", "os", "ReadLevel", "AimEngageStateProvider", 1, "B8 engage bit"),
            // SourceEvaluator.cs
            new("SourceEvaluator.cs", "os", "EvaluateForBipolarAxisTarget", "SourceRestsAtZeroProvider", 1, "E3 device"),
            new("SourceEvaluator.cs", "os", "MouseSteerOf", "IsMouseDeviceProvider", 1, "E2 device"),
        };

        // ── The scanner ───────────────────────────────────────────────────

        /// <summary>One occurrence the scan found.</summary>
        internal readonly record struct Hit(string File, string Category, string Member, string Token);

        private static readonly (string Category, Regex Pattern)[] Patterns =
        {
            ("clock", new Regex(
                @"System\.Diagnostics\.Stopwatch\.\w+|\bStopwatch\.\w+|\bStopwatch\b|\bGetTimestamp\b|\bElapsed\w*"
                + @"|\bDateTime\.(?:Now|UtcNow|Today)\b|\bEnvironment\.TickCount64\b|\bEnvironment\.TickCount\b"
                + @"|\bTickCount64\b|\bTickCount\b|\bQueryPerformance\w*|\bGetTickCount\w*|\btimeGetTime\b",
                RegexOptions.CultureInvariant)),
            ("random", new Regex(@"\bRandom\w*\b|\bGuid\.NewGuid\b|\bRandomNumberGenerator\b", RegexOptions.CultureInvariant)),
            ("os", new Regex(
                @"\bEnvironment\.\w+|\bDllImport\b|\bLibraryImport\b|\bextern\b|\bThread\.\w+|\bProcess\.\w+"
                + @"|\bRegistry\.\w+|\bGC\.\w+|\b[A-Z]\w*Provider\w*\b",
                RegexOptions.CultureInvariant)),
        };

        private static readonly Regex TypeLine = new(
            @"^\s*(?:(?:public|private|internal|protected|static|readonly|sealed|abstract|partial)\s+)*(?:class|struct|enum|record|interface)\s+(\w+)",
            RegexOptions.CultureInvariant);

        private static readonly Regex MemberLine = new(
            @"^\s*(?:(?:public|private|internal|protected|static|readonly|override|sealed|unsafe|extern|async|new|virtual|const|abstract)\s+)+"
            + @"(?:[\w<>\[\],\.\?\(\) ]+?\s+(\w+)\s*(?:<[^>]*>)?\s*(?:\(|\{|=>|=|;)|(\w+)\s*\()",
            RegexOptions.CultureInvariant);

        private static readonly Regex AutoProperty = new(@"\{\s*get;\s*set;\s*\}", RegexOptions.CultureInvariant);

        /// <summary>Every clock, random and callback token in the code of one
        /// file, with comments and string contents taken out first, each
        /// under the member whose declaration last came before it.</summary>
        internal static List<Hit> Scan(string fileName, string text)
        {
            var hits = new List<Hit>();
            string member = "(file)";
            foreach (string line in StripCode(text, keepStrings: false).Split('\n'))
            {
                var type = TypeLine.Match(line);
                var decl = MemberLine.Match(line);
                if (type.Success) member = type.Groups[1].Value;
                else if (decl.Success) member = decl.Groups[1].Success ? decl.Groups[1].Value : decl.Groups[2].Value;
                // A provider's own declaration is not a read of it.
                if (AutoProperty.IsMatch(line)) continue;
                var claimed = new List<(int Start, int End)>();
                foreach (var (category, pattern) in Patterns)
                {
                    foreach (Match m in pattern.Matches(line))
                    {
                        if (claimed.Any(c => m.Index < c.End && c.Start < m.Index + m.Length)) continue;
                        claimed.Add((m.Index, m.Index + m.Length));
                        hits.Add(new Hit(fileName, category, member, m.Value));
                    }
                }
            }
            return hits;
        }

        /// <summary>What the scan found that the list does not hold at the
        /// listed count, and what the list holds that the scan no longer
        /// finds. Empty when the two agree.</summary>
        internal static List<string> Compare(IEnumerable<Hit> hits)
        {
            var found = hits.GroupBy(h => h).ToDictionary(g => g.Key, g => g.Count());
            var listed = Reads.ToDictionary(r => new Hit(r.File, r.Category, r.Member, r.Token), r => r.Count);
            var problems = new List<string>();
            foreach (var (hit, count) in found)
            {
                listed.TryGetValue(hit, out int want);
                if (count != want)
                    problems.Add($"unlisted or recounted: new(\"{hit.File}\", \"{hit.Category}\", \"{hit.Member}\", \"{hit.Token}\", {count}, \"?\") listed {want}");
            }
            foreach (var (hit, want) in listed)
            {
                if (!found.ContainsKey(hit))
                    problems.Add($"listed but gone: {hit.File} {hit.Category} {hit.Member} {hit.Token} x{want}");
            }
            return problems;
        }

        /// <summary>The text with comments blanked, and string and char
        /// literal contents blanked unless <paramref name="keepStrings"/>.
        /// Lengths and line breaks are kept. An interpolated string's holes
        /// stay code.</summary>
        internal static string StripCode(string text, bool keepStrings)
        {
            var o = text.ToCharArray();
            int n = text.Length, i = 0;
            void Blank(int a, int b)
            {
                for (int k = Math.Max(a, 0); k < b && k < n; k++)
                    if (o[k] != '\n' && o[k] != '\r') o[k] = ' ';
            }
            void BlankLiteral(int a, int b)
            {
                if (!keepStrings) Blank(a, b);
            }
            while (i < n)
            {
                char c = text[i];
                char nx = i + 1 < n ? text[i + 1] : '\0';
                if (c == '/' && nx == '/')
                {
                    int j = text.IndexOf('\n', i);
                    if (j < 0) j = n;
                    Blank(i, j);
                    i = j;
                    continue;
                }
                if (c == '/' && nx == '*')
                {
                    int j = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    j = j < 0 ? n : j + 2;
                    Blank(i, j);
                    i = j;
                    continue;
                }
                if (c == '\'')
                {
                    int j = i + 1;
                    if (j < n && text[j] == '\\') j += 2; else j++;
                    while (j < n && text[j] != '\'' && text[j] != '\n') j++;
                    if (j < n && text[j] == '\'')
                    {
                        BlankLiteral(i + 1, j);
                        i = j + 1;
                        continue;
                    }
                }
                bool opens = c == '"'
                    || ((c == '$' || c == '@') && (nx == '"'
                        || ((nx == '$' || nx == '@') && i + 2 < n && text[i + 2] == '"')));
                if (opens)
                {
                    int q = text.IndexOf('"', i);
                    string prefix = text.Substring(i, q - i);
                    bool interpolated = prefix.Contains('$');
                    bool verbatim = prefix.Contains('@');
                    int j = q + 1, start = j;
                    while (j < n)
                    {
                        char ch = text[j];
                        if (verbatim && ch == '"' && j + 1 < n && text[j + 1] == '"') { j += 2; continue; }
                        if (!verbatim && ch == '\\') { j += 2; continue; }
                        if (interpolated && ch == '{')
                        {
                            if (j + 1 < n && text[j + 1] == '{') { j += 2; continue; }
                            BlankLiteral(start, j);
                            int depth = 1, k = j + 1;
                            while (k < n && depth > 0)
                            {
                                if (text[k] == '"')
                                {
                                    int e = text.IndexOf('"', k + 1);
                                    if (e < 0) e = n;
                                    BlankLiteral(k + 1, e);
                                    k = e + 1;
                                    continue;
                                }
                                if (text[k] == '{') depth++;
                                else if (text[k] == '}') depth--;
                                k++;
                            }
                            j = k;
                            start = j;
                            continue;
                        }
                        if (ch == '"') break;
                        j++;
                    }
                    BlankLiteral(start, j);
                    i = j + 1;
                    continue;
                }
                i++;
            }
            return new string(o);
        }

        private static string MappingDir()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "PadForge.sln")))
                d = d.Parent;
            Assert.NotNull(d);
            return Path.Combine(d.FullName, "PadForge.Engine", "Common", "Mapping");
        }

        private static Dictionary<string, string> ReadFiles()
            => Files.ToDictionary(f => f, f => File.ReadAllText(Path.Combine(MappingDir(), f)));

        private static List<Hit> ScanAll(Dictionary<string, string> texts)
            => texts.SelectMany(kv => Scan(kv.Key, kv.Value)).ToList();

        // ── Tests ─────────────────────────────────────────────────────────

        [Fact]
        public void EveryClockRandomAndCallbackReadIsListed()
        {
            var problems = Compare(ScanAll(ReadFiles()));
            Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
        }

        [Fact]
        public void ASecondClockReadInAListedMemberFails()
        {
            // Engaged already holds one listed GetTimestamp, so this checks
            // the count and not only the member.
            var texts = ReadFiles();
            const string anchor = "long now = System.Diagnostics.Stopwatch.GetTimestamp();";
            Assert.Contains(anchor, texts["BoundedReads.cs"]);
            int at = texts["BoundedReads.cs"].IndexOf(anchor, StringComparison.Ordinal) + anchor.Length;
            texts["BoundedReads.cs"] = texts["BoundedReads.cs"].Insert(at,
                "\n            long again = System.Diagnostics.Stopwatch.GetTimestamp();");
            var problems = Compare(ScanAll(texts));
            Assert.Contains(problems, p => p.Contains("\"Engaged\"") && p.Contains("GetTimestamp"));
        }

        [Fact]
        public void ANewCallbackReadInANewMemberFails()
        {
            var texts = ReadFiles();
            int at = texts["TargetKind.cs"].LastIndexOf('}');
            at = texts["TargetKind.cs"].LastIndexOf('}', at - 1);
            texts["TargetKind.cs"] = texts["TargetKind.cs"].Insert(at,
                "    public static class QuietProbe\n    {\n"
                + "        public static float Read() => SomeNewProvider?.Invoke() ?? 0f;\n    }\n");
            var problems = Compare(ScanAll(texts));
            Assert.Contains(problems, p => p.Contains("SomeNewProvider") && p.Contains("\"Read\""));
        }

        [Fact]
        public void AClockReadInACommentOrAStringIsNotCounted()
        {
            const string text =
                "class A\n{\n    // Stopwatch.GetTimestamp in a comment\n"
                + "    /* Environment.TickCount64 */\n"
                + "    private static string B() => \"DateTime.Now\" + $\"{Environment.TickCount64}\";\n}\n";
            var hits = Scan("A.cs", text);
            Assert.Single(hits);
            Assert.Equal(new Hit("A.cs", "clock", "B", "Environment.TickCount64"), hits[0]);
        }

        [Fact]
        public void EveryEnumInTheMappingFilesIsClassified()
        {
            var declared = new HashSet<string>();
            foreach (var text in ReadFiles().Values)
                foreach (Match m in Regex.Matches(StripCode(text, keepStrings: false), @"\benum\s+(\w+)"))
                    declared.Add(m.Groups[1].Value);
            var listed = Enums.Select(e => e.Declared).ToHashSet();
            Assert.True(declared.SetEquals(listed),
                "declared but not classified: " + string.Join(", ", declared.Except(listed))
                + ". classified but not declared: " + string.Join(", ", listed.Except(declared)));

            var assembly = typeof(SourceCoercion).Assembly;
            var problems = new List<string>();
            foreach (var (declaredName, typeName, members) in Enums)
            {
                var type = assembly.GetType(typeName, throwOnError: true);
                Assert.True(type.IsEnum, typeName);
                problems.AddRange(EnumMismatches(declaredName, Enum.GetNames(type), members));
            }
            Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
        }

        [Fact]
        public void ANewEnumMemberFails()
        {
            var (declaredName, typeName, members) = Enums.Single(e => e.Declared == "SourceType");
            var names = Enum.GetNames(typeof(SourceCoercion).Assembly.GetType(typeName, true)).Append("SomeNewFamily");
            Assert.Contains(EnumMismatches(declaredName, names, members), p => p.Contains("SomeNewFamily"));
        }

        private static IEnumerable<string> EnumMismatches(string enumName, IEnumerable<string> actual,
            Dictionary<string, string> classified)
        {
            var names = actual.ToHashSet();
            foreach (var name in names)
                if (!classified.TryGetValue(name, out var cls) || string.IsNullOrWhiteSpace(cls))
                    yield return $"{enumName}.{name} has no class";
            foreach (var name in classified.Keys)
                if (!names.Contains(name))
                    yield return $"{enumName}.{name} is classified but gone";
        }

        [Fact]
        public void EveryKindStringTheEvaluatorReadsIsClassified()
        {
            string code = StripCode(File.ReadAllText(Path.Combine(MappingDir(), "SourceEvaluator.cs")), keepStrings: true);
            var read = KindLiterals(code);
            Assert.NotEmpty(read);
            var unlisted = read.Where(k => !Kinds.ContainsKey(k)).ToList();
            var gone = Kinds.Keys.Where(k => !read.Contains(k)).ToList();
            Assert.True(unlisted.Count == 0 && gone.Count == 0,
                "read but not classified: " + string.Join(", ", unlisted) + ". classified but not read: " + string.Join(", ", gone));
        }

        [Fact]
        public void ANewKindStringFails()
        {
            var read = KindLiterals("switch (kind) { case \"Incremental\": break; case \"SomeNewKind\": break; }");
            Assert.Contains("SomeNewKind", read.Where(k => !Kinds.ContainsKey(k)));
        }

        /// <summary>The kind names the evaluator compares or switches on: the
        /// case labels and the literals beside a kind.</summary>
        private static HashSet<string> KindLiterals(string code)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match m in Regex.Matches(code,
                @"case\s+""(\w+)""\s*:|\bkind\s*[!=]=\s*""(\w+)""|\bkind\s*=\s*""(\w+)""|Kind\s+is\s+""(\w+)""(?:\s+or\s+""(\w+)"")*"
                + @"|Equals\(\s*(?:kind|source\.Kind|src\.Kind)\s*,\s*""(\w+)""|\?\?\s*""(\w+)""\s*\)"))
            {
                for (int g = 1; g < m.Groups.Count; g++)
                    foreach (Capture cap in m.Groups[g].Captures)
                        set.Add(cap.Value);
            }
            return set;
        }
    }
}
