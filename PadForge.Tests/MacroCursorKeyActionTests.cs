using System.Linq;
using System.Xml.Linq;
using PadForge.Engine;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// #9 macro actions MoveMouseToScreenPosition (MouseX / MouseY) and
    /// RepeatKeyWhileHeld (KeyCode + IntervalMs), exercised through the full
    /// ActionData DTO round-trip that both the settings XML and the macro
    /// clipboard share (SettingsService.BuildMacroDataForMacro / LoadMacroFromData).
    /// Also pins the append-only enum contract the clipboard depends on.
    /// </summary>
    public class MacroCursorKeyActionTests
    {
        private static MacroItem OneAction(MacroAction a)
        {
            var m = new MacroItem { Name = "M", IsEnabled = true };
            m.Actions.Add(a);
            return m;
        }

        private static MacroAction RoundTrip(MacroAction a)
        {
            var data = SettingsService.BuildMacroDataForMacro(OneAction(a), 0);
            var clone = SettingsService.LoadMacroFromData(data, VirtualControllerType.Xbox, null);
            return Assert.Single(clone.Actions);
        }

        [Fact]
        public void MoveMouseToScreenPosition_RoundTripsCoords()
        {
            var clone = RoundTrip(new MacroAction
            {
                Type = MacroActionType.MoveMouseToScreenPosition,
                MouseX = 300,
                MouseY = 200,
            });
            Assert.Equal(MacroActionType.MoveMouseToScreenPosition, clone.Type);
            Assert.Equal(300, clone.MouseX);
            Assert.Equal(200, clone.MouseY);
        }

        [Fact]
        public void RepeatKeyWhileHeld_RoundTripsKeyAndInterval()
        {
            var clone = RoundTrip(new MacroAction
            {
                Type = MacroActionType.RepeatKeyWhileHeld,
                KeyCode = 0x41, // VK_A
                IntervalMs = 250,
            });
            Assert.Equal(MacroActionType.RepeatKeyWhileHeld, clone.Type);
            Assert.Equal(0x41, clone.KeyCode);
            Assert.Equal(250, clone.IntervalMs);
        }

        [Fact]
        public void IntervalMs_ClampedToRange()
        {
            Assert.Equal(1000, new MacroAction { IntervalMs = 5000 }.IntervalMs);
            Assert.Equal(10, new MacroAction { IntervalMs = 1 }.IntervalMs);
            Assert.Equal(100, new MacroAction().IntervalMs); // default
        }

        [Fact]
        public void ParsedKeyCodes_MemoizedUntilInputsChange()
        {
            var a = new MacroAction { KeyString = "{Control}{Alt}" };
            var first = a.ParsedKeyCodes;
            Assert.Equal(2, first.Length);
            Assert.Same(first, a.ParsedKeyCodes);

            a.KeyString = "{Delete}";
            var second = a.ParsedKeyCodes;
            Assert.NotSame(first, second);
            Assert.Single(second);
            Assert.Same(second, a.ParsedKeyCodes);

            var legacy = new MacroAction { KeyCode = 0x41 };
            var firstLegacy = legacy.ParsedKeyCodes;
            Assert.Equal(new[] { 0x41 }, firstLegacy);
            Assert.Same(firstLegacy, legacy.ParsedKeyCodes);

            legacy.KeyCode = 0x42;
            Assert.Equal(new[] { 0x42 }, legacy.ParsedKeyCodes);
        }

        [Fact]
        public void NewActionTypes_OrdinalsAreStable()
        {
            // The macro clipboard serializes MacroActionType numerically, so
            // these ordinals must never move. They are no longer the tail
            // (wave 1b appended four more members after them), so pin the
            // fixed values directly, the GuideLedBrightness pattern. A
            // mid-enum insertion still trips this.
            Assert.Equal(33, (int)MacroActionType.MoveMouseToScreenPosition);
            Assert.Equal(34, (int)MacroActionType.RepeatKeyWhileHeld);
        }

        [Fact]
        public void DisplayText_SummarizesNewActions()
        {
            var mv = new MacroAction
            {
                Type = MacroActionType.MoveMouseToScreenPosition,
                MouseX = 100,
                MouseY = 200,
            };
            Assert.Contains("100", mv.DisplayText);
            Assert.Contains("200", mv.DisplayText);

            var rk = new MacroAction
            {
                Type = MacroActionType.RepeatKeyWhileHeld,
                KeyCode = 0x41,
                IntervalMs = 100,
            };
            Assert.Contains("100", rk.DisplayText);
        }

        /// <summary>The action list names a key as the key picker does. It
        /// wrote the stored combination, so a Space key read "Keys {Space}
        /// for 50 ms" (seen in the 6.1.0 screenshots), and a key with no
        /// stored combination read the enum's name.</summary>
        [Fact]
        public void DisplayText_NamesKeysAsThePickerDoes()
        {
            var s = PadForge.Resources.Strings.Strings.Instance;
            var space = new MacroAction { Type = MacroActionType.KeyPress, KeyString = "{Space}", DurationMs = 50 };
            Assert.Equal(string.Format(s.MacroAction_KeyPress_Format, s.Key_Space, 50), space.DisplayText);

            var combo = new MacroAction { Type = MacroActionType.KeyPress, KeyString = "{Control}{Alt}{Delete}", DurationMs = 50 };
            Assert.Equal(string.Format(s.MacroAction_KeyPress_Format, s.Key_Control + "+" + s.Key_Alt + "+" + s.Key_Delete, 50), combo.DisplayText);
            Assert.DoesNotContain("{", combo.DisplayText);

            var legacy = new MacroAction { Type = MacroActionType.KeyPress, KeyCode = 0x20, DurationMs = 50 };
            Assert.Equal(string.Format(s.MacroAction_KeyPress_Format, s.Key_Space, 50), legacy.DisplayText);

            // A token that names no key keeps its words, and a string with no
            // token stands as written.
            Assert.Equal("Bogus+A", MacroAction.KeyStringDisplay("{Bogus}{A}"));
            Assert.Equal("plain", MacroAction.KeyStringDisplay("plain"));
        }

        /// <summary>The note that PadForge writes the cursor's position every
        /// frame stands under the two steps that do, the pin and the clamp. A
        /// nudge and a move to a position write it once per fire.</summary>
        [Fact]
        public void TheEveryFrameNoteStandsUnderThePinAndTheClampAlone()
        {
            XName key = XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml");
            var noted = XDocument.Parse(ExtrasPageTests.RepoText("PadForge.App", "Views", "PadPage.xaml")).Descendants()
                .Where(e => ((string)e.Attribute("Text"))?.Contains("Macro_CursorWrite_Caveat") == true)
                .Select(e => (string)e.Ancestors().First(a => a.Attribute(key) != null).Attribute(key));
            Assert.Equal(new[] { "StepFieldsMouseFixPosition", "StepFieldsMouseLimitRegion" }, noted);
        }
    }
}
