using System;
using System.IO;
using System.Text.RegularExpressions;
using PadForge.Common.Input;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The device pass hands work to the thread pool from ten places in
    /// Step 1. Under the PADFORGE_DIAG bench variable each handover is
    /// counted by its place and one line a 10 s window says how many each
    /// made. With the variable unset nothing is counted and nothing is
    /// written.
    /// </summary>
    public class SweepCountTests
    {
        private static string Source()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "PadForge.sln"))) d = d.Parent;
            Assert.NotNull(d);
            return File.ReadAllText(Path.Combine(d.FullName, "PadForge.App", "Common", "Input", "InputManager.Step1.UpdateDevices.cs"));
        }

        [Fact]
        public void WithTheVariableUnset_NothingIsCountedOrWritten()
        {
            bool was = InputManager.CountSweeps;
            InputManager.CountSweeps = false;
            try
            {
                using var im = new InputManager();
                im.CountSweep(InputManager.SweepSite.Midi);
                Assert.Null(im.WriteSweepCounts(0));
                Assert.Null(im.WriteSweepCounts(20_000));
                InputManager.CountSweeps = true;
                Assert.Null(im.WriteSweepCounts(30_000));
                Assert.Contains("Midi=0", im.WriteSweepCounts(40_000));
            }
            finally { InputManager.CountSweeps = was; }
        }

        [Fact]
        public void ALineEachTenSecondsCountsEachPlaceAndStartsAgain()
        {
            bool was = InputManager.CountSweeps;
            InputManager.CountSweeps = true;
            try
            {
                using var im = new InputManager();
                Assert.Null(im.WriteSweepCounts(1_000));
                im.CountSweep(InputManager.SweepSite.Midi);
                im.CountSweep(InputManager.SweepSite.Midi);
                im.CountSweep(InputManager.SweepSite.RawInput);
                Assert.Null(im.WriteSweepCounts(10_999));
                string line = im.WriteSweepCounts(11_000);
                Assert.StartsWith("SWEEPS in 10000 ms:", line);
                Assert.Contains(" RawInput=1 ", line);
                Assert.Contains(" Midi=2 ", line);
                Assert.Contains(" Headset=0 ", line);
                foreach (var site in Enum.GetNames<InputManager.SweepSite>())
                    Assert.Contains(" " + site + "=", line);
                Assert.Contains(" Midi=0 ", im.WriteSweepCounts(21_000));
            }
            finally { InputManager.CountSweeps = was; }
        }

        /// <summary>Every handover to the pool in the file is counted, so a
        /// new one cannot go uncounted.</summary>
        [Fact]
        public void EveryTaskRunInStepOneIsCounted()
        {
            string source = Source();
            int runs = Regex.Matches(source, @"Task\.Run\(").Count;
            int counted = Regex.Matches(source, @"CountSweep\(SweepSite\.\w+\);\s*\r?\n\s*(?:\{\s*\r?\n\s*)?(?:[\w\.]+\s*=\s*)?(?:System\.Threading\.Tasks\.)?Task\.Run\(").Count;
            Assert.Equal(10, runs);
            Assert.Equal(runs, counted);
        }
    }
}
