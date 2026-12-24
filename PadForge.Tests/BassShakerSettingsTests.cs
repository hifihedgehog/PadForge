using System;
using System.Collections.Generic;
using PadForge.Common.Input;
using PadForge.Engine.Common;
using PadForge.Engine.Data;
using PadForge.ViewModels;
using Xunit;

namespace PadForge.Tests
{
    /// <summary>
    /// The Bass Shakers card's Minimum Output and Response Curve (#631) in
    /// the controller page's view model: what is typed or dragged
    /// goes to the slot's config, held to its range, and a reset takes it
    /// back. RumbleAudioProviderTests has the sound the two make, and
    /// RumbleAudioTests their saving. The card stays off in these tests, so
    /// the renderer finds nothing to play and opens no sound device.
    /// </summary>
    [Collection("SettingsManagerStatics")]
    public class BassShakerSettingsTests : IDisposable
    {
        private const int Slot = 0;
        private readonly MappingSet[] _sets = SettingsManager.SlotMappingSets;
        private readonly MappingSet _set = new() { RumbleAudio = new RumbleAudioConfig { Enabled = false } };
        private readonly PadViewModel _pad;
        private readonly List<string> _raised = new();
        private int _edits;

        public BassShakerSettingsTests()
        {
            SettingsManager.SlotMappingSets = new MappingSet[InputManager.MaxPads];
            SettingsManager.SlotMappingSets[Slot] = _set;
            _pad = new PadViewModel(Slot) { ConfigItemDirtyCallback = () => _edits++ };
            _pad.PropertyChanged += (_, e) => _raised.Add(e.PropertyName);
        }

        public void Dispose()
        {
            RumbleAudioService.StopTest(Slot);
            SettingsManager.SlotMappingSets = _sets;
        }

        private (int Minimum, int Curve) Saved => (_set.RumbleAudio.MinimumOutputPercent, _set.RumbleAudio.ResponseCurvePercent);

        [Fact]
        public void MinimumOutput_GoesToTheSlotsConfig_HeldToItsRange()
        {
            Assert.Equal(0, _pad.RumbleAudioMinimumOutput);
            foreach (var (typed, kept) in new[] { (18, 18), (90, 50), (-3, 0), (50, 50) })
            {
                _edits = 0;
                _raised.Clear();
                _pad.RumbleAudioMinimumOutput = typed;
                Assert.Equal(kept, _pad.RumbleAudioMinimumOutput);
                Assert.Equal((kept, 100), Saved);
                Assert.Equal(1, _edits);
                Assert.Contains(nameof(PadViewModel.RumbleAudioMinimumOutput), _raised);
            }
            // The value it has already is no edit.
            _pad.RumbleAudioMinimumOutput = 50;
            Assert.Equal(1, _edits);
        }

