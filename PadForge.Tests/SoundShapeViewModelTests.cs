using System;
using System.IO;
using System.Linq;
using PadForge.Engine.Sound;
using PadForge.Resources.Strings;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The settings of a sound's shape as a page edits them
    /// (<see cref="SoundShapeViewModel"/>).
    /// </summary>
    public class SoundShapeViewModelTests
    {
        private const string Profile = "Preamp: -6.3 dB\nFilter 1: ON LSC Fc 105 Hz Gain 6.5 dB Q 0.70\nFilter 2: ON PK Fc 125 Hz Gain -2.7 dB Q 0.55\n";

        private static (SoundShapeViewModel Page, Func<int> Changes) Open(SoundShape shape = null)
        {
            var page = new SoundShapeViewModel();
            int changes = 0;
            page.Changed += () => changes++;
            if (shape != null) page.Shape = shape;
            return (page, () => changes);
        }

        private static string All(SoundShape s) => FormattableString.Invariant(
            $"{s.EqEnabled} {s.EqBands} {s.EqPreampDb} {s.CrossfeedLevel} {s.CrossfeedCutHz} {s.CrossfeedFeedDb} {s.LimiterEnabled} {s.LimiterCeiling}");

        [Fact]
        public void Shape_ComesBackAsItWasSet_AndIsNoChange()
        {
            var shape = new SoundShape
            {
                EqEnabled = true, EqBands = "LSC:105:6.5:0.7:1|PK:125:-2.7:0.55:0", EqPreampDb = -6.3,
                CrossfeedLevel = 9, CrossfeedCutHz = 650, CrossfeedFeedDb = 9.5, LimiterEnabled = false, LimiterCeiling = 70,
            };
            var (page, changes) = Open(shape);
            Assert.Equal(All(shape), All(page.Shape));
            Assert.NotSame(shape, page.Shape);
            Assert.True(page.CrossfeedIsCustom);

            page.Shape = new SoundShape();
            Assert.Equal(All(new SoundShape()), All(page.Shape));
            Assert.Equal(All(new SoundShape()), All(new SoundShapeViewModel().Shape));
            page.Shape = null;
            Assert.Equal(All(new SoundShape()), All(page.Shape));
            Assert.Equal(0, changes());
        }

        /// <summary>What a file says can be anything. The page shows what the
        /// sound does.</summary>
        [Fact]
        public void Shape_OutOfRange_IsBroughtIntoIt()
        {
            var (page, _) = Open(new SoundShape { EqPreampDb = -99, CrossfeedLevel = 12, CrossfeedCutHz = 5, CrossfeedFeedDb = 99, LimiterCeiling = 0 });
            Assert.Equal((-30, 9, 300, 15, 5), (page.EqPreampDb, page.CrossfeedLevel, page.CrossfeedCutHz, page.CrossfeedFeedDb, page.LimiterCeiling));
            page.Shape = new SoundShape { EqPreampDb = double.NaN, CrossfeedFeedDb = double.NaN };
            Assert.Equal((0, 4.5), (page.EqPreampDb, page.CrossfeedFeedDb));
        }

        [Fact]
        public void EachSettingOfTheUsers_IsOneChange()
        {
            var (page, changes) = Open();
            Action[] settings =
            [
                () => page.EqEnabled = true, () => page.EqPreampDb = -3, () => page.CrossfeedLevel = 9, () => page.CrossfeedCutHz = 800, () => page.CrossfeedFeedDb = 6,
                () => page.LimiterEnabled = false, () => page.LimiterCeiling = 50,
                () => page.AddEqBandCommand.Execute(null), () => page.AddEqBandCommand.Execute(null),
                () => page.EqBands[0].GainDb = 4, () => page.EqBands[1].FrequencyHz = 200, () => page.EqBands[1].Type = EqBandType.Notch,
                () => page.RemoveEqBandCommand.Execute(page.EqBands[0]),
            ];
            for (int i = 0; i < settings.Length; i++)
            {
                settings[i]();
                Assert.Equal(i + 1, changes());
            }
            Assert.Equal("True NO:200:0:0.707:1 -3 9 800 6 False 50", All(page.Shape));

            // The same again is none, and neither is what happens to a row that is gone.
            page.EqPreampDb = -3;
            var gone = page.EqBands[0];
            page.ClearEqBandsCommand.Execute(null);
            Assert.Equal(settings.Length + 1, changes());
            gone.GainDb = 9;
            page.ClearEqBandsCommand.Execute(null);
            Assert.Equal(settings.Length + 1, changes());
        }

        [Fact]
        public void Import_BringsBandsAndPreamp_AsOneChange()
        {
            var (page, changes) = Open(new SoundShape { EqBands = "PK:1000:3:1:1", CrossfeedLevel = 3 });
            string path = Path.Combine(Path.GetTempPath(), "PadForgeTest_" + Guid.NewGuid().ToString("N") + " ParametricEQ.txt");
            File.WriteAllText(path, Profile);
            try { page.ImportFile(path); }
            finally { File.Delete(path); }
            Assert.Equal(1, changes());
            Assert.Equal("True LSC:105:6.5:0.7:1|PK:125:-2.7:0.55:1 -6.3 3 700 4.5 True 98", FormattableString.Invariant(
                $"{page.EqEnabled} {page.Shape.EqBands} {page.EqPreampDb:0.#} {page.CrossfeedLevel} {page.CrossfeedCutHz} {page.CrossfeedFeedDb} {page.LimiterEnabled} {page.LimiterCeiling}"));
            Assert.Contains(Path.GetFileName(path), page.EqImportStatus);
            Assert.True(page.HasEqImportStatus);

            // The rows are the page's own.
            page.EqBands[1].GainDb = 1;
            Assert.Equal(2, changes());

            page.Shape = page.Shape;
            Assert.False(page.HasEqImportStatus);
        }

        /// <summary>The ten bands and the curve of a graphic equalizer come in
        /// the same way.</summary>
        [Fact]
        public void Import_ACurve_BecomesAtMost31Bands()
        {
            var (page, changes) = Open();
            page.ImportText("GraphicEQ: 20 -0.2; 50 -1; 200 -7; 1000 -6.5; 3000 -9; 8000 -3; 20000 -12", "the curve");
            Assert.InRange(page.EqBands.Count, 5, 31);
            Assert.True(page.EqEnabled);
            Assert.Equal(1, changes());
        }

        [Fact]
        public void Import_OfNothing_KeepsTheBandsAndSaysSo()
        {
            var (page, changes) = Open(new SoundShape { EqBands = "PK:1000:3:1:1" });
            page.ImportText("frequency,raw\n20,3", "a file");
            Assert.Equal(Strings.Instance.Pad_Audio_EqImport_NoFilters, page.EqImportStatus);
            page.ImportText(" ", "a file");
            Assert.Equal(Strings.Instance.Pad_Audio_EqImport_Empty, page.EqImportStatus);
            page.ImportFile(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "gone.txt"));
            Assert.NotEqual(Strings.Instance.Pad_Audio_EqImport_Empty, page.EqImportStatus);
            Assert.True(page.HasEqImportStatus);
            Assert.Equal("PK:1000:3:1:1", page.Shape.EqBands);
            Assert.Equal(0, changes());
        }

        [Fact]
        public void Resets_GoBackToTheDefault()
        {
            var (page, changes) = Open(new SoundShape
            {
                EqEnabled = true, EqBands = "PK:1000:3:1:1", EqPreampDb = -6, CrossfeedLevel = 9, CrossfeedCutHz = 650, CrossfeedFeedDb = 9.5,
                LimiterEnabled = false, LimiterCeiling = 70,
            });
            page.ResetEqPreampCommand.Execute(null);
            Assert.Equal((0, 1), (page.EqPreampDb, changes()));
            page.EqPreampDb = -6;
            page.ResetEqCommand.Execute(null);
            Assert.Equal(3, changes());
            foreach (var reset in new[] { page.ResetCrossfeedCommand, page.ResetCrossfeedCutCommand, page.ResetCrossfeedFeedCommand, page.ResetLimiterCommand, page.ResetLimiterCeilingCommand })
                reset.Execute(null);
            Assert.Equal(8, changes());
            Assert.Equal(All(new SoundShape()), All(page.Shape));
        }
    }
}
