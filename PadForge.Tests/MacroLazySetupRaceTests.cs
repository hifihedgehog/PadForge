using System;
using System.Collections.Generic;
using System.Threading;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// A macro's lazy setups are read by the poll thread's macro pass and by
    /// the window thread: the trigger entries a legacy macro migrates from its
    /// single-device fields, and the expression variables' collection. A
    /// thread that reads while another is inside the setup gets the whole
    /// result, and the thread that loses the race takes the one published.
    /// </summary>
    public class MacroLazySetupRaceTests
    {
        /// <summary>Runs <paramref name="first"/> on a thread of its own and
        /// holds it inside the lazy setup while <paramref name="second"/>
        /// runs on this thread, then lets it finish.</summary>
        private static (T First, T Second) Race<T>(Func<T> first, Func<T> second)
        {
            var inside = new ManualResetEventSlim();
            var go = new ManualResetEventSlim();
            Thread held = null;
            T seenFirst = default;
            MacroItem.LazySetupForTest = () =>
            {
                if (Thread.CurrentThread != held) return;
                inside.Set();
                go.Wait(5000);
            };
            try
            {
                held = new Thread(() => seenFirst = first()) { IsBackground = true };
                held.Start();
                Assert.True(inside.Wait(5000), "the first thread never reached the setup");
                T seenSecond = second();
                go.Set();
                Assert.True(held.Join(5000));
                return (seenFirst, seenSecond);
            }
            finally
            {
                MacroItem.LazySetupForTest = null;
                go.Set();
            }
        }

        [Fact]
        public void ALegacyMacrosTriggerEntries_ReadDuringTheirSetup_AreWhole()
        {
            var device = new Guid("b2000000-0000-4000-8000-0000000000b2");
            var macro = new MacroItem { TriggerDeviceGuid = device, TriggerRawButtons = new[] { 3, 4 } };
            // The count is taken while the first thread is inside its setup.
            int whileInside = -1;
            var (first, second) = Race(() => macro.GetTriggerInputEntries(), () =>
            {
                var taken = macro.GetTriggerInputEntries();
                whileInside = taken.Count;
                return taken;
            });
            Assert.Equal(2, whileInside);
            Assert.Same(second, first);
            Assert.Equal(2, macro.GetTriggerInputEntries().Count);
        }

        [Fact]
        public void TheExpressionVariables_TakenDuringTheirSetup_AreOneCollection()
        {
            var macro = new MacroItem();
            var variable = new MacroExpressionVariable();
            var (first, second) = Race(() => macro.TriggerExpressionVariables, () =>
            {
                var taken = macro.TriggerExpressionVariables;
                taken.Add(variable);
                return taken;
            });
            Assert.Same(second, first);
            Assert.Same(second, macro.TriggerExpressionVariables);
            Assert.Contains(variable, macro.TriggerExpressionVariables);
        }
    }
}
