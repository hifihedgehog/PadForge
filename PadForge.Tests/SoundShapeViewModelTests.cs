using System;
using System.Collections.ObjectModel;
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

        /// <summary>The two pages with an equalizer: the sound of a linked PC,
        /// and a controller's.</summary>
        private static (ObservableCollection<EqBandVm> Rows, Action<string> Import, Func<(string Bands, double Preamp, string Status)> Now) OpenEqualizer(bool controller)
        {
            if (!controller)
            {
                var page = new SoundShapeViewModel();
                return (page.EqBands, text => page.ImportText(text, "a file"), () => (page.Shape.EqBands, page.EqPreampDb, page.EqImportStatus));
            }
            var pad = new PadViewModel(0) { DeviceConfig = new DeviceSlotConfig() };
            return (pad.EqBands, text => pad.ImportAutoEqTextForTest(text, "a file"), () => (pad.DeviceConfig.AudioEqBands, pad.DeviceConfig.AudioEqPreampDb, pad.EqImportStatus));
        }

        private static string Imported(int bands, double preamp) => Strings.Counted(nameof(Strings.Pad_Audio_EqImport_Ok_Format), bands, preamp, "a file");

        /// <summary>A file may ask for more than a filter takes. The row says what
        /// the filter does then, and what is kept says the same.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Import_BeyondWhatAFilterTakes_ShowsWhatItSoundsLike(bool controller)
        {
            var (rows, import, now) = OpenEqualizer(controller);
            import("Filter 1: ON PK Fc 47 Hz Gain -9 dB Q 30\nFilter 2: ON PK Fc 5 Hz Gain 40 dB Q 0.01\nFilter 3: ON PK Fc 23000 Hz Gain -40 dB Q 1");
            Assert.Equal([(47f, -9f, 20f), (10f, 30f, 0.05f), (21600f, -30f, 1f)], rows.Select(row => (row.FrequencyHz, row.GainDb, row.Q)));
            Assert.Equal(("PK:47:-9:20:1|PK:10:30:0.05:1|PK:21600:-30:1:1", Imported(3, 0)), (now().Bands, now().Status));
        }

        /// <summary>A band at 24 kHz and above lies over everything there is to
        /// hear. It does nothing below it unless it is a low shelf or a high pass,
        /// so the others stay out of both pages. A file with nothing else has no
        /// filter for anybody.</summary>
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Import_ABandAboveEverythingThereIsToHear_StaysOut(bool controller)
        {
            var (rows, import, now) = OpenEqualizer(controller);
            import("Preamp: -3 dB\nFilter 1: ON PK Fc 24000 Hz Gain 6 dB Q 1\nFilter 2: ON PK Fc 100 Hz Gain 3 dB Q 1\nFilter 3: ON HSC Fc 30000 Hz Gain 6 dB Q 0.7\n"
                + "Filter 4: ON LSC Fc 30000 Hz Gain 2 dB Q 0.7\nFilter 5: ON LP Fc 30000 Hz\nFilter 6: ON NO Fc 30000 Hz\nFilter 7: ON HP Fc 30000 Hz Q 0.7");
            Assert.Equal([EqBandType.Peaking, EqBandType.LowShelf, EqBandType.HighPass], rows.Select(row => row.Type));
            var kept = now();
            Assert.Equal(("PK:100:3:1:1|LSC:21600:2:0.7:1|HP:21600:0:0.7:1", -3, Imported(3, -3)), kept);
            import("Filter 1: ON PK Fc 30000 Hz Gain 6 dB Q 1");
            Assert.Equal((kept.Bands, kept.Preamp, Strings.Instance.Pad_Audio_EqImport_NoFilters), now());
        }

        /// <summary>The line under the buttons names the preamp that is set, also
        /// where the file's goes beyond the setting.</summary>
        [Theory]
        [InlineData(false, -35, -30)]
        [InlineData(false, 20, 12)]
        [InlineData(true, -35, -30)]
        [InlineData(true, 20, 12)]
        public void Import_APreampBeyondItsLimits_NamesTheOneThatIsSet(bool controller, int file, int set)
        {
            var (_, import, now) = OpenEqualizer(controller);
            import($"Preamp: {file} dB\nFilter 1: ON PK Fc 100 Hz Gain 3 dB Q 1");
            Assert.Equal((set, Imported(1, set)), (now().Preamp, now().Status));
        }

        /// <summary>Saved bands beyond what a filter takes are shown as they sound
        /// too. At 24 kHz and above, a controller plays one at the highest
        /// frequency a band may have, and the sound of a linked PC leaves it
        /// out.</summary>
        [Fact]
        public void SavedBandsBeyondWhatAFilterTakes_AreShownAsTheySound()
        {
            const string saved = "PK:47:-9:30:1|PK:30000:6:1:1|LSC:30000:2:0.7:1";
            var (page, changes) = Open(new SoundShape { EqBands = saved });
            Assert.Equal(("PK:47:-9:20:1|LSC:21600:2:0.7:1", 0), (page.Shape.EqBands, changes()));

            var config = new DeviceSlotConfig { AudioEqBands = saved };
            var pad = new PadViewModel(0) { DeviceConfig = config };
            Assert.Equal([(47f, 20f), (21600f, 1f), (21600f, 0.7f)], pad.EqBands.Select(row => (row.FrequencyHz, row.Q)));
            // To show them is no change of the user's.
            Assert.Equal(saved, config.AudioEqBands);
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
