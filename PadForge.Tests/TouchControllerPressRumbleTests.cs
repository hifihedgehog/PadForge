using System.Reflection;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Data;
using PadForge.Services.TouchController;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Press Rumble (#599): a press asks the engine for a short pulse on a
    /// slot, from the touch thread, and the poll thread fires it through the
    /// slot's rumble override, the one a Rumble macro fires, without cutting
    /// short a pulse or a hold already playing.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class TouchControllerPressRumbleTests
    {
        private static void Fire(InputManager engine)
            => typeof(InputManager).GetMethod("FireTouchControllerPulses", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(engine, null);

        [Fact]
        public void APressPulse_FiresOnTheAskedSlots_OnTheEnginesPass()
        {
            var engine = new InputManager();
            engine.RequestTouchControllerPulse(2);
            engine.RequestTouchControllerPulse(5);
            engine.RequestTouchControllerPulse(-1);
            engine.RequestTouchControllerPulse(InputManager.MaxPads);
            var before = System.DateTime.UtcNow;
            Fire(engine);
            var after = System.DateTime.UtcNow;
            foreach (int slot in new[] { 2, 5 })
            {
                var ovr = engine.MacroRumbleOverrides[slot];
                Assert.Equal(InputManager.TouchControllerPulsePercent, Field<byte>(ovr, "_strengthLeftPct"));
                Assert.Equal(InputManager.TouchControllerPulsePercent, Field<byte>(ovr, "_strengthRightPct"));
                var start = Field<System.DateTime>(ovr, "_startUtc");
                Assert.InRange(start, before, after);
                Assert.Equal(start.AddMilliseconds(InputManager.TouchControllerPulseHoldMs), Field<System.DateTime>(ovr, "_holdEndUtc"));
                Assert.Equal(start.AddMilliseconds(InputManager.TouchControllerPulseHoldMs + InputManager.TouchControllerPulseFadeMs),
                    Field<System.DateTime>(ovr, "_expiresAtUtc"));
            }
            for (int slot = 0; slot < InputManager.MaxPads; slot++)
                if (slot != 2 && slot != 5) Assert.Equal(System.DateTime.MinValue, Field<System.DateTime>(engine.MacroRumbleOverrides[slot], "_startUtc"));
        }

        private static T Field<T>(object o, string name)
            => (T)o.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(o);

        [Fact]
        public void APressPulse_LeavesAMacrosHoldPlaying()
        {
            var engine = new InputManager();
            engine.MacroRumbleOverrides[1].FireSticky(100, 100);
            engine.RequestTouchControllerPulse(1);
            Fire(engine);
            engine.MacroRumbleOverrides[1].ComputeMotors(out ushort left, out _);
            Assert.Equal(65535, left);
            Assert.True(engine.MacroRumbleOverrides[1].IsActive);
        }

        [Fact]
        public void AnIdleEngine_DropsThePulsesAskedFor()
        {
            var engine = new InputManager();
            engine.RequestTouchControllerPulse(3);
            typeof(InputManager).GetMethod("DropTouchControllerPulses", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(engine, null);
            Fire(engine);
            Assert.Equal(System.DateTime.MinValue, Field<System.DateTime>(engine.MacroRumbleOverrides[3], "_startUtc"));
        }

        [Fact]
        public void APressAfterTheEngineStopped_PlaysNothing()
        {
            var settings = SettingsManager.UserSettings;
            try
            {
                SettingsManager.UserSettings = new SettingsCollection();
                SettingsManager.UserSettings.Items.Add(new UserSetting
                    { InstanceGuid = TouchControllerDevice.TouchControllerInstanceGuid, MapTo = 4 });
                Assert.Equal(new[] { 4 }, TouchControllerPressFeedback.SlotsOf(TouchControllerDevice.TouchControllerInstanceGuid));
                var engine = new InputManager();
                Assert.False(engine.IsRunning);
                TouchControllerPressFeedback.Play(sound: false, rumble: true, engine);
                Assert.Equal(0, Field<int>(engine, "_touchControllerPulses"));
                TouchControllerPressFeedback.Play(sound: false, rumble: true, null);
            }
            finally
            {
                SettingsManager.UserSettings = settings;
            }
        }

        [Fact]
        public void NoRequest_FiresNothing()
        {
            var engine = new InputManager();
            Fire(engine);
            for (int slot = 0; slot < InputManager.MaxPads; slot++)
                Assert.Equal(System.DateTime.MinValue, Field<System.DateTime>(engine.MacroRumbleOverrides[slot], "_startUtc"));
        }
    }
}
