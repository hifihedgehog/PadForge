using System;
using System.Reflection;
using System.Threading;
using PadForge.Common.Input;
using PadForge.Engine.Data;
using PadForge.Services;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The voice worker reconciled every 1.5 s with nothing to do. It now
    /// waits for a notice of something its reconcile reads (the phrase
    /// registry, Enabled, the Vosk store, the open microphones, a pad's
    /// Bluetooth microphone lane, any row's online state) or for its next
    /// due time, and with none, for no time at all.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class VoiceWorkerWaitTests
    {
        [Fact]
        public void TheWait_IsTheSoonestDueTime_OrNone()
        {
            Assert.Equal(Timeout.Infinite, VoiceMacroService.NextWaitMs(1000, Array.Empty<long>()));
            Assert.Equal(Timeout.Infinite, VoiceMacroService.NextWaitMs(1000, new long[] { 0 }));
            Assert.Equal(4000, VoiceMacroService.NextWaitMs(1000, new long[] { 9000, 5000, 0 }));
            // A due time already passed makes the next turn at once.
            Assert.Equal(1, VoiceMacroService.NextWaitMs(1000, new long[] { 500 }));
        }

        private static readonly MethodInfo Loop = typeof(VoiceMacroService).GetMethod("WorkerLoop", BindingFlags.NonPublic | BindingFlags.Instance);

        /// <summary>A worker with nothing to listen to sleeps with no
        /// timeout, and each notice its reconcile reads makes a turn.</summary>
        [Fact]
        public void AnIdleWorker_SleepsUntilANotice()
        {
            bool enabled = VoiceMacroService.Enabled;
            VoiceMacroService.Enabled = false;
            var service = (VoiceMacroService)Activator.CreateInstance(typeof(VoiceMacroService), nonPublic: true);
            var thread = new Thread(() => Loop.Invoke(service, null)) { IsBackground = true };
            thread.Start();
            try
            {
                Assert.True(SpinWait.SpinUntil(() => service.TurnCount > 0 && service.WaitMs == Timeout.Infinite, 10000), "the worker went to sleep");

                void WokenBy(Action notice, string what)
                {
                    int before = service.TurnCount;
                    notice();
                    Assert.True(SpinWait.SpinUntil(() => service.TurnCount > before, 5000), what);
                }
                WokenBy(() => { var ud = new UserDevice(); ud.IsOnline = true; }, "a row's online state");
                WokenBy(() => typeof(VoskModelStore).GetMethod("RaiseChanged", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null), "the Vosk store");
                WokenBy(() => typeof(AudioPassthroughService).GetMethod("NoteBtMicLaneChanged", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null), "the mic lane");
                WokenBy(() => typeof(MicrophoneInputDevice).GetMethod("RaiseOpenChanged", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, null), "the open microphones");
                WokenBy(() => typeof(VoiceMacroService).GetMethod("OnRegistryChanged", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(service, new object[] { null, EventArgs.Empty }), "the phrase registry");
            }
            finally
            {
                service.Dispose();
                VoiceMacroService.Enabled = enabled;
            }
            Assert.True(thread.Join(5000), "Dispose ended the worker");
        }

        /// <summary>One notice for one change: a row's online state reaches
        /// every listener, the UI wake and the voice worker alike, once for
        /// going online and once for going offline, and a listener that
        /// throws keeps neither the writer nor the next listener from it.</summary>
        [Fact]
        public void ARowsOnlineChange_ReachesEveryListener_Once()
        {
            int thread = Environment.CurrentManagedThreadId;
            int ui = 0, voice = 0;
            Action uiWake = () => { if (Environment.CurrentManagedThreadId == thread) ui++; };
            Action thrower = () => { if (Environment.CurrentManagedThreadId == thread) throw new InvalidOperationException(); };
            Action voiceWake = () => { if (Environment.CurrentManagedThreadId == thread) voice++; };
            UserDevice.OnlineNotice += uiWake;
            UserDevice.OnlineNotice += thrower;
            UserDevice.OnlineNotice += voiceWake;
            try
            {
                var ud = new UserDevice();
                ud.IsOnline = true;
                ud.IsOnline = true;
                ud.IsOnline = false;
                Assert.Equal(2, ui);
                Assert.Equal(2, voice);
            }
            finally
            {
                UserDevice.OnlineNotice -= uiWake;
                UserDevice.OnlineNotice -= thrower;
                UserDevice.OnlineNotice -= voiceWake;
            }
            Assert.Null(typeof(UserDevice).GetField("OnlineChanged"));
        }

        /// <summary>Enabled wakes the running worker, and every source the
        /// reconcile reads is wired to the wake.</summary>
        [Fact]
        public void EnabledAndEverySource_WakeTheWorker()
        {
            var d = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !System.IO.File.Exists(System.IO.Path.Combine(d.FullName, "PadForge.sln"))) d = d.Parent;
            Assert.NotNull(d);
            string source = System.IO.File.ReadAllText(System.IO.Path.Combine(d.FullName, "PadForge.App", "Services", "VoiceMacroService.cs"));
            Assert.Contains("Active?.Wake();", source);
            Assert.Contains("VoskModelStore.Changed += _wakeAction;", source);
            Assert.Contains("MicrophoneInputDevice.OpenChanged += _wakeAction;", source);
            Assert.Contains("AudioPassthroughService.BtMicLaneChanged += _wakeAction;", source);
            Assert.Contains("PadForge.Engine.Data.UserDevice.OnlineNotice += _wakeAction;", source);
            Assert.DoesNotContain("Thread.Sleep(1500);\n            }", source.Replace("\r\n", "\n"));
        }
    }
}
