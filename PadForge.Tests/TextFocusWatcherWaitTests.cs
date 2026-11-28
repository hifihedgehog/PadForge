using System;
using System.Reflection;
using System.Threading;
using System.Windows.Automation;
using PadForge.Common.Input.OnScreenKeyboard;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The text focus watcher's thread sleeps until the ask changes: it reads
    /// the ask when the ask's signal is set, and on a timer only while a
    /// subscribe it owes has failed.
    /// </summary>
    public class TextFocusWatcherWaitTests
    {
        private static OskTextFocusWatcher Make(Func<bool> wanted, Action<AutomationFocusChangedEventHandler> add, WaitHandle changed)
        {
            var ctor = typeof(OskTextFocusWatcher).GetConstructor(BindingFlags.NonPublic | BindingFlags.Instance, null,
                new[]
                {
                    typeof(Func<bool>), typeof(Action<bool>), typeof(Func<(int[] Id, bool Editable)>),
                    typeof(Action<AutomationFocusChangedEventHandler>), typeof(Action<AutomationFocusChangedEventHandler>),
                    typeof(WaitHandle),
                }, null);
            Assert.NotNull(ctor);
            return (OskTextFocusWatcher)ctor.Invoke(new object[]
            {
                wanted, (Action<bool>)(_ => { }), (Func<(int[] Id, bool Editable)>)(() => (null, false)),
                add, (Action<AutomationFocusChangedEventHandler>)(_ => { }), changed,
            });
        }

        [Fact]
        public void TheWatcherReadsTheAsk_WhenItsSignalIsSet()
        {
            int wanted = 0, adds = 0, reads = 0;
            using var changed = new AutoResetEvent(false);
            using var w = Make(() => { Interlocked.Increment(ref reads); return Volatile.Read(ref wanted) == 1; },
                _ => Interlocked.Increment(ref adds), changed);
            // The first pass reads the ask at once.
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref reads) >= 1, 5000));
            Volatile.Write(ref wanted, 1);
            // No signal: the thread sleeps on.
            Thread.Sleep(1200);
            Assert.Equal(0, Volatile.Read(ref adds));
            changed.Set();
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref adds) == 1, 5000));
        }

        [Fact]
        public void ASubscribeThatFailed_IsTriedAgainWithNoSignal()
        {
            int adds = 0;
            using var changed = new AutoResetEvent(false);
            using var w = Make(() => true, _ =>
            {
                if (Interlocked.Increment(ref adds) == 1) throw new InvalidOperationException("UI Automation is not there yet");
            }, changed);
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref adds) >= 2, 5000), "the failed subscribe was not tried again");
            // Subscribed: no more tries.
            Thread.Sleep(1200);
            Assert.Equal(2, Volatile.Read(ref adds));
        }
    }
}
