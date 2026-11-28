using System.Linq;
using System.Reflection;
using PadForge.Engine.Common;

namespace PadForge.Tests
{
    /// <summary>
    /// The keyboard hook's global hotkeys lost their last caller when the
    /// Settings page's suspend hotkey went (e48a76b4a), and went with it:
    /// the registration list, the physical key table the hook wrote on every
    /// key event, the combo matcher and the combo parser. The engine's
    /// teardown still calls ClearGlobalHotkeys, which does nothing.
    /// </summary>
    public class GlobalHotkeyRemovalTests
    {
        private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic
            | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

        [Fact]
        public void TheHookKeepsNoGlobalHotkeyState()
        {
            var gone = new[]
            {
                "RegisterGlobalHotkey", "UnregisterGlobalHotkey", "CheckHotkeyTriggers", "ReleaseHotkeyArming",
                "IsComboFullyDown", "_physKeyDown", "_globalHotkeys", "_comboSatisfied", "_nextHotkeyId",
                "GlobalHotkeyRegistration",
            };
            var names = typeof(InputHookManager).GetMembers(All).Select(m => m.Name).ToHashSet();
            var left = gone.Where(names.Contains).ToArray();
            Assert.True(left.Length == 0, "still in InputHookManager: " + string.Join(", ", left));
            Assert.Null(typeof(InputHookManager).Assembly.GetType("PadForge.Engine.Common.GlobalHotkeyParser"));
        }

        [Fact]
        public void TheTeardownCallStillResolves()
        {
            var clear = typeof(InputHookManager).GetMethod("ClearGlobalHotkeys", BindingFlags.Public | BindingFlags.Instance);
            Assert.NotNull(clear);
            clear.Invoke(new InputHookManager(), null);
        }
    }
}
