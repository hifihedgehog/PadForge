using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using PadForge.Common.Input;
using PadForge.Engine.Menus;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A pass whose device states and settings equal the last pass's may
    /// reuse the last result of the mapping and the macro pass only while
    /// nothing else changes what that pass sends or keeps. These tests hold
    /// the list of what can, for the macro pass, the On-Screen Keyboard and
    /// its engine, the keyboard screens, automation, the problem recorder,
    /// the poll loop's load, pin and throttling files, the touchpad and mouse
    /// gesture recognizers, the script values, the game telemetry values and
    /// the low-level hooks' sets: every member of the enums
    /// those files classify by carries a class, and every clock read, random
    /// draw and system query in their source is listed by member. A new
    /// enum member, or a new read in any member, fails here until it is
    /// classified.
    /// </summary>
    public class QuietPassInventoryI3Tests
    {
        private const string Free = "free";
        private const string Timed = "timed";
        private const string External = "external";

        private static string RepoRoot()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "PadForge.sln")))
                d = d.Parent;
            Assert.NotNull(d);
            return d.FullName;
        }

        private static Type Nested(string name)
        {
            var t = typeof(InputManager).GetNestedType(name, BindingFlags.NonPublic | BindingFlags.Public);
            Assert.NotNull(t);
            return t;
        }

        // free: the member adds no clock, counter or outside reader to a pass
        // whose input equals the last one's. timed: its behavior changes with
        // time or with the pass count on such a pass. external: it reads what
        // another thread or Windows writes.
        private static IEnumerable<(Type Enum, string Members)> EnumClasses() => new (Type, string)[]
        {
            (typeof(MacroTriggerMode),
                "OnPress:free OnRelease:free WhileHeld:timed Always:timed CustomExpression:external HoldForMs:timed "
                + "DoublePress:free TriplePress:free SinglePress:timed Toggle:timed Turbo:timed ShortPress:timed"),
            (typeof(MacroTriggerSource),
                "InputDevice:free OutputController:free GameTelemetry:external ScriptValue:external DeviceConnection:external"),
            (typeof(MacroRepeatMode), "Once:free FixedCount:timed UntilRelease:timed UntilNextPress:timed"),
            (typeof(MacroActionType),
                "ButtonPress:timed ButtonRelease:free KeyPress:timed KeyRelease:free Delay:timed AxisSet:free "
                + "SystemVolume:timed AppVolume:timed MouseMove:timed MouseButtonPress:timed MouseButtonRelease:free "
                + "MouseScroll:timed ToggleTouchpadOverlay:free LightbarColor:timed LightbarColorClear:free "
                + "LightbarModeSet:free LightbarModeCycle:free SetGyroEngaged:free Rumble:timed RumbleStop:free "
                + "RumbleTrigger:timed RumbleTriggerStop:free PlaySound:free SoundStop:free MouseRecenter:free "
                + "MouseFixPosition:free MouseLimitRegion:free DisconnectController:free RunProgram:free TextBlock:timed "
                + "PointerModeCycle:free PointerModeSet:free GuideLedBrightness:free MoveMouseToScreenPosition:free "
                + "RepeatKeyWhileHeld:timed RepeatVcButtonWhileHeld:timed ToggleVcButton:timed ToggleKey:timed "
                + "GyroRecenter:free AxisHold:timed MouseWheelTap:free MouseNudge:free CycleTapList:timed "
                + "ToggleMouseButton:timed ToggleVcAxis:timed RepeatVcAxisWhileHeld:timed ToggleWheel:timed AxisAdd:timed "
                + "ComboBreak:free AxisSetLatched:timed AxisLatchRelease:free AxisScale:timed HeadphoneVolumeUp:free "
                + "HeadphoneVolumeDown:free VoiceListenWhileHeld:timed SwitchLayer:free SetChromaColor:timed "
                + "ShowDreamcastScreen:free ShowKeyboardScreen:free KeyboardScreenMode:free Stopwatch:free "
                + "PanKeyboardScreen:free TriggerEffect:timed TriggerEffectStop:free SetKeyColors:timed ClearKeyColors:free "
                + "ToggleScreenOverlay:free ProfileShortcut:free ToggleCrosshair:free ToggleMagnifier:free "
                + "MagnifierWhileHeld:timed CenterMouseSteering:free ProblemRecording:free "
                + "ToggleTouchController:free ShowTouchControllerPad:free TouchControllerWhileHeld:timed OpenMenu:free"),
            (typeof(MacroLatchDirection), "Toggle:free On:free Off:free"),
            (typeof(MacroAxisSource), "OutputController:free InputDevice:free"),
            (typeof(MacroAxisDirection), "Any:free Positive:free Negative:free"),
            (typeof(MacroOutputChannel),
                "None:free A:free B:free X:free Y:free LB:free RB:free LS:free RS:free Back:free Start:free Guide:free "
                + "DpadUp:free DpadDown:free DpadLeft:free DpadRight:free LT:free RT:free LX:free LY:free RX:free RY:free"),
            (typeof(MacroLightbarColorSource), "Fixed:free RandomHue:external PaletteStep:free"),
            (typeof(MacroLightbarHoldMode), "Reactive:timed Sticky:free"),
            (typeof(MacroRumbleHoldMode), "Reactive:timed Sticky:free"),
            (typeof(MacroTriggerEffectHold), "Duration:timed UntilRelease:free UntilStopped:free"),
            (typeof(MacroKeyColorHold), "Duration:timed UntilRelease:free UntilCleared:free"),
            (typeof(MacroSetGyroEngagedMode), "Toggle:free On:free Off:free"),
            (typeof(ProblemRecordingMode), "Toggle:free Mark:free SaveLastMinute:free"),
            (typeof(PadForge.Services.TouchController.TouchControllerPadStep), "Named:free Next:free Previous:free"),
            (typeof(SwitchProfileMode), "Specific:free Next:free Previous:free ToggleWindow:free ToggleVCsDisabled:free"),
            (typeof(AxisTriggerDirection), "Positive:free Negative:free"),
            (typeof(KeyboardOpenPress),
                "Press:free Hold:timed DoublePress:free Release:free WhileHeld:free ShortPress:free TriplePress:free SinglePress:timed"),
            // Read only while the keyboard is open, and the open keyboard's
            // engine ticks on the clock.
            (typeof(KeyboardControlAction),
                "TypeKey:timed Backspace:timed Space:timed Enter:timed Close:timed ShiftNextKey:timed ShiftRightHand:timed "
                + "SymbolsPage:timed CursorLeft:timed CursorRight:timed MoveUp:timed MoveDown:timed MoveLeft:timed "
                + "MoveRight:timed Suggestion1:timed Suggestion2:timed Suggestion3:timed MoveKeyboard:timed "
                + "TypeLeftHalf:timed TypeRightHalf:timed ArrowUp:timed ArrowDown:timed ArrowLeft:timed ArrowRight:timed "
                + "PickWest:timed PickNorth:timed PickEast:timed PickSouth:timed Capitals:timed Numbers:timed Home:timed "
                + "End:timed SteerUp:timed SteerDown:timed SteerLeft:timed SteerRight:timed Steer2Up:timed "
                + "Steer2Down:timed Steer2Left:timed Steer2Right:timed Pointer1X:timed Pointer1Y:timed "
                + "Pointer1Touch:timed Pointer1Click:timed Pointer2X:timed Pointer2Y:timed Pointer2Touch:timed "
                + "Pointer2Click:timed"),
            (typeof(OskCommandKind), "ClickKey:external ClickWheel:external Close:external"),
            (Nested("OskOpenReason"), "Input:free Layer:free TextFocus:external"),
            (Nested("OskRequestKind"), "Open:free Close:free"),
            (Nested("OskDestKind"), "Windows:external Slot:timed Menu:timed"),
            (Nested("PollStep"), "Sdl:free Sweep:free Read:free Engage:free Map:free Macros:free Motion:free Virtual:free Output:free"),
            (typeof(InputManager.PollPinMode), "Free:free Pinned:free Flip:timed"),
            (typeof(InputManager.PollQosMode), "High:free Default:free Flip:timed"),
            // The touchpad recognizer's states: Accumulating holds the long
            // press and two-finger entry clocks, Cooldown clears the fired
            // set when its time is up.
            (typeof(PadForge.Engine.Touchpad.GestureState), "Idle:free Accumulating:timed Recognizing:free Cooldown:timed"),
            (typeof(PadForge.Common.Input.Telemetry.TelemetryChannel),
                "None:free SpeedKmh:external SpeedMph:external Rpm:external MaxRpm:external RpmPercent:external "
                + "Gear:external ThrottlePercent:external BrakePercent:external ClutchPercent:external "
                + "HandbrakePercent:external SteeringPercent:external Driving:external Variable:external"),
        };

        [Fact]
        public void EveryMemberOfTheClassifyingEnumsHasAClass()
        {
            var problems = new List<string>();
            foreach (var (type, members) in EnumClasses())
            {
                var table = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var pair in members.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    var parts = pair.Split(':');
                    if (parts.Length != 2 || (parts[1] != Free && parts[1] != Timed && parts[1] != External))
                        problems.Add($"{type.Name}: '{pair}' is not member:free, member:timed or member:external");
                    else if (!table.TryAdd(parts[0], parts[1]))
                        problems.Add($"{type.Name}.{parts[0]} is classified twice");
                }
                var names = Enum.GetNames(type);
                foreach (var name in names)
                    if (!table.ContainsKey(name))
                        problems.Add($"{type.Name}.{name} has no class: is it free, timed or external on a quiet pass?");
                foreach (var name in table.Keys)
                    if (Array.IndexOf(names, name) < 0)
                        problems.Add($"{type.Name}.{name} is classified but is no member any more");
            }
            Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
        }

        // ── The source scan ────────────────────────────────────────

        // The InputManager parts are named without their prefix, the rest by
        // their path in the repository.
        private static readonly (string Key, string Path)[] Files =
        {
            Part("Step4b.EvaluateMacros.cs"), Part("OnScreenKeyboard.cs"), Part("OnScreenKeyboard.Output.cs"),
            Part("OnScreenKeyboard.TextFocus.cs"), Part("KeyboardScreens.cs"), Part("Automation.cs"),
            Part("Recording.cs"), Part("PollLoad.cs"), Part("PollPin.cs"), Part("PollQos.cs"),
            // The gesture paths Step 2 ticks and the mapping and macro passes
            // read, the On-Screen Keyboard's engine, the values programs and
            // games hand the Custom Expression triggers, and the hooks' sets.
            Own("PadForge.Engine/Touchpad/GestureRecognizer.cs"),
            Own("PadForge.Engine/Touchpad/TouchpadGestureContext.cs"),
            Own("PadForge.Engine/Touchpad/ShapeRecognizer.cs"),
            Own("PadForge.Engine/Touchpad/AngularMarginRecognizer.cs"),
            Own("PadForge.Engine/Touchpad/SwipeHapticsEvaluator.cs"),
            Own("PadForge.Engine/Touchpad/ClickHapticsEvaluator.cs"),
            Own("PadForge.Engine/Touchpad/TouchpadGestureAutoArm.cs"),
            Own("PadForge.Engine/Mouse/MouseGestureRecognizer.cs"),
            Own("PadForge.Engine/Mouse/MouseGestureContext.cs"),
            Own("PadForge.App/Common/Input/OnScreenKeyboard/OskEngine.cs"),
            Own("PadForge.App/Common/Input/ScriptValues.cs"),
            Own("PadForge.App/Common/Input/Telemetry/GameTelemetryRuntime.cs"),
            Own("PadForge.Engine/Common/InputHookManager.cs"),
        };

        private static (string, string) Part(string name) => (name, "PadForge.App/Common/Input/InputManager." + name);
        private static (string, string) Own(string path) => (path, path);

        /// <summary>The reads the scan finds: clock reads, random draws, and
        /// queries of Windows, SDL, the runtime and the audio stack.</summary>
        internal static readonly Regex Watched = new(
            @"Stopwatch\.(?:GetTimestamp|StartNew)|new Stopwatch\(|\.Elapsed\w*|\.Restart\(\)"
            + @"|DateTime\.(?:Now|UtcNow|Today)\b|Environment\.TickCount(?:64)?\b|MenuClock\.NowMs"
            + @"|SinglePressUtcNow|ClockForTest|\bNow\(\)|\.Ticks\(\)|\bRandom\b|Rng\.Next"
            + @"|GetAsyncKeyState|GetKeyState|GetKeyboardState|GetKeyboardLayout|GetCursorPos|GetForegroundWindow"
            + @"|GetGUIThreadInfo|GetFocus\(|WindowFromPoint|GetWindowThreadProcessId|ForegroundLayout\(|VirtualKeyOf\("
            + @"|MapVirtualKey\w*\(|HoldsKeys\(|HoldsButtons\(|QueryThreadCycleTime\(|GetProcessInformation\("
            + @"|GetSystemCpuSetInformation\(|GetProcessAffinityMask\(|GetEnvironmentVariable\(|Registry\."
            + @"|ProcessImage\.NameOf\(|GetDefaultAudioEndpoint\(|SDL_GetError\(|SDL_JoystickConnected\("
            + @"|FaceButtonLabel\(|GC\.\w+\(",
            RegexOptions.CultureInvariant);

        private static readonly Regex Declaration = new(
            @"^( {8}| {12})(?:\[[^\]]*\]\s*)*(?:(?:public|private|internal|protected|static|readonly|volatile|override"
            + @"|sealed|abstract|async|extern|unsafe|new|partial|const)\s+)+(.*)$",
            RegexOptions.CultureInvariant);

        // An interface member at class depth, with no modifier.
        private static readonly Regex BareDeclaration = new(
            @"^ {8}(?!(?:return|var|if|for|foreach|while|switch|case|else|try|catch|finally|lock|using|throw|break"
            + @"|continue|goto|await|yield)\b)[\w<>\[\],\.\?]+\s+(\w+)\s*\(",
            RegexOptions.CultureInvariant);

        private static readonly Regex DeclaredName = new(
            @"^[\w<>\[\],\.\?\s]*?(\w+)\s*(?:\(|\{|=>|=|;|$)", RegexOptions.CultureInvariant);

        internal readonly record struct Occurrence(string File, int Line, string Member, string Token, string Text);

        /// <summary>Every watched read in <paramref name="lines"/>, with the
        /// member it sits in: the nearest declaration above it at class
        /// depth. Comments are not read.</summary>
        internal static List<Occurrence> Scan(string file, IReadOnlyList<string> lines)
        {
            var found = new List<Occurrence>();
            string member = "?";
            for (int i = 0; i < lines.Count; i++)
            {
                string code = lines[i];
                if (code.TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
                var d = Declaration.Match(code);
                if (d.Success)
                {
                    string rest = d.Groups[2].Value;
                    rest = Regex.Replace(rest, @"^\([^)]*\)\s*", "T ");
                    rest = Regex.Replace(rest, @"<\s*\([^()]*\)", "<T");
                    rest = Regex.Replace(rest, @",\s*\([^()]*\)", ",T");
                    var n = DeclaredName.Match(rest);
                    if (n.Success) member = n.Groups[1].Value;
                }
                else
                {
                    var b = BareDeclaration.Match(code);
                    if (b.Success) member = b.Groups[1].Value;
                }
                int comment = code.IndexOf("//", StringComparison.Ordinal);
                string body = comment < 0 ? code : code.Substring(0, comment);
                string text = Regex.Replace(body.Trim(), @"\s+", " ");
                foreach (Match m in Watched.Matches(body))
                    found.Add(new Occurrence(file, i + 1, member, m.Value, text));
            }
            return found;
        }

        internal readonly record struct Listed(string File, string Member, string Token, string Snippet, int Count, string Why);

        /// <summary>Every watched read the files hold, by file, member, the
        /// read and a piece of its line, with how many such reads the member
        /// holds and what makes it safe or what a skipped pass owes it.</summary>
        internal static readonly Listed[] Table =
        {
            new("PadForge.Engine/Common/InputHookManager.cs", "MapVirtualKeyW", "MapVirtualKeyW(", "private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);", 1, "keyboard layout at a chord replay, hook side"),
            new("PadForge.Engine/Common/InputHookManager.cs", "ReplayKey", "MapVirtualKeyW(", "(ushort)MapVirtualKeyW((uint)code, MAPVK_VK_TO_VSC);", 1, "keyboard layout at a chord replay, hook side"),
            new("PadForge.Engine/Common/InputHookManager.cs", "ChordSwallows", "Environment.TickCount64", "engine.OnEvent(code, isDown, Environment.TickCount64, ident);", 1, "chord clock on the hook thread"),
            new("PadForge.Engine/Common/InputHookManager.cs", "Dispose", "GC.SuppressFinalize(", "GC.SuppressFinalize(this);", 1, "not a read"),
            new("PadForge.Engine/Common/InputHookManager.cs", "GetAsyncKeyState", "GetAsyncKeyState", "private static extern short GetAsyncKeyState(int vKey);", 1, "held keys at the hooks' start and at a desktop switch, hook thread"),
            new("PadForge.Engine/Common/InputHookManager.cs", "IsHeldNow", "GetAsyncKeyState", "(GetAsyncKeyState(vk) & 0x8000) != 0;", 1, "held keys at the hooks' start and at a desktop switch, hook thread"),
            new("Step4b.EvaluateMacros.cs", "GetDefaultAudioEndpoint", "GetDefaultAudioEndpoint(", "int GetDefaultAudioEndpoint(int dataFlow, int", 1, "UI thread audio session list"),
            new("Step4b.EvaluateMacros.cs", "GetActiveAudioProcessNames", "GetDefaultAudioEndpoint(", "enumerator.GetDefaultAudioEndpoint(0, 1, out var device);", 1, "UI thread audio session list"),
            new("Step4b.EvaluateMacros.cs", "GetActiveAudioProcessNames", "ProcessImage.NameOf(", "string name = PadForge.Common.Input.ProcessImage.NameOf(pid);", 1, "UI thread audio session list"),
            new("Step4b.EvaluateMacros.cs", "ReconcileLatchedKeys", "HoldsKeys(", "if (ProgramInputGate.HoldsKeys(cause))", 1, "the program gate's window query, awake while a held key waits"),
            new("Step4b.EvaluateMacros.cs", "EvaluateSlotMacros", "DateTime.UtcNow", "var nowUtcForEdge = DateTime.UtcNow;", 1, "edge continuity stamp, 250 ms"),
            new("Step4b.EvaluateMacros.cs", "EvaluateSlotMacros", "DateTime.UtcNow", "macro.ActionStartTime = DateTime.UtcNow;", 1, "run start"),
            new("Step4b.EvaluateMacros.cs", "LayerExitCommitOpensMacro", "MenuClock.NowMs", "nowMs = PadForge.Engine.Menus.MenuClock.NowMs;", 1, "layer-exit commit window"),
            new("Step4b.EvaluateMacros.cs", "EvaluateDoublePressTrigger", "DateTime.UtcNow", "var now = DateTime.UtcNow;", 1, "Double and Triple Press, read at a rising edge"),
            new("Step4b.EvaluateMacros.cs", "EvaluateTriplePressTrigger", "DateTime.UtcNow", "var now = DateTime.UtcNow;", 1, "Double and Triple Press, read at a rising edge"),
            new("Step4b.EvaluateMacros.cs", "SinglePressUtcNow", "SinglePressUtcNow", "internal Func<DateTime> SinglePressUtcNow { get; set; }", 1, "Single Press window"),
            new("Step4b.EvaluateMacros.cs", "EvaluateSinglePressTrigger", "SinglePressUtcNow", "var now = SinglePressUtcNow?.Invoke() ?? DateTime.UtcNow;", 1, "Single Press window"),
            new("Step4b.EvaluateMacros.cs", "EvaluateSinglePressTrigger", "DateTime.UtcNow", "SinglePressUtcNow?.Invoke() ?? DateTime.UtcNow;", 1, "Single Press window"),
            new("Step4b.EvaluateMacros.cs", "EvaluateHoldForMsTrigger", "DateTime.UtcNow", "macro.TriggerHoldStartUtc = DateTime.UtcNow;", 1, "Hold For window"),
            new("Step4b.EvaluateMacros.cs", "EvaluateHoldForMsTrigger", "DateTime.UtcNow", "&& (DateTime.UtcNow - macro.TriggerHoldStartUtc).TotalMilliseconds", 1, "Hold For window"),
            new("Step4b.EvaluateMacros.cs", "EvaluateShortPressTrigger", "DateTime.UtcNow", "macro.TriggerHoldStartUtc = DateTime.UtcNow;", 1, "Short Press, read at its edges"),
            new("Step4b.EvaluateMacros.cs", "EvaluateShortPressTrigger", "DateTime.UtcNow", "double heldMs = (DateTime.UtcNow - macro.TriggerHoldStartUtc).TotalMilliseconds;", 1, "Short Press, read at its edges"),
            new("Step4b.EvaluateMacros.cs", "ReconcileLatchedMouseButtons", "HoldsButtons(", "(!cause.IsOwn && ProgramInputGate.HoldsButtons())", 1, "the program gate's window query, awake while a held key waits"),
            new("Step4b.EvaluateMacros.cs", "ExecuteMacroActions", "DateTime.UtcNow", "double sincePass = (DateTime.UtcNow - macro.ActionStartTime).TotalMilliseconds;", 1, "repeat pacing"),
            new("Step4b.EvaluateMacros.cs", "ExecuteMacroActions", "DateTime.UtcNow", "macro.ActionStartTime = DateTime.UtcNow;", 1, "repeat pacing"),
            new("Step4b.EvaluateMacros.cs", "ShouldFireOneShot", "DateTime.UtcNow", "var now = DateTime.UtcNow;", 1, "repeat and wheel pacing"),
            new("Step4b.EvaluateMacros.cs", "TickRepeatVcButtonPhase", "DateTime.UtcNow", "var now = DateTime.UtcNow;", 1, "pulse square wave"),
            new("Step4b.EvaluateMacros.cs", "ExecuteSequentialAction", "DateTime.UtcNow", "double actionElapsed = (DateTime.UtcNow - macro.ActionStartTime).TotalMilliseconds;", 1, "action timing in a run"),
            new("Step4b.EvaluateMacros.cs", "WithinReleaseLinger", "DateTime.UtcNow", "var now = DateTime.UtcNow;", 1, "release linger"),
            new("Step4b.EvaluateMacros.cs", "EndMacroColors", "DateTime.UtcNow", "light.MacroOverrideExpiresAtUtc <= DateTime.UtcNow;", 1, "a color with a time, read in the pass that takes its controller away"),
            new("Step4b.EvaluateMacros.cs", "ApplyLightbarColorAction", "DateTime.UtcNow", "DateTime now = DateTime.UtcNow;", 1, "lightbar override timing and its random hue"),
            new("Step4b.EvaluateMacros.cs", "ResolveOverrideLightbarColor", "Rng.Next", "int h = _macroLightbarRng.Next(0, 360);", 1, "lightbar override timing and its random hue"),
            new("Step4b.EvaluateMacros.cs", "ApplyTriggerEffectAction", "Environment.TickCount64", "? Environment.TickCount64 + Math.Max(1, action.TriggerEffectMs)", 1, "effect and key color end time"),
            new("Step4b.EvaluateMacros.cs", "ApplyKeyColorsAction", "Environment.TickCount64", "long now = Environment.TickCount64;", 1, "effect and key color end time"),
            new("Step4b.EvaluateMacros.cs", "_macroLightbarRng", "Random", "private static readonly Random _macroLightbarRng", 2, "lightbar override timing and its random hue"),
            new("Step4b.EvaluateMacros.cs", "AdvanceAction", "DateTime.UtcNow", "macro.ActionStartTime = DateTime.UtcNow;", 1, "action start"),
            new("Step4b.EvaluateMacros.cs", "EvaluateSlotMacrosExtended", "DateTime.UtcNow", "var nowUtcForEdge = DateTime.UtcNow;", 1, "edge continuity stamp, 250 ms"),
            new("Step4b.EvaluateMacros.cs", "EvaluateSlotMacrosExtended", "DateTime.UtcNow", "macro.ActionStartTime = DateTime.UtcNow;", 1, "run start"),
            new("Step4b.EvaluateMacros.cs", "ExecuteMacroActionsExtended", "DateTime.UtcNow", "double sincePass = (DateTime.UtcNow - macro.ActionStartTime).TotalMilliseconds;", 1, "repeat pacing"),
            new("Step4b.EvaluateMacros.cs", "ExecuteMacroActionsExtended", "DateTime.UtcNow", "macro.ActionStartTime = DateTime.UtcNow;", 1, "repeat pacing"),
            new("Step4b.EvaluateMacros.cs", "ExecuteSequentialActionRaw", "DateTime.UtcNow", "double actionElapsed = (DateTime.UtcNow - macro.ActionStartTime).TotalMilliseconds;", 1, "action timing in a run"),
            new("Step4b.EvaluateMacros.cs", "ApplyLightbarModeSetMigrated", "Random", "devCfg.InputReactiveMode = InputReactiveMode.Random;", 1, "InputReactiveMode.Random is a mode, not a draw"),
            new("Step4b.EvaluateMacros.cs", "NoteVolumePostLocked", "Environment.TickCount64", "_volumePostedMs = Environment.TickCount64;", 1, "volume worker thread"),
            new("Step4b.EvaluateMacros.cs", "VolumeWorker", "Environment.TickCount64", "&& Environment.TickCount64 - _volumePostedMs", 1, "volume worker thread"),
            new("Step4b.EvaluateMacros.cs", "SetSystemVolume", "DateTime.UtcNow", "bool inCorrectionWindow = (DateTime.UtcNow - _lastOsdTriggerTime).TotalMilliseconds", 1, "volume worker thread"),
            new("Step4b.EvaluateMacros.cs", "SetSystemVolume", "Environment.TickCount64", "if (Environment.TickCount64 < _audioEndpointRetryAtMs)", 1, "volume worker thread"),
            new("Step4b.EvaluateMacros.cs", "SetSystemVolume", "GetDefaultAudioEndpoint(", "enumerator.GetDefaultAudioEndpoint(0 /* eRender */,", 1, "volume worker thread"),
            new("Step4b.EvaluateMacros.cs", "SetSystemVolume", "DateTime.UtcNow", "var now = DateTime.UtcNow;", 1, "volume worker thread"),
            new("Step4b.EvaluateMacros.cs", "SetSystemVolume", "Environment.TickCount64", "_audioEndpointRetryAtMs = Environment.TickCount64 + AudioComRetryCooldownMs;", 1, "volume worker thread"),
            new("Step4b.EvaluateMacros.cs", "SetAppVolume", "Environment.TickCount64", "if (Environment.TickCount64 < _audioSessionRetryAtMs)", 1, "volume worker thread"),
            new("Step4b.EvaluateMacros.cs", "SetAppVolume", "GetDefaultAudioEndpoint(", "enumerator.GetDefaultAudioEndpoint(0 /* eRender */,", 1, "volume worker thread"),
            new("Step4b.EvaluateMacros.cs", "SetAppVolume", "ProcessImage.NameOf(", "string exeName = ProcessImage.NameOf(pid);", 1, "volume worker thread"),
            new("Step4b.EvaluateMacros.cs", "SetAppVolume", "Environment.TickCount64", "else _audioSessionRetryAtMs = Environment.TickCount64 + AudioComRetryCooldownMs;", 1, "volume worker thread"),
            new("Step4b.EvaluateMacros.cs", "SetAppVolume", "Environment.TickCount64", "_audioSessionRetryAtMs = Environment.TickCount64 + AudioComRetryCooldownMs;", 1, "volume worker thread"),
            new("Step4b.EvaluateMacros.cs", "MacroKeyEvent", "MapVirtualKey(", "return (vk, (ushort)MapVirtualKey(vk, MAPVK_VK_TO_VSC),", 1, "keyboard layout at a key send"),
            new("Step4b.EvaluateMacros.cs", "AppendVkPair", "MapVirtualKey(", "ushort scan = (ushort)MapVirtualKey(vk, MAPVK_VK_TO_VSC);", 1, "keyboard layout at a key send"),
            new("Step4b.EvaluateMacros.cs", "KeepWhatTheGateAllows", "HoldsKeys(", "bool keys = ProgramInputGate.HoldsKeys();", 1, "injector thread gate"),
            new("Step4b.EvaluateMacros.cs", "KeepWhatTheGateAllows", "HoldsButtons(", "buttons = keys || ProgramInputGate.HoldsButtons();", 1, "injector thread gate"),
            new("Step4b.EvaluateMacros.cs", "MapVirtualKey", "MapVirtualKey(", "private static extern uint MapVirtualKey(uint uCode, uint", 1, "keyboard layout at a key send"),
            new("OnScreenKeyboard.cs", "OnScreenKeyboardFilter", "MenuClock.NowMs", "m.RawAtMs = MenuClock.NowMs;", 1, "mask read stamp, Step 2"),
            new("OnScreenKeyboard.cs", "NoteKeyboardMenu", "MenuClock.NowMs", "r.SeenMs = MenuClock.NowMs;", 1, "keyboard menu seen stamp, Step 2"),
            new("OnScreenKeyboard.cs", "ForegroundOrAppliedLayout", "ForegroundLayout(", "? h : OskWindowsKeyboard.ForegroundLayout();", 1, "foreground keyboard layout at a tap"),
            new("OnScreenKeyboard.cs", "TickOnScreenKeyboard", "MenuClock.NowMs", "long now = MenuClock.NowMs;", 1, "keyboard tick clock"),
            new("OnScreenKeyboard.cs", "LabelsOf", "FaceButtonLabel(", "switch (w.FaceButtonLabel(SDL3.SDL.SDL_GAMEPAD_BUTTON_SOUTH))", 1, "face labels at an open"),
            new("OnScreenKeyboard.cs", "LabelsOf", "FaceButtonLabel(", "return w.FaceButtonLabel(SDL3.SDL.SDL_GAMEPAD_BUTTON_EAST)", 1, "face labels at an open"),
            new("OnScreenKeyboard.Output.cs", "QueueDeviceTap", "VirtualKeyOf(", "null ? o(scan) : OskWindowsOutput.VirtualKeyOf(scan, layout);", 1, "foreground keyboard layout at a tap"),
            new("Automation.cs", "Lease", "Now()", "_heard = Now();", 1, "automation sessions' clock"),
            new("Automation.cs", "Heard", "Now()", "=> Volatile.Write(ref _heard, Now());", 1, "automation sessions' clock"),
            new("Automation.cs", "End", "Now()", "Volatile.Write(ref _heard, Now());", 1, "automation sessions' clock"),
            new("Automation.cs", "Renew", "Now()", "long now = Now();", 1, "automation sessions' clock"),
            new("Automation.cs", "ClockForTest", "ClockForTest", "internal static Func<long> ClockForTest;", 1, "automation sessions' clock"),
            new("Automation.cs", "Now", "Now()", "internal static long Now() => ClockForTest?.Invoke()", 1, "automation sessions' clock"),
            new("Automation.cs", "Now", "ClockForTest", "internal static long Now() => ClockForTest?.Invoke() ?? Stopwatch.GetTimestamp();", 1, "automation sessions' clock"),
            new("Automation.cs", "Now", "Stopwatch.GetTimestamp", "Now() => ClockForTest?.Invoke() ?? Stopwatch.GetTimestamp();", 1, "automation sessions' clock"),
            new("Automation.cs", "LandDue", "Now()", "long now = Now();", 1, "automation sessions' clock"),
            new("Automation.cs", "BeginPass", "Stopwatch.GetTimestamp", "void BeginPass() => BeginPass(Stopwatch.GetTimestamp());", 1, "pass clock for program holds, Step 2"),
            new("Automation.cs", "BeginPass", "ClockForTest", "var clock = ClockForTest;", 1, "pass clock for program holds, Step 2"),
            new("Recording.cs", "ReadError", "SDL_GetError(", "string text = SDL3.SDL.SDL_GetError();", 1, "SDL error text for a recording"),
            new("Recording.cs", "ReadError", "SDL_JoystickConnected(", "return SDL3.SDL.SDL_JoystickConnected(sdl.Joystick) ?", 1, "SDL error text for a recording"),
            new("Recording.cs", "RecordInput", "Stopwatch.GetTimestamp", "long before = Stopwatch.GetTimestamp();", 1, "recording cost sample"),
            new("Recording.cs", "RecordInput", "Stopwatch.GetTimestamp", "rec.AddCost(Stopwatch.GetTimestamp() - before);", 1, "recording cost sample"),
            new("Recording.cs", "RecordUnsent", "Stopwatch.GetTimestamp", "long before = rec.Timed ? Stopwatch.GetTimestamp() : 0;", 1, "recording cost sample"),
            new("Recording.cs", "RecordUnsent", "Stopwatch.GetTimestamp", "if (before != 0) rec.AddCost(Stopwatch.GetTimestamp() - before);", 1, "recording cost sample"),
            new("Recording.cs", "RecordOut", "Stopwatch.GetTimestamp", "long before = rec.Timed ? Stopwatch.GetTimestamp() : 0;", 5, "recording cost sample"),
            new("Recording.cs", "RecordOut", "Stopwatch.GetTimestamp", "if (before != 0) rec.AddCost(Stopwatch.GetTimestamp() - before);", 5, "recording cost sample"),
            new("Recording.cs", "RecordPass", "Stopwatch.GetTimestamp", "long before = timed ? Stopwatch.GetTimestamp() : 0;", 1, "recording pass clock"),
            new("Recording.cs", "RecordPass", ".Ticks()", "long now = rec.Ticks();", 1, "recording pass clock"),
            new("Recording.cs", "RecordPass", "Stopwatch.GetTimestamp", "if (timed) rec.AddPassCost(Stopwatch.GetTimestamp() - before);", 1, "recording pass clock"),
            new("PollLoad.cs", "Begin", "QueryThreadCycleTime(", "QueryThreadCycleTime(GetCurrentThread(),", 1, "heartbeat figures"),
            new("PollLoad.cs", "Begin", "GC.CollectionCount(", "_gen0 = GC.CollectionCount(0);", 1, "heartbeat figures"),
            new("PollLoad.cs", "Begin", "GC.CollectionCount(", "_gen1 = GC.CollectionCount(1);", 1, "heartbeat figures"),
            new("PollLoad.cs", "Begin", "GC.CollectionCount(", "_gen2 = GC.CollectionCount(2);", 1, "heartbeat figures"),
            new("PollLoad.cs", "Begin", "GC.GetTotalPauseDuration(", "_gcPause = GC.GetTotalPauseDuration();", 1, "heartbeat figures"),
            new("PollLoad.cs", "BeginPass", "GC.GetAllocatedBytesForCurrentThread(", "_lastBytes = GC.GetAllocatedBytesForCurrentThread();", 1, "per-step cost"),
            new("PollLoad.cs", "Mark", "Stopwatch.GetTimestamp", "long now = Stopwatch.GetTimestamp();", 1, "per-step cost"),
            new("PollLoad.cs", "Mark", "GC.GetAllocatedBytesForCurrentThread(", "long bytes = GC.GetAllocatedBytesForCurrentThread();", 1, "per-step cost"),
            new("PollLoad.cs", "Report", "QueryThreadCycleTime(", "QueryThreadCycleTime(GetCurrentThread(),", 1, "heartbeat figures"),
            new("PollLoad.cs", "Report", "GC.CollectionCount(", "int gen2 = GC.CollectionCount(2) - _gen2;", 1, "heartbeat figures"),
            new("PollLoad.cs", "Report", "GC.CollectionCount(", "int gen1 = GC.CollectionCount(1) - _gen1 - gen2;", 1, "heartbeat figures"),
            new("PollLoad.cs", "Report", "GC.CollectionCount(", "int gen0 = GC.CollectionCount(0) - _gen0 - gen1", 1, "heartbeat figures"),
            new("PollLoad.cs", "Report", "GC.GetTotalPauseDuration(", "gc={gen0}/{gen1}/{gen2} pause={(GC.GetTotalPauseDuration() - _gcPause).TotalMilliseconds:F1}ms\");", 1, "heartbeat figures"),
            new("PollLoad.cs", "ReadCyclesPerSecond", "Registry.", "using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(", 1, "heartbeat figures"),
            new("PollPin.cs", "s_pollPin", "GetEnvironmentVariable(", "s_pollPin = ParsePollPin(Environment.GetEnvironmentVariable(\"PADFORGE_POLL_PIN\"));", 1, "pin bench switch"),
            new("PollPin.cs", "ReadCpuSets", "GetSystemCpuSetInformation(", "GetSystemCpuSetInformation(IntPtr.Zero, 0,", 1, "pin bench switch"),
            new("PollPin.cs", "ReadCpuSets", "GetSystemCpuSetInformation(", "if (!GetSystemCpuSetInformation(buffer, needed,", 1, "pin bench switch"),
            new("PollPin.cs", "BeginPollPin", "GetProcessAffinityMask(", "if (!GetProcessAffinityMask(new IntPtr(-1),", 1, "pin bench switch"),
            new("PollPin.cs", "GetSystemCpuSetInformation", "GetSystemCpuSetInformation(", "private static extern bool GetSystemCpuSetInformation(IntPtr information,", 1, "pin bench switch"),
            new("PollPin.cs", "GetProcessAffinityMask", "GetProcessAffinityMask(", "private static extern bool GetProcessAffinityMask(IntPtr process,", 1, "pin bench switch"),
            new("PollQos.cs", "s_pollQos", "GetEnvironmentVariable(", "s_pollQos = ParsePollQos(Environment.GetEnvironmentVariable(\"PADFORGE_POLL_QOS\"));", 1, "power throttling bench switch"),
            new("PollQos.cs", "s_pollQosSet", "GetEnvironmentVariable(", "!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(\"PADFORGE_POLL_QOS\"));", 1, "power throttling bench switch"),
            new("PollQos.cs", "PowerThrottlingMasks", "GetProcessInformation(", "return GetProcessInformation(new IntPtr(-1),", 1, "power throttling bench switch"),
            new("PollQos.cs", "GetProcessInformation", "GetProcessInformation(", "private static extern bool GetProcessInformation(IntPtr process,", 1, "power throttling bench switch"),
        };

        /// <summary>The reads <paramref name="found"/> holds that the table
        /// does not list, and the table's entries whose count is not what
        /// was found.</summary>
        internal static List<string> Compare(IEnumerable<Occurrence> found, IReadOnlyList<Listed> table)
        {
            var problems = new List<string>();
            var counts = new int[table.Count];
            foreach (var o in found)
            {
                int best = -1;
                for (int k = 0; k < table.Count; k++)
                {
                    var e = table[k];
                    if (e.File != o.File || e.Member != o.Member || e.Token != o.Token) continue;
                    if (!o.Text.Contains(e.Snippet, StringComparison.Ordinal)) continue;
                    if (best < 0 || e.Snippet.Length > table[best].Snippet.Length) best = k;
                }
                if (best < 0)
                    problems.Add($"not listed: {o.File}:{o.Line} {o.Member} reads {o.Token}: \"{o.Text}\"");
                else
                    counts[best]++;
            }
            for (int k = 0; k < table.Count; k++)
                if (counts[k] != table[k].Count)
                    problems.Add($"{table[k].File} {table[k].Member} {table[k].Token} \"{table[k].Snippet}\": "
                        + $"listed {table[k].Count}, found {counts[k]}");
            return problems;
        }

        private static List<Occurrence> ScanFiles()
        {
            string root = RepoRoot();
            var found = new List<Occurrence>();
            foreach (var (key, relative) in Files)
            {
                string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
                Assert.True(File.Exists(path), path);
                found.AddRange(Scan(key, File.ReadAllLines(path)));
            }
            return found;
        }

        [Fact]
        public void EveryClockReadRandomDrawAndSystemQueryInTheFilesIsListed()
        {
            var problems = Compare(ScanFiles(), Table);
            Assert.True(problems.Count == 0,
                "Classify each read for a pass whose input equals the last one's, then list it here:"
                + Environment.NewLine + string.Join(Environment.NewLine, problems));
        }

        /// <summary>The scan's own check: a second copy of a listed read
        /// breaks its member's count, and a read in a member the table does
        /// not name is reported as not listed. A read in a comment is not a
        /// read.</summary>
        [Fact]
        public void TheScanReportsAReadTheTableDoesNotList()
        {
            var lines = new[]
            {
                "namespace PadForge.Common.Input",
                "{",
                "    public partial class InputManager",
                "    {",
                "        private static void AdvanceAction(MacroItem macro)",
                "        {",
                "            macro.CurrentActionIndex++;",
                "            macro.ActionStartTime = DateTime.UtcNow;",
                "            macro.ActionStartTime = DateTime.UtcNow; // a second read",
                "        }",
                "",
                "        private (int a, int b) Fresh(List<(int X, int Y)> points)",
                "        {",
                "            // DateTime.UtcNow in a comment is not a read",
                "            return (Environment.TickCount, 0);",
                "        }",
                "    }",
                "}",
            };
            var found = Scan("Step4b.EvaluateMacros.cs", lines);
            Assert.Equal(3, found.Count);
            Assert.Equal("AdvanceAction", found[0].Member);
            Assert.Equal("Fresh", found[2].Member);
            var table = Table.Where(e => e.File == "Step4b.EvaluateMacros.cs" && e.Member == "AdvanceAction").ToArray();
            Assert.Single(table);
            var problems = Compare(found, table);
            Assert.Contains(problems, p => p.StartsWith("not listed: Step4b.EvaluateMacros.cs:15 Fresh", StringComparison.Ordinal));
            Assert.Contains(problems, p => p.Contains("listed 1, found 2", StringComparison.Ordinal));
        }
    }
}
