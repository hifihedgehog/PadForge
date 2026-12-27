using System;
using System.IO;
using System.Reflection;
using System.Threading;
using PadForge.Common.Input;
using PadForge.Engine;
using PadForge.Engine.Common.Mapping;
using PadForge.Services;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The Mouse Position sampler ticks at 200 Hz while something reads it
    /// and idled at a 250 ms tick when nothing did, four pool work items a
    /// second for no reader. A read, a pin and a clamp each wake it, so an
    /// idle sampler waits for one of them.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class CursorSamplerIdleTests
    {
        [Fact]
        public void AnIdleSampler_TicksNoMoreUntilARead()
        {
            var cursor = SourceCoercion.MouseCursorProvider;
            var point = SourceCoercion.MouseCursorPointProvider;
            CursorControlService service = null;
            try
            {
                service = new CursorControlService();
                Assert.True(SpinWait.SpinUntil(() => service.SamplerIdle, 30000), "the sampler idled");
                int ticks = service.TickCount;
                Thread.Sleep(600);
                Assert.Equal(ticks, service.TickCount);

                SourceCoercion.MouseCursorProvider();
                Assert.True(SpinWait.SpinUntil(() => service.TickCount > ticks, 30000), "a read woke the sampler");
            }
            finally
            {
                service?.Dispose();
                SourceCoercion.MouseCursorProvider = cursor;
                SourceCoercion.MouseCursorPointProvider = point;
            }
        }

        /// <summary>With Continue polling when window loses focus off, PadForge
        /// rests behind another program, and so does a macro's hold on the
        /// pointer: it is free there, and nothing ticks for it. In front again
        /// the next macro pass fixes or limits it as before. An engine that
        /// idles with every pad off does the same in its idle pass, also when
        /// the pads went off behind the other program.</summary>
        [Theory]
        [InlineData(MacroActionType.MouseFixPosition, "active")]
        [InlineData(MacroActionType.MouseLimitRegion, "active")]
        [InlineData(MacroActionType.MouseFixPosition, "idle")]
        [InlineData(MacroActionType.MouseLimitRegion, "idle")]
        [InlineData(MacroActionType.MouseFixPosition, "idle once it rests")]
        public void AHeldPointer_IsFreeBehindAnotherProgram(MacroActionType step, string engine)
        {
            var (cursor, point) = (SourceCoercion.MouseCursorProvider, SourceCoercion.MouseCursorPointProvider);
            var (devices, settings, on) = (SettingsManager.UserDevices, SettingsManager.UserSettings, SettingsManager.SlotEnabled[0]);
            SettingsManager.UserDevices = new DeviceCollection();
            SettingsManager.UserSettings = new SettingsCollection();
            SettingsManager.SlotEnabled[0] = true;
            CursorControlService service = null;
            try
            {
                service = new CursorControlService();
                var im = new InputManager();
                var macro = new MacroItem { PadIndex = 0, TriggerButtons = Gamepad.A, RepeatMode = MacroRepeatMode.Once, ConsumeTriggerButtons = false };
                macro.Actions.Add(new MacroAction { Type = step });
                im.MacroSnapshots[0] = new[] { macro };
                void Pass(bool held)
                {
                    im.CombinedOutputStates[0].Buttons = held ? Gamepad.A : (ushort)0;
                    typeof(InputManager).GetMethod("EvaluateMacros", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(im, null);
                }
                bool Suspended() => im.ApplyFocusSuspension(() => { }, () => { });
                Pass(held: true);
                Pass(held: false);
                Assert.True(service.PointerHeld);

                im.SuspendWhenBackground = true;
                im.HostIsForeground = false;
                if (engine != "idle") Assert.True(Suspended());
                if (engine != "active") im.EvaluateConnectionMacros();
                Assert.False(service.PointerHeld);
                Assert.True(SpinWait.SpinUntil(() => service.SamplerIdle, 30000), "nothing ticks for a pointer that is free");
                int ticks = service.TickCount;

                im.HostIsForeground = true;
                if (engine != "active") im.EvaluateConnectionMacros();
                else
                {
                    Assert.False(Suspended());
                    Assert.False(service.PointerHeld);
                    Pass(held: false);
                }
                Assert.True(service.PointerHeld);
                Assert.True(SpinWait.SpinUntil(() => service.TickCount > ticks + 1, 30000), "the ticks that hold the pointer go on");
            }
            finally
            {
                service?.Dispose();
                (SourceCoercion.MouseCursorProvider, SourceCoercion.MouseCursorPointProvider) = (cursor, point);
                (SettingsManager.UserDevices, SettingsManager.UserSettings, SettingsManager.SlotEnabled[0]) = (devices, settings, on);
            }
        }

        /// <summary>A pin or clamp pressed while the tick that goes idle runs
        /// finds the sampler still awake and wakes nothing. The tick reads the
        /// demand again after it stops the timer, so the press is kept.</summary>
        [Fact]
        public void TheTickThatGoesIdleReadsTheDemandAgainAfterTheStop()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "PadForge.sln"))) d = d.Parent;
            Assert.NotNull(d);
            string source = File.ReadAllText(Path.Combine(d.FullName, "PadForge.App", "Services", "CursorControlService.cs")).Replace("\r\n", "\n");
            int tick = source.IndexOf("private void Tick()", StringComparison.Ordinal);
            Assert.True(tick > 0, "Tick moved");
            int stop = source.IndexOf("_timer?.Change(Timeout.Infinite, Timeout.Infinite);", tick, StringComparison.Ordinal);
            Assert.True(stop > tick);
            int ret = source.IndexOf("return;", stop, StringComparison.Ordinal);
            string after = source.Substring(stop, ret - stop);
            Assert.Contains("System.Threading.Interlocked.MemoryBarrier();", after);
            Assert.Contains("if (SamplerWanted())\n                    {\n                        _samplerIdle = false;\n                        try { _timer?.Change(0, SampleIntervalMs); }", after);
        }
    }
}
