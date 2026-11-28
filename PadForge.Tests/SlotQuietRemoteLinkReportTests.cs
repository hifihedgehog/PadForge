using System;
using PadForge.Common.Input;
using PadForge.Engine.Data;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// Remote Link reports what it shares every 2 s, changed or not. A
    /// report of the same devices leaves a quiet slot reused, and a report
    /// of other devices decides it again, under the engine's own switch with
    /// the window in the tray.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class SlotQuietRemoteLinkReportTests
    {
        private static readonly Guid Pad = new("4a000000-0000-4000-8000-0000000000a4");
        private static readonly Guid Shared = new("4b000000-0000-4000-8000-0000000000b4");
        private static readonly Guid Other = new("4c000000-0000-4000-8000-0000000000c4");

        [Fact]
        public void TheSameShareReported_LeavesTheSlotReused_AndAnotherDecidesItAgain()
        {
            var skipped = SlotQuietScript.Compare(new[] { Pad }, () =>
            {
                var set = new MappingSet();
                set.Rows.Add(SlotQuietScript.Row("ButtonA", "Button 0"));
                return set;
            }, rig =>
            {
                rig.Im.ReadGateScanInline = true;
                rig.Im.ReportWindowShown(false);
                rig.Im.ReportProgramReaders(0);
                return pass =>
                {
                    // Each pass stands for the 2 s sync timer's report.
                    rig.Im.ReportRemoteLinkShared(pass < 10 ? new[] { Shared } : new[] { Shared, Other });
                    if (pass == 16) rig.Pads[0].Pad.UpdateButton(0, true);
                };
            }, 20, engine: true);
            // The first report is decided on and settles.
            Assert.DoesNotContain(0, skipped);
            Assert.DoesNotContain(1, skipped);
            for (int pass = 2; pass < 10; pass++) Assert.Contains(pass, skipped);
            // The share changed on pass 10: decided again, then reused.
            Assert.DoesNotContain(10, skipped);
            Assert.DoesNotContain(11, skipped);
            for (int pass = 12; pass < 16; pass++) Assert.Contains(pass, skipped);
            Assert.DoesNotContain(16, skipped);
        }
    }
}