        [Fact]
        public void ResponseCurve_IsSavedInWholeHundredths_HeldToItsRange()
        {
            Assert.Equal(1.0, _pad.RumbleAudioResponseCurve);
            // Every step of the slider.
            for (int step = 0; step <= 16; step++)
            {
                _pad.RumbleAudioResponseCurve = 0.2 + step * 0.05;
                Assert.Equal((0, 20 + step * 5), Saved);
                Assert.Equal((20 + step * 5) / 100.0, _pad.RumbleAudioResponseCurve);
            }
            // 0.29 * 100 is just under 29, which a cast alone would save as 28.
            foreach (var (typed, kept) in new[] { (0.37, 37), (0.29, 29), (0.0, 20), (1.7, 100), (-1.0, 20), (0.374, 37), (0.6, 60) })
            {
                _edits = 0;
                _raised.Clear();
                _pad.RumbleAudioResponseCurve = typed;
                Assert.Equal((0, kept), Saved);
                Assert.Equal(1, _edits);
                Assert.Contains(nameof(PadViewModel.RumbleAudioResponseCurve), _raised);
            }
            // The value it has already is no edit, and what is not a number
            // changes nothing.
            _edits = 0;
            foreach (double typed in new[] { 0.6, 0.604, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
                _pad.RumbleAudioResponseCurve = typed;
            Assert.Equal((0, 60), Saved);
            Assert.Equal(0, _edits);
        }

        /// <summary>A file edited by hand can hold any number. The card shows
        /// the one the sound uses, and showing it writes nothing.</summary>
        [Theory]
        [InlineData(150, 80, 500, 100, 50, 1.0)]
        [InlineData(-10, -5, 0, 0, 0, 0.2)]
        public void ANumberOutsideItsRange_ShowsTheOneTheSoundUses(
            int master, int minimum, int curve, int masterShown, int minimumShown, double curveShown)
        {
            _set.RumbleAudio = new RumbleAudioConfig
            {
                MasterGainPercent = master, MinimumOutputPercent = minimum, ResponseCurvePercent = curve,
            };
            _pad.ReloadRumbleAudio();
            Assert.Equal(masterShown, _pad.RumbleAudioMasterGain);
            Assert.Equal(minimumShown, _pad.RumbleAudioMinimumOutput);
            Assert.Equal(curveShown, _pad.RumbleAudioResponseCurve);
            Assert.Equal(master, _set.RumbleAudio.MasterGainPercent);
            Assert.Equal((minimum, curve), Saved);
            Assert.Equal(0, _edits);
        }

        /// <summary>A slot whose card was never on has no config: both show
        /// what they do nothing at, and neither makes one.</summary>
        [Fact]
        public void BeforeTheCardWasEverOn_BothShowTheirDefaults_AndWriteNothing()
        {
            _set.RumbleAudio = null;
            Assert.Equal(0, _pad.RumbleAudioMinimumOutput);
            Assert.Equal(1.0, _pad.RumbleAudioResponseCurve);
            _pad.RumbleAudioMinimumOutput = 20;
            _pad.RumbleAudioResponseCurve = 0.5;
            Assert.Null(_set.RumbleAudio);
            Assert.Equal(0, _edits);
        }

        [Fact]
        public void EachResetTakesItsOwnBack_AndResetAllTakesBoth()
        {
            void Author()
            {
                _pad.RumbleAudioMinimumOutput = 25;
                _pad.RumbleAudioResponseCurve = 0.4;
                Assert.Equal((25, 40), Saved);
            }
            Author();
            _pad.ResetRumbleAudioMinimumOutputCommand.Execute(null);
            Assert.Equal((0, 40), Saved);
            Author();
            _pad.ResetRumbleAudioResponseCurveCommand.Execute(null);
            Assert.Equal((25, 100), Saved);
            Author();
            _pad.ResetRumbleAudioAllCommand.Execute(null);
            Assert.Equal((0, 100), Saved);
        }

        /// <summary>A profile, a paste or Reset to Defaults puts another config
        /// on the slot, and the card reads both again.</summary>
        [Fact]
        public void AnotherConfigOnTheSlot_ShowsItsOwn()
        {
            _set.RumbleAudio = new RumbleAudioConfig { MinimumOutputPercent = 12, ResponseCurvePercent = 60 };
            _pad.ReloadRumbleAudio();
            Assert.Contains(nameof(PadViewModel.RumbleAudioMinimumOutput), _raised);
            Assert.Contains(nameof(PadViewModel.RumbleAudioResponseCurve), _raised);
            Assert.Equal(12, _pad.RumbleAudioMinimumOutput);
            Assert.Equal(0.6, _pad.RumbleAudioResponseCurve);
            Assert.Equal(0, _edits);
        }

        /// <summary>The Test beside Minimum Output sends the weakest rumble to
        /// the low motor's tone, and a tone's own Test the strongest to
        /// that tone.</summary>
        [Fact]
        public void TheTests_SendTheWeakestRumbleAndTheStrongest()
        {
            _pad.RumbleAudioTestMinimumCommand.Execute(null);
            Assert.Equal(LfeOutputState.Pack(RumbleAudioService.WeakestRumble, 0, 0, 0), RumbleAudioService.ReadTestPack(Slot, out int sweepHz));
            Assert.Equal(0, sweepHz);
            _pad.RumbleAudioVoices[1].TestCommand.Execute(null);
            Assert.Equal(LfeOutputState.Pack(0, 65535, 0, 0), RumbleAudioService.ReadTestPack(Slot, out _));
            _pad.RumbleAudioStopTestCommand.Execute(null);
            Assert.Equal(0L, RumbleAudioService.ReadTestPack(Slot, out _));
        }
    }
}
