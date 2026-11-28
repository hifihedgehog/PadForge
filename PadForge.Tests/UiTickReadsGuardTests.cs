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
    /// UiTimer_Tick and its sections read. Each has a class. A wake read
    /// names the writers that ask for a pass, and each writer is checked. A
    /// live read names the UiDutyLive term that keeps 33 ms while it can
    /// change. The rest are the tick's own writes to the engine, display,
    /// the dashboard's 1 s lane (its rate for a window that cannot render
    /// before the timer parked), or constants. A read with no class fails.
    /// </summary>
    public class UiTickReadsGuardTests
    {
        private static string Text(params string[] parts) => ExtrasPageTests.RepoText(parts).Replace("\r", "");

        /// <summary>The tick and every section it calls in InputService's files.</summary>
        internal static readonly string[] Sections =
        {
            "UiTimer_Tick", "TickCrosshairs", "TickBlissBox", "TickKeyboardScreens", "UpdatePadMirrors", "UpdateHomeHeld",
            "UpdateGravityEstimates", "UpdateDeviceNotes", "UpdateShiftLayerFlyout", "UpdateMenuOverlayWindow",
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
            Second = "1 s lane", Constant = "constant";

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
            ["engine.PendingProfileSwitchId"] = (Wake, new[] { "InputManager.Step4b.EvaluateMacros.cs|PendingProfileSwitchIsManual = true;" }),
            ["engine.PendingProfileSwitchIsManual"] = (Wake, new[] { "InputManager.Step4b.EvaluateMacros.cs|PendingProfileSwitchIsManual = true;" }),
            ["engine.PendingToggleWindow"] = (Wake, new[] { "InputManager.Step4b.EvaluateMacros.cs|PendingToggleWindow = true;" }),
            ["engine.PendingToggleVCsDisabled"] = (Wake, new[] { "InputManager.Step4b.EvaluateMacros.cs|PendingToggleVCsDisabled = true;" }),
            ["engine.PendingProblemRecording"] = (Wake, new[] { "InputManager.Recording.cs|Interlocked.Or(ref PendingProblemRecording, PendingRecordingSave);", "InputManager.Recording.cs|Interlocked.Or(ref PendingProblemRecording, PendingRecordingToggle);" }),
            ["engine.ActiveMenuOverlay"] = (Wake, new[] { "InputManager.MenuRuntime.cs|StampMs = nowMs,\n                };" }),
            ["engine.OnScreenKeyboardView"] = (Wake, new[] { "InputManager.OnScreenKeyboard.cs|_oskPublishedMs = now;" }),
            ["engine.GetEngagedLayerMask"] = (Wake, new[] { "InputManager.Step3.MappingSetEval.cs|rt.Version++;" }),
            ["SettingsManager.UserDevices"] = (Wake, new[] { "UserDevice.OnlineChanged" }),
            // A measurement for the polling rate's pick starts on the window
            // thread and ends on the poll thread or at a stop.
            ["engine.RatePickHolds"] = (Wake, new[]
            {
                "InputManager.RatePick.cs|Interlocked.CompareExchange(ref _ratePick, run, null);",
                "InputManager.RatePick.cs|Interlocked.CompareExchange(ref _ratePick, null, run) == run)",
                "InputManager.RatePick.cs|Interlocked.Exchange(ref _ratePick, null)",
            }),
            ["engine.DevicesEnumeratedSince"] = (Live, new[] { "!_deviceNotesQuiet" }),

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
            ["engine.PendingRecordingSave"] = (Constant, null),
            ["engine.PendingRecordingToggle"] = (Constant, null),
        };

        private static readonly Regex EngineRead = new(@"(?:\b_inputManager\??|\bim\??)\.([A-Za-z_]\w*)|\bInputManager\.([A-Za-z_]\w*)");
        private static readonly Regex SharedRead = new(@"\b(SettingsManager|SourceCoercion|NfcTagRegistry|BlissBoxRuntime|MenuClock)\.([A-Za-z_]\w*)");

        /// <summary>The members of SettingsManager the tick reads that are
        /// the user's settings, which change on the window thread through a
        /// setting, a profile or the Automation pipe, each of which asks for a
        /// pass (OnSettingsPropertyChanged, OnPadVmChangedForPass, ApplyProfile).</summary>
        private static readonly string[] SettingsOnTheWindowThread =
        {
            "SlotCreated", "SlotEnabled", "UserSettings", "FindSettingByInstanceGuidAndSlot", "GetSettingsForSlot",
            "SlotMappingSets", "EnableAutoProfileSwitching", "ActiveProfileId", "SlotOrders",
        };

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

        [Fact]
        public void Every_read_of_the_tick_has_a_class_and_every_wake_its_writers()
        {
            string source = Sources();
            string tick = Body(source, "UiTimer_Tick");

            // The tick calls only its sections and the methods named above.
            var called = Regex.Matches(tick, @"(?<![\.\w])([A-Z]\w*)\(").Select(m => m.Groups[1].Value).Distinct();
            var unknownCalls = called.Where(c => !Sections.Contains(c) && !NotSections.Contains(c)).ToList();
            Assert.True(unknownCalls.Count == 0, "tick calls with no class: " + string.Join(", ", unknownCalls));

            var reads = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var section in Sections)
            {
                string body = Body(source, section);
                foreach (Match m in EngineRead.Matches(body))
                    reads.Add("engine." + (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value));
                foreach (Match m in SharedRead.Matches(body))
                {
                    string owner = m.Groups[1].Value, member = m.Groups[2].Value;
                    if (owner == "SettingsManager" && SettingsOnTheWindowThread.Contains(member)) continue;
                    reads.Add(owner + "." + member);
                }
            }
            var unclassified = reads.Where(r => !Reads.ContainsKey(r)).ToList();
            Assert.True(unclassified.Count == 0, "tick reads with no class: " + string.Join(", ", unclassified));

            string park = Text("PadForge.App", "Services", "InputService.UiPark.cs");
            string live = Body(park, "UiDutyLive");
            foreach (var (read, (cls, carriers)) in Reads)
            {
                if (cls == Wake)
                {
                    foreach (var site in carriers)
                    {
                        if (site == "UserDevice.OnlineChanged")
                        {
                            // Every writer of a row's IsOnline goes through its
                            // setter, which calls the hook the service sets.
                            Assert.Contains("if (changed) OnlineChanged?.Invoke();", Text("PadForge.Engine", "Data", "UserDevice.cs"));
                            Assert.Contains("PadForge.Engine.Data.UserDevice.OnlineChanged = _uiWakeTarget;", park);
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
        }
    }
}
