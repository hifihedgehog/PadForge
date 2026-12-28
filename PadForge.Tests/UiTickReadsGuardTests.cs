using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// With the window hidden the UI timer ticks once a second, so a duty
    /// whose input another thread writes runs within 33 ms only when that
    /// writer asks for a pass. This guard is built from the tick's own
    /// reads: every engine member and every shared runtime member that
    /// UiTimer_Tick, its sections and every InputService method they call
    /// read, through the engine's field or a local or parameter that holds
    /// it, every member call the tick makes on anything else, and, for each
    /// such call that is a wake or a live duty, every read of the method it
    /// calls and of the methods of that type it calls in turn. Each has
    /// a class. A wake read names the writers that ask for a pass, and each
    /// writer is checked. A live read names the UiDutyLive term that keeps
    /// 33 ms while it can change. The rest are the tick's own writes to the
    /// engine, display, the dashboard's 1 s lane (its rate for a window that
    /// cannot render before the timer parked), the 5 s and 30 s lanes the
    /// parked tick carries at their rate, or constants. A read or a call
    /// with no class fails, and so does a duty call whose method is not
    /// found. A method found has its access modifier, a name and parameters
    /// without a parenthesis inside them, on one line or on several.
    /// </summary>
    public class UiTickReadsGuardTests
    {
        private static string Text(params string[] parts) => ExtrasPageTests.RepoText(parts).Replace("\r", "");

        /// <summary>The tick and every section it calls in InputService's files.</summary>
        internal static readonly string[] Sections =
        {
            "UiTimer_Tick", "TickCrosshairs", "TickTouchController", "TickBlissBox", "TickKeyboardScreens", "UpdatePadMirrors", "UpdateHomeHeld",
            "UpdateGravityEstimates", "UpdateDeviceOverlays", "UpdateShiftLayerFlyout", "UpdateMenuOverlayWindow",
            "UpdateOnScreenKeyboard", "UpdatePageLanes", "UpdateBatteryIndicators", "ApplyGuideLeds",
            "UpdateMacroTriggerRecording", "UpdateExpressionVariableRecording", "UpdateMacroActionAxisRecording",
            "SyncViewModelToPadSettings", "SyncExtendedConfigToSlot", "SyncMacroSnapshots", "UpdateIdleState",
            "RefreshSwitchNfcArming", "TickProblemRecorder", "UpdateAudioMeters", "UpdateDashboard", "ShowDeviceMotion",
            "UpdateUiTimerRate",
        };

        /// <summary>Methods the tick calls that are not sections: pure
        /// reads of this process or display handed to a section's class.</summary>
        private static readonly string[] NotSections =
        {
            "BackgroundUiSuspended", "DisplayMirrorsSuspended", "FindProfileById", "IsPadForgeForeground",
            "NoteManualProfileSwitch", "NoteUiPassStart", "OnProfileSwitchRequired", "ShowProfileSwitchOverlay",
            "ShowVCsToggleOverlay", "ToggleScreenOverlays", "ToggleTouchpadOverlay",
        };

        private const string Wake = "wake", Live = "live", TickWrite = "tick write", Display = "display",
            Second = "1 s lane", Slow = "slow lane", Constant = "constant";

        /// <summary>Each read's class and, for a wake or a live read, what
        /// carries it: the writer sites (file, the text the wake follows) or
        /// the UiDutyLive term.</summary>
        private static readonly Dictionary<string, (string Class, string[] Carriers)> Reads = new()
        {
            ["engine.ToggleTouchpadOverlayRequested"] = (Wake, new[] { "InputManager.Step4b.EvaluateMacros.cs|ToggleTouchpadOverlayRequested = true;" }),
            ["engine.ToggleScreenOverlayMask"] = (Wake, new[] { "InputManager.KeyboardScreens.cs|Interlocked.Or(ref ToggleScreenOverlayMask" }),
            ["engine.ToggleCrosshairMask"] = (Wake, new[] { "InputManager.Crosshairs.cs|Interlocked.Or(ref ToggleCrosshairMask" }),
            ["engine.ToggleMagnifierRequested"] = (Wake, new[] { "InputManager.Crosshairs.cs|Interlocked.Exchange(ref ToggleMagnifierRequested, 1);" }),
            ["engine.MagnifierHeld"] = (Wake, new[] { "InputManager.Crosshairs.cs|Interlocked.Exchange(ref _magnifierHeldUntil" }),
            ["engine.ToggleTouchControllerRequested"] = (Wake, new[] { "InputManager.TouchController.cs|Interlocked.Exchange(ref ToggleTouchControllerRequested, 1);" }),
            ["engine.PendingTouchControllerPad"] = (Wake, new[] { "InputManager.TouchController.cs|Interlocked.Exchange(ref PendingTouchControllerPad, new TouchControllerPadRequest(" }),
            ["engine.TouchControllerHeld"] = (Wake, new[] { "InputManager.TouchController.cs|Interlocked.Exchange(ref _touchControllerHeldUntil" }),
            ["engine.PendingProfileSwitchId"] = (Wake, new[] { "InputManager.Step4b.EvaluateMacros.cs|PendingProfileSwitchIsManual = true;" }),
            ["engine.PendingProfileSwitchIsManual"] = (Wake, new[] { "InputManager.Step4b.EvaluateMacros.cs|PendingProfileSwitchIsManual = true;" }),
            ["engine.PendingToggleWindow"] = (Wake, new[] { "InputManager.Step4b.EvaluateMacros.cs|PendingToggleWindow = true;" }),
            ["engine.PendingToggleVCsDisabled"] = (Wake, new[] { "InputManager.Step4b.EvaluateMacros.cs|PendingToggleVCsDisabled = true;" }),
            ["engine.PendingProblemRecording"] = (Wake, new[] { "InputManager.Recording.cs|Interlocked.Or(ref PendingProblemRecording, PendingRecordingSave);", "InputManager.Recording.cs|Interlocked.Or(ref PendingProblemRecording, PendingRecordingToggle);" }),
            ["engine.ActiveMenuOverlay"] = (Wake, new[] { "InputManager.MenuRuntime.cs|StampMs = nowMs,\n            };" }),
            ["engine.OnScreenKeyboardView"] = (Wake, new[] { "InputManager.OnScreenKeyboard.cs|_oskPublishedMs = now;" }),
            ["engine.GetEngagedLayerMask"] = (Wake, new[] { "InputManager.Step3.MappingSetEval.cs|rt.Version++;" }),
            ["SettingsManager.UserDevices"] = (Wake, new[] { "UserDevice.OnlineNotice" }),
            // A measurement for the polling rate's pick starts on the window
            // thread and ends on the poll thread or at a stop.
            ["engine.RatePickHolds"] = (Wake, new[]
            {
                "InputManager.RatePick.cs|Interlocked.CompareExchange(ref _ratePick, run, null);",
                "InputManager.RatePick.cs|Interlocked.CompareExchange(ref _ratePick, null, run) == run)",
                "InputManager.RatePick.cs|Interlocked.Exchange(ref _ratePick, null)",
            }),
            ["engine.DevicesEnumeratedSince"] = (Live, new[] { "!_deviceOverlaysQuiet" }),

            ["engine.TakeOnScreenKeyboardMove"] = (Live, new[] { "_oskOwnerSlot >= 0" }),
            ["engine.CombinedOutputStates"] = (Live, new[] { "_recordingMacro != null" }),
            ["engine.CombinedRawHidStates"] = (Live, new[] { "_recordingMacro != null" }),
            ["engine.GetVirtualControllers"] = (Live, new[] { "_idleTeardownPending" }),
            ["engine.HmInactivityTimeoutSeconds"] = (Live, new[] { "_idleTeardownPending" }),
            ["SourceCoercion.LastNfcReadRequestTick"] = (Live, new[] { "_mcuPadOnline" }),
            ["SourceCoercion.LastJoyConIrReadRequestTick"] = (Live, new[] { "_mcuPadOnline" }),
            ["NfcTagRegistry.RegistrationCaptureActive"] = (Live, new[] { "_mcuPadOnline" }),
            ["NfcTagRegistry.SwitchNfcArmed"] = (TickWrite, null),
            ["NfcTagRegistry.JoyConIrHintOn"] = (TickWrite, null),
            ["SourceCoercion.VoicePhraseButtonBase"] = (Live, new[] { "_recordingVariable != null" }),
            ["SourceCoercion.GripPov"] = (Live, new[] { "_recordingMacro != null" }),
            ["SourceCoercion.ApplyMotionGrip"] = (Display, null),
            ["SourceCoercion.ApplySimulatedGyro"] = (Display, null),
            ["engine.PostOnScreenKeyboardCommand"] = (TickWrite, null),
            ["BlissBoxRuntime.Ports"] = (Live, new[] { "BlissBoxRuntime.Ports.Length > 0" }),
            ["MenuClock.NowMs"] = (Live, new[] { "MenuOverlayUp()" }),

            ["engine.SlotControllerTypes"] = (TickWrite, null),
            ["engine.SlotProfileIds"] = (TickWrite, null),
            ["engine.SlotCustomLayouts"] = (TickWrite, null),
            ["engine.SlotExtendedCustomize"] = (TickWrite, null),
            ["engine.SlotExtendedFfbEnabled"] = (TickWrite, null),
            ["engine.SlotExtendedProductId"] = (TickWrite, null),
            ["engine.SlotExtendedVendorId"] = (TickWrite, null),
            ["engine.SlotOemOverrideEnabled"] = (TickWrite, null),
            ["engine.SlotOemOverrideLabel"] = (TickWrite, null),
            ["engine.SlotRawHidSurface"] = (TickWrite, null),
            ["engine.SelectedDeviceGuids"] = (TickWrite, null),
            ["engine.MacroSnapshots"] = (TickWrite, null),
            // Looks through the macros that the same tick has just handed over.
            ["engine.AnyMacroCanTurnAControllerOn"] = (TickWrite, null),
            ["engine.CanTurnAControllerOn"] = (TickWrite, null),
            ["engine._deviceSlotConfigs"] = (TickWrite, null),
            ["engine._kbmConfigs"] = (TickWrite, null),
            ["engine._midiConfigs"] = (TickWrite, null),
            ["engine._perDeviceSlotConfigs"] = (TickWrite, null),
            ["engine.SuspendWhenBackground"] = (TickWrite, null),
            ["engine.HostIsForeground"] = (TickWrite, null),
            ["engine.SetOnScreenKeyboardLayout"] = (TickWrite, null),
            ["engine.SetOnScreenKeyboardRepeat"] = (TickWrite, null),

            ["engine.CombinedKbmRawStates"] = (Display, null),
            ["engine.CombinedMidiRawStates"] = (Display, null),
            ["engine.CombinedTouchpadStates"] = (Display, null),
            ["engine.CombinedVrRawStates"] = (Display, null),
            ["engine.KbmKeyboardLedsOf"] = (Display, null),
            ["engine.PersonaHapticLevel"] = (Display, null),
            ["engine.SelectedDeviceVibrationStates"] = (Display, null),
            ["engine.VibrationStates"] = (Display, null),

            ["engine.CurrentFrequency"] = (Second, null),
            ["engine.IsIdle"] = (Second, null),

            ["engine.IsRunning"] = (Constant, null),
            ["engine.MaxPads"] = (Constant, null),
            ["engine.TriggerAxes"] = (Constant, null),
            ["engine.PendingRecordingSave"] = (Constant, null),
            ["engine.PendingRecordingToggle"] = (Constant, null),
            // The lock that holds the engine's pass off while a tick writes a
            // macro: the same object for as long as PadForge runs.
            ["engine.EnterMenuPublication"] = (Constant, null),
            ["engine.MenuPublicationScope"] = (Constant, null),
            ["engine.MenuPublicationSync"] = (Constant, null),

            // Read in the methods the sections call.
            ["SettingsManager.FindDeviceByInstanceGuid"] = (Live, new[] { "_recordingMacro != null" }),
            ["engine.ReadAxisAsVolume"] = (Live, new[] { "_recordingMacro != null" }),
            ["engine.ReadAxisAsVolumeRaw"] = (Live, new[] { "_recordingMacro != null" }),
            ["engine.HatValue"] = (Live, new[] { "_recordingMacro != null" }),
            // Where the axis that a macro step records rested.
            ["engine.EndAxisRestsAt"] = (Live, new[] { "_recordingAxisSourceAction != null" }),
            ["SourceCoercion.LastRingConReadRequestTick"] = (Live, new[] { "_mcuPadOnline" }),
            ["engine.AudioBassDetector"] = (TickWrite, null),
            // The pad settings push (SaveViewModelToPadSetting) tells the read
            // gate it wrote the fields. The gate's count is the poll thread's to
            // read, and nothing in the tick reads it back.
            ["engine.NamesWritten"] = (TickWrite, null),
            ["BlissBoxRuntime.Enabled"] = (Display, null),
            ["BlissBoxRuntime.Find"] = (Display, null),
            ["engine.AnalogKeyboards"] = (Display, null),
            ["engine.CombinedMotionRows"] = (Display, null),
            ["engine.CombinedPressureStates"] = (Display, null),
            ["engine.MotionSnapshots"] = (Display, null),
            ["engine.EvaluatePerDeviceTriggerPreview"] = (Display, null),
            ["engine.EvaluatePerDeviceStickPreview"] = (Display, null),
            ["engine.DsuServer"] = (Second, null),
            ["engine.RegisterExternalDevice"] = (Second, null),
            ["engine.UnregisterExternalDevice"] = (Second, null),
            ["engine.FalconRows"] = (Second, null),
            ["engine.GameTelemetry"] = (Second, null),
            ["engine.HeadTracker"] = (Second, null),
            ["engine.LogitechGKeys"] = (Second, null),
            ["engine.TwitchChat"] = (Second, null),
            ["engine.IsVirtualControllerConnected"] = (Second, null),
            ["engine.IsVirtualControllerCreateFailed"] = (Second, null),
            ["engine.IsVirtualControllerInitializing"] = (Second, null),
            // The battery lane's identifying buzz (NotifyBatteryEdge).
            ["BlissBoxRuntime.SetRumble"] = (Slow, null),
            ["engine.OutputsQuiesced"] = (Slow, null),
            ["engine.AxisRestsAtZero"] = (Constant, null),
            ["SourceCoercion.StripLegacyPrefix"] = (Constant, null),
            ["SourceCoercion.ResolveGamepadAlias"] = (Constant, null),
            ["SourceCoercion.ComputeTiltCompensatedHeading"] = (Constant, null),
            ["SourceCoercion.ComputeCompassCorrection"] = (Constant, null),
            ["SourceCoercion.WrapToPi"] = (Constant, null),
            ["SourceCoercion.PovMatches"] = (Constant, null),
            ["SourceCoercion.AnalogKeyDescriptor"] = (Constant, null),
            ["SourceCoercion.VoicePhraseDescriptorForButton"] = (Constant, null),
            // The Pad page preview's mouse-cursor stick (BuildPerDevicePreview).
            ["SourceCoercion.MouseCursorProvider"] = (Display, null),
            ["engine.IsSourceSuppressedPostpone"] = (Display, null),
            ["SourceCoercion.IsMouseCursorDescriptor"] = (Constant, null),
            ["engine.KindReadsDescriptor"] = (Constant, null),
            // Read in the methods of other types the tick's duty calls reach.
            ["engine.IsWebMenuShown"] = (Live, new[] { "WebControllerServed" }),
            ["engine.TestRumbleTargetGuid"] = (Slow, null),
        };

        /// <summary>The member calls the tick makes on anything but the engine
        /// and the shared runtime, whose reads are classed above. Each has a
        /// class, and a wake or a live call what carries it: the text a file
        /// of Services holds (file|text) or the UiDutyLive term.</summary>
        private static readonly Dictionary<string, (string Class, string[] Carriers)> TickMemberCalls = new()
        {
            // Auto profile switching follows the window in front, whose
            // changes the WinEvent hooks bring.
            ["_foregroundMonitor.CheckForegroundWindow"] = (Wake, new[]
            {
                "InputService.UiPark.cs|_foregroundHook = hookOne(EventSystemForeground);",
                "InputService.UiPark.cs|_restoreHook = hookOne(EventSystemMinimizeEnd);",
            }),
            ["_webMenus.Tick"] = (Live, new[] { "WebControllerServed" }),
            ["_touchpadOverlay.GetMultiFingerState"] = (Live, new[] { "_touchpadOverlay?.IsVisible == true" }),
            ["_touchpadOverlayDevice.UpdateStateMulti"] = (Live, new[] { "_touchpadOverlay?.IsVisible == true" }),
            ["ToggleMainWindow.Invoke"] = (TickWrite, null),
            ["ToggleVCsDisabled.Invoke"] = (TickWrite, null),
            ["_settingsService.MarkDirty"] = (TickWrite, null),
            ["ForegroundMonitorService.ReadInFront"] = (Second, null),
            ["UiThreadMeter.Mark"] = (Constant, null),
            ["UiThreadMeter.Lap"] = (Constant, null),
            ["Interlocked.Exchange"] = (Constant, null),
            ["Volatile.Read"] = (Constant, null),
            ["string.IsNullOrEmpty"] = (Constant, null),
            ["System.IO.Path.GetFileName"] = (Constant, null),
        };

        private static readonly string[] SharedOwners = { "SettingsManager", "SourceCoercion", "NfcTagRegistry", "BlissBoxRuntime", "MenuClock" };
        private static readonly Regex SharedRead = new(@"\b(" + string.Join("|", SharedOwners) + @")\s*\.\s*([A-Za-z_]\w*)");
        private static readonly Regex MemberCall = new(@"(?<![\w\.])([A-Za-z_]\w*(?:\??\.[A-Za-z_]\w*)*)\??\.([A-Z]\w*)\(");
        private static readonly Regex Call = new(@"(?<![\.\w])([A-Z]\w*)\(");

        /// <summary>The names a method's text reads the engine by: its field,
        /// the usual local, and any local or parameter that holds it.</summary>
        private static HashSet<string> EngineNames(string text)
        {
            var names = new HashSet<string>(StringComparer.Ordinal) { "_inputManager", "im" };
            foreach (Match m in Regex.Matches(text, @"\b(?:var|InputManager)\s+(\w+)\s*=\s*_inputManager\s*;"))
                names.Add(m.Groups[1].Value);
            foreach (Match m in Regex.Matches(text, @"\bInputManager\s+(\w+)\s*[,)=]"))
                names.Add(m.Groups[1].Value);
            return names;
        }

        private static Regex EngineReadIn(string text)
            => new(@"(?:\b(?:" + string.Join("|", EngineNames(text).Select(Regex.Escape)) + @")\??)\s*\.\s*([A-Za-z_]\w*)|\bInputManager\s*\.\s*([A-Za-z_]\w*)");

        /// <summary>The members of SettingsManager the tick reads that are
        /// the user's settings, which change on the window thread through a
        /// setting, a profile or the Automation pipe, each of which asks for a
        /// pass (OnSettingsPropertyChanged, OnPadVmChangedForPass, ApplyProfile,
        /// and each writer of a slot's created and enabled state or of an
        /// assignment in DeviceService, checked by
        /// <see cref="Every_writer_of_a_slot_s_state_or_an_assignment_asks_for_a_pass"/>).</summary>
        private static readonly string[] SettingsOnTheWindowThread =
        {
            "SlotCreated", "SlotEnabled", "UserSettings", "FindSettingByInstanceGuidAndSlot", "GetSettingsForSlot",
            "SlotMappingSets", "EnableAutoProfileSwitching", "ActiveProfileId", "SlotOrders", "GetAssignedSlots",
            "GlobalMacros",
            // Auto switching's profile list and the pin a script sets, which
            // ApplyProfile and ApplyDefaultProfile ask a pass for.
            "Profiles", "ExternalProfilePinActive",
        };

        /// <summary>Every method of the source by name, its header and body,
        /// the overloads of a name joined, one-line expression bodies too.</summary>
        internal static Dictionary<string, string> Methods(string source)
        {
            var methods = new Dictionary<string, string>(StringComparer.Ordinal);
            void Add(string name, string text) => methods[name] = methods.TryGetValue(name, out var had) ? had + "\n" + text : text;
            foreach (Match head in Regex.Matches(source, @"\n([ \t]+)(?:private|internal|public|protected)[^\n;=]*?\b(\w+)\(([^)]*)\)[ \t]*\n\1\{\n"))
            {
                int start = head.Index + head.Length, depth = 1, end = start;
                while (depth > 0)
                {
                    char c = source[end++];
                    if (c == '{') depth++;
                    else if (c == '}') depth--;
                }
                Add(head.Groups[2].Value, head.Value + source.Substring(start, end - start));
            }
            foreach (Match line in Regex.Matches(source, @"\n([ \t]+)(?:private|internal|public|protected)[^\n;=]*?\b(\w+)\(([^)]*)\)\s*=>[^\n]*"))
                Add(line.Groups[2].Value, line.Value);
            return methods;
        }

        /// <summary>The type of each field the source declares, by name.</summary>
        internal static Dictionary<string, string> FieldTypes(string source)
        {
            var types = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match m in Regex.Matches(source, @"\n        (?:private|internal|public|protected)\s+(?:(?:readonly|static|volatile)\s+)*([\w\.]+)(?:<[^>\n]*>)?\??\s+(_\w+)\s*[;=]"))
                types.TryAdd(m.Groups[2].Value, m.Groups[1].Value.Split('.').Last());
            return types;
        }

        private static readonly Lazy<string[]> CodeFiles = new(() =>
            new[] { "PadForge.App", "PadForge.Engine" }
                .SelectMany(p => Directory.GetFiles(Path.Combine(RepoRoot(), p), "*.cs", SearchOption.AllDirectories))
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                    && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                .OrderBy(f => f, StringComparer.Ordinal)
                .Select(f => File.ReadAllText(f).Replace("\r", ""))
                .ToArray());

        /// <summary>The source of a type of the app or the engine, every
        /// file that declares it joined.</summary>
        internal static string TypeSource(string type)
        {
            var declares = new Regex(@"\b(?:class|struct|record)\s+" + Regex.Escape(type) + @"\b");
            return string.Join("\n", CodeFiles.Value.Where(text => declares.IsMatch(text)));
        }

        private static void AddReads(string text, string where, SortedDictionary<string, string> reads)
        {
            foreach (Match m in EngineReadIn(text).Matches(text))
                reads.TryAdd("engine." + (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value), where);
            foreach (Match m in SharedRead.Matches(text))
            {
                string owner = m.Groups[1].Value, member = m.Groups[2].Value;
                if (owner == "SettingsManager" && SettingsOnTheWindowThread.Contains(member)) continue;
                reads.TryAdd(owner + "." + member, where);
            }
        }

        /// <summary>What <see cref="Scan"/> finds.</summary>
        internal sealed record ScanResult(List<string> Calls, List<string> MemberCalls,
            SortedDictionary<string, string> Reads, List<string> Unread, List<string> Followed);

        /// <summary>What the guard reads of a source: the tick's calls with no
        /// class, the member calls it makes on anything but the engine and the
        /// shared runtime, and every read of the engine and the shared runtime
        /// that the tick, its sections and each method of the source they call
        /// make, with the first method that makes it. The methods the tick
        /// calls behind a classified read (NotSections) are not followed. For
        /// each wake or live member call of the tick, the called method of
        /// the receiver's type (a field's declared type, or a type named
        /// itself) is read, with the methods of that type it calls, and a
        /// duty call whose method is not found is Unread. Sections the source
        /// lacks are skipped, so a test can hand it a few methods, and
        /// <paramref name="typeSource"/> the other types' text.</summary>
        internal static ScanResult Scan(string source, Func<string, string> typeSource = null)
        {
            typeSource ??= TypeSource;
            var methods = Methods(source);
            Assert.True(methods.TryGetValue("UiTimer_Tick", out string tick), "no tick");
            var calls = Call.Matches(tick).Select(m => m.Groups[1].Value).Distinct()
                .Where(c => c != "UiTimer_Tick" && !Sections.Contains(c) && !NotSections.Contains(c)).ToList();
            var engineNames = EngineNames(tick);
            var memberCalls = new SortedSet<string>(StringComparer.Ordinal);
            foreach (Match m in MemberCall.Matches(tick))
            {
                string receiver = m.Groups[1].Value.Replace("?", "");
                string first = receiver.Split('.')[0];
                if (engineNames.Contains(first) || first == "InputManager" || SharedOwners.Contains(first)) continue;
                memberCalls.Add(receiver + "." + m.Groups[2].Value);
            }

            var seen = new HashSet<string>(Sections.Where(methods.ContainsKey), StringComparer.Ordinal);
            var queue = new Queue<string>(seen);
            var reads = new SortedDictionary<string, string>(StringComparer.Ordinal);
            while (queue.Count > 0)
            {
                string name = queue.Dequeue();
                string text = methods[name];
                foreach (Match m in Call.Matches(text))
                {
                    string callee = m.Groups[1].Value;
                    if (methods.ContainsKey(callee) && !NotSections.Contains(callee) && seen.Add(callee)) queue.Enqueue(callee);
                }
                AddReads(text, name, reads);
            }

            var fields = FieldTypes(source);
            var unread = new List<string>();
            var followed = new List<string>();
            foreach (var call in memberCalls)
            {
                if (!TickMemberCalls.TryGetValue(call, out var cls) || (cls.Class != Wake && cls.Class != Live)) continue;
                int dot = call.LastIndexOf('.');
                string receiver = call.Substring(0, dot), method = call.Substring(dot + 1);
                string type = fields.TryGetValue(receiver, out var declared) ? declared : receiver;
                var typeMethods = Methods(typeSource(type) ?? "");
                if (!typeMethods.ContainsKey(method))
                {
                    unread.Add(call + " (" + type + ")");
                    continue;
                }
                var reached = new HashSet<string>(StringComparer.Ordinal) { method };
                var pending = new Queue<string>(reached);
                while (pending.Count > 0)
                {
                    string name = pending.Dequeue();
                    string text = typeMethods[name];
                    foreach (Match m in Call.Matches(text))
                        if (typeMethods.ContainsKey(m.Groups[1].Value) && reached.Add(m.Groups[1].Value)) pending.Enqueue(m.Groups[1].Value);
                    AddReads(text, type + "." + name, reads);
                    followed.Add(type + "." + name);
                }
            }
            return new ScanResult(calls, memberCalls.ToList(), reads, unread, followed);
        }

        internal static string Sources()
        {
            var dir = Path.Combine(RepoRoot(), "PadForge.App", "Services");
            return string.Join("\n", Directory.GetFiles(dir, "InputService*.cs").OrderBy(f => f, StringComparer.Ordinal)
                .Select(f => File.ReadAllText(f).Replace("\r", "")));
        }

        private static string RepoRoot()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "PadForge.sln"))) d = d.Parent;
            return d!.FullName;
        }

        internal static string Body(string source, string name)
        {
            var m = Regex.Match(source, @"\n        (?:private|internal|public)[^\n]*\b" + name + @"\([^\n]*\)\n        \{\n");
            Assert.True(m.Success, "no section " + name);
            int i = m.Index + m.Length, depth = 1, j = i;
            while (depth > 0)
            {
                char c = source[j++];
                if (c == '{') depth++;
                else if (c == '}') depth--;
            }
            return source.Substring(i, j - i);
        }

        /// <summary>The engine's idle rule reads a slot's created and enabled
        /// state and the devices assigned to it, which DeviceService and
        /// SettingsService write on the window thread, so each method that
        /// writes the state or announces an assignment change asks for a
        /// pass.</summary>
        [Fact]
        public void Every_writer_of_a_slot_s_state_or_an_assignment_asks_for_a_pass()
        {
            var writer = new Regex(@"SettingsManager\.Slot(?:Created|Enabled)\[[^\]]+\]\s*=[^=]|Array\.Copy\([^,]+,\s*SettingsManager\.Slot(?:Created|Enabled)\b|DeviceAssignmentChanged\?\.Invoke");
            int writers = 0;
            foreach (var file in new[] { "DeviceService.cs", "SettingsService.cs" })
            {
                string source = Text("PadForge.App", "Services", file);
                var heads = Regex.Matches(source, @"\n        (?:private|internal|public|protected)[^\n;=]*\([^\n]*\)\n        \{\n");
                foreach (Match head in heads)
                {
                    string name = Regex.Match(head.Value, @"(\w+)\(").Groups[1].Value;
                    // The body from this head's own brace, so an overload
                    // is read as itself.
                    int start = head.Index + head.Length, depth = 1, end = start;
                    while (depth > 0)
                    {
                        char c = source[end++];
                        if (c == '{') depth++;
                        else if (c == '}') depth--;
                    }
                    string body = source.Substring(start, end - start);
                    if (!writer.IsMatch(body)) continue;
                    writers++;
                    Assert.True(body.Contains("UiWake.Request();", StringComparison.Ordinal), file + " " + name + " writes a slot's state and asks for no pass");
                }
            }
            Assert.True(writers >= 10, "writers found: " + writers);
        }

        /// <summary>The menu overlay's snapshot has one writer, the one its
        /// class names, so no menu comes on screen past the wake. Every other
        /// assignment takes the snapshot away.</summary>
        [Fact]
        public void The_menu_overlay_has_one_writer()
        {
            var dir = Path.Combine(RepoRoot(), "PadForge.App", "Common", "Input");
            var writes = Directory.GetFiles(dir, "InputManager*.cs").SelectMany(f =>
                Regex.Matches(File.ReadAllText(f), @"_activeMenuOverlay = (?!null;)[^\n]*")
                    .Select(m => Path.GetFileName(f) + ": " + m.Value.Trim()));
            Assert.Equal(new[] { "InputManager.MenuRuntime.cs: _activeMenuOverlay = new MenuOverlayState" }, writes);
        }

        [Fact]
        public void Every_read_of_the_tick_has_a_class_and_every_wake_its_writers()
        {
            string source = Sources();
            foreach (var section in Sections) Body(source, section);
            var scan = Scan(source);

            // The tick calls only its sections and the methods named above.
            Assert.True(scan.Calls.Count == 0, "tick calls with no class: " + string.Join(", ", scan.Calls));
            var unknownMembers = scan.MemberCalls.Where(c => !TickMemberCalls.ContainsKey(c)).ToList();
            Assert.True(unknownMembers.Count == 0, "tick member calls with no class: " + string.Join(", ", unknownMembers));
            var unclassified = scan.Reads.Where(r => !Reads.ContainsKey(r.Key)).Select(r => r.Key + " (" + r.Value + ")").ToList();
            Assert.True(unclassified.Count == 0, "tick reads with no class: " + string.Join(", ", unclassified));
            Assert.True(scan.Unread.Count == 0, "duty calls whose method was not found: " + string.Join(", ", scan.Unread));
            // Auto switching's own body is read (its pin and profile list are
            // settings on the window thread, above).
            Assert.Contains("ForegroundMonitorService.CheckForegroundWindow", scan.Followed);

            string park = Text("PadForge.App", "Services", "InputService.UiPark.cs");
            string live = Body(park, "UiDutyLive");
            foreach (var (read, (cls, carriers)) in Reads)
            {
                if (cls == Wake)
                {
                    foreach (var site in carriers)
                    {
                        if (site == "UserDevice.OnlineNotice")
                        {
                            // Every writer of a row's IsOnline goes through its
                            // setter, which raises the notice the service hears.
                            Assert.Contains("if (changed) RaiseOnlineNotice();", Text("PadForge.Engine", "Data", "UserDevice.cs"));
                            Assert.Contains("PadForge.Engine.Data.UserDevice.OnlineNotice += _uiWakeTarget;", park);
                            continue;
                        }
                        var parts = site.Split('|');
                        string file = Text("PadForge.App", "Common", "Input", parts[0]);
                        int at = 0, count = 0;
                        while ((at = file.IndexOf(parts[1], at, StringComparison.Ordinal)) >= 0)
                        {
                            at += parts[1].Length;
                            // The wake within the next three lines.
                            int end = at;
                            for (int line = 0; line < 3 && end >= 0; line++) end = file.IndexOf('\n', end + 1);
                            string after = file.Substring(at, (end < 0 ? file.Length : end) - at);
                            Assert.True(after.Contains("PadForge.Services.UiWake.Request();", StringComparison.Ordinal),
                                read + ": no wake after " + parts[1] + " in " + parts[0]);
                            count++;
                        }
                        Assert.True(count > 0, read + ": no writer " + parts[1] + " in " + parts[0]);
                    }
                }
                else if (cls == Live)
                {
                    foreach (var term in carriers)
                        Assert.True(live.Contains(term, StringComparison.Ordinal), read + ": UiDutyLive has no " + term);
                }
            }

            foreach (var (call, (cls, carriers)) in TickMemberCalls)
            {
                if (cls == Wake)
                {
                    foreach (var site in carriers)
                    {
                        var parts = site.Split('|');
                        Assert.True(Text("PadForge.App", "Services", parts[0]).Contains(parts[1], StringComparison.Ordinal),
                            call + ": no " + parts[1] + " in " + parts[0]);
                    }
                }
                else if (cls == Live)
                {
                    foreach (var term in carriers)
                        Assert.True(live.Contains(term, StringComparison.Ordinal), call + ": UiDutyLive has no " + term);
                }
            }
            // The WinEvent hooks' callback asks for the pass.
            int callback = park.IndexOf("_foregroundHookProc = (hook, evt, hwnd, idObject, idChild, thread, time) =>", StringComparison.Ordinal);
            Assert.Contains("RequestUiPass();", park[callback..park.IndexOf("};", callback, StringComparison.Ordinal)]);
        }

        /// <summary>A tick that calls a section, which calls a helper, for the
        /// three tests below. The scan must see what each adds.</summary>
        private static string Synthetic(string tick, string helper) =>
            "\n        private void UiTimer_Tick(object sender, EventArgs e)\n        {\n            UpdateIdleState();\n" + tick + "        }\n" +
            "\n        private void UpdateIdleState()\n        {\n            Helper();\n        }\n" +
            "\n        private void Helper()\n        {\n" + helper + "        }\n";

        [Fact]
        public void A_read_in_a_helper_a_section_calls_is_seen_and_needs_a_class()
        {
            var scan = Scan(Synthetic("", "            bool x = _inputManager.NewDuty;\n"));
            Assert.Equal("Helper", scan.Reads["engine.NewDuty"]);
            Assert.False(Reads.ContainsKey("engine.NewDuty"));
        }

        [Fact]
        public void A_member_call_duty_in_the_tick_is_seen_and_needs_a_class()
        {
            var scan = Scan(Synthetic("            _newService?.Tick();\n", ""));
            Assert.Contains("_newService.Tick", scan.MemberCalls);
            Assert.False(TickMemberCalls.ContainsKey("_newService.Tick"));
            // A call on the engine is a read, classed with the reads.
            scan = Scan(Synthetic("            _inputManager.NewDuty();\n", ""));
            Assert.DoesNotContain("_inputManager.NewDuty", scan.MemberCalls);
            Assert.Contains("engine.NewDuty", scan.Reads.Keys);
        }

        [Fact]
        public void A_method_whose_parameters_span_lines_is_read()
        {
            var scan = Scan(Synthetic("", "            Read(1,\n                2);\n")
                + "\n        private void Read(int a,\n            int b)\n        {\n            bool x = _inputManager.SpanDuty;\n        }\n");
            Assert.Equal("Read", scan.Reads["engine.SpanDuty"]);
        }

        [Fact]
        public void A_duty_call_into_another_type_reads_that_method_and_what_it_calls()
        {
            string service = Synthetic("            _webMenus.Tick(_inputManager);\n", "")
                + "\n        private readonly WebMenusService _webMenus = new();\n";
            string other = "\n    internal sealed class WebMenusService\n    {\n"
                + "        internal void Tick(InputManager engine)\n        {\n            Feed(engine);\n        }\n"
                + "\n        private void Feed(InputManager engine)\n        {\n            bool x = engine.FeedDuty;\n            bool y = SettingsManager.FeedSetting;\n        }\n    }\n";
            var scan = Scan(service, type => type == "WebMenusService" ? other : "");
            Assert.Equal("WebMenusService.Feed", scan.Reads["engine.FeedDuty"]);
            Assert.Equal("WebMenusService.Feed", scan.Reads["SettingsManager.FeedSetting"]);
            Assert.Equal(new[] { "WebMenusService.Tick", "WebMenusService.Feed" }, scan.Followed);
            Assert.Empty(scan.Unread);
            // A duty whose method is nowhere is reported, not passed.
            Assert.Contains("_webMenus.Tick (WebMenusService)", Scan(service, _ => "").Unread);
        }

        [Fact]
        public void A_read_through_a_local_or_a_parameter_that_holds_the_engine_is_seen()
        {
            var scan = Scan(Synthetic("", "            var m = _inputManager;\n            bool x = m.NewDuty;\n"));
            Assert.Contains("engine.NewDuty", scan.Reads.Keys);
            string withParameter = Synthetic("", "            Read(_inputManager);\n")
                + "\n        private static void Read(InputManager engine)\n        {\n            bool x = engine.OtherDuty;\n        }\n";
            Assert.Contains("engine.OtherDuty", Scan(withParameter).Reads.Keys);
        }
    }
}
