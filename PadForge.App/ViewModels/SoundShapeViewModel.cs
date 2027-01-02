using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime.CompilerServices;
using CommunityToolkit.Mvvm.Input;
using PadForge.Engine.Sound;
using PadForge.Resources.Strings;

namespace PadForge.ViewModels
{
    /// <summary>
    /// One <see cref="SoundShape"/> as a page edits it: how one output sounds,
    /// with the bands of its equalizer as rows. The page of a controller keeps
    /// the same settings in its device's config (PadViewModel.AudioDsp.cs).
    /// This one knows nothing of a device or of where the shape is kept.
    /// </summary>
    public sealed partial class SoundShapeViewModel : FiniteObservableObject
    {
        /// <summary>The user changed something. Once for each change, so an
        /// import is one, whatever it brings.</summary>
        public event Action Changed;

        private int _together;
        private bool _changed;

        private void Tell()
        {
            _changed = true;
            if (_together > 0) return;
            _changed = false;
            Changed?.Invoke();
        }

        /// <summary>Several settings that change at once.</summary>
        private void Together(Action change)
        {
            _together++;
            try { change(); }
            finally { _together--; }
            if (_changed) Tell();
        }

        private void Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (SetProperty(ref field, value, name)) Tell();
        }

        private void Set(ref double field, double value, [CallerMemberName] string name = null)
        {
            if (SetProperty(ref field, value, name)) Tell();
        }

        /// <summary>A new one of what stands here now. Another one fills
        /// everything anew and is no change of the user's. Null is the
        /// default.</summary>
        public SoundShape Shape
        {
            get => new()
            {
                EqEnabled = EqEnabled,
                EqBands = EqBandCodec.Encode(EqBands.Select(row => row.ToBand()).ToList()),
                EqPreampDb = EqPreampDb,
                CrossfeedLevel = CrossfeedLevel,
                CrossfeedCutHz = CrossfeedCutHz,
                CrossfeedFeedDb = CrossfeedFeedDb,
                LimiterEnabled = LimiterEnabled,
                LimiterCeiling = LimiterCeiling,
            };
            set
            {
                value ??= new SoundShape();
                _together++;
                try
                {
                    EqEnabled = value.EqEnabled;
                    // The sound does without a band over everything there is to hear, so there is no row for it.
                    Fill(EqBandCodec.Decode(value.EqBands).Where(band => !band.IsAbove(EqBand.EditorSampleRate)));
                    EqPreampDb = double.IsNaN(value.EqPreampDb) ? 0 : value.EqPreampDb;
                    CrossfeedLevel = value.CrossfeedLevel;
                    CrossfeedCutHz = value.CrossfeedCutHz;
                    CrossfeedFeedDb = double.IsNaN(value.CrossfeedFeedDb) ? SoundShape.DefaultCrossfeedFeedDb : value.CrossfeedFeedDb;
                    LimiterEnabled = value.LimiterEnabled;
                    LimiterCeiling = value.LimiterCeiling;
                }
                finally { _together--; }
                _changed = false;
                EqImportStatus = string.Empty;
            }
        }

        public ObservableCollection<EqBandVm> EqBands { get; } = new();

        private void Fill(IEnumerable<EqBand> bands)
        {
            foreach (var row in EqBands) row.Push = null;
            EqBands.Clear();
            foreach (var band in bands) EqBands.Add(new EqBandVm(band) { Push = Tell });
            Tell();
        }

        private bool _eqEnabled;
        public bool EqEnabled { get => _eqEnabled; set => Set(ref _eqEnabled, value); }

        private double _eqPreampDb;
        public double EqPreampDb
        {
            get => _eqPreampDb;
            set => Set(ref _eqPreampDb, Math.Clamp(value, SoundShape.MinPreampDb, SoundShape.MaxPreampDb));
        }

        private RelayCommand _addEqBandCommand;
        public RelayCommand AddEqBandCommand => _addEqBandCommand ??= new RelayCommand(() =>
        {
            EqBands.Add(new EqBandVm(new EqBand()) { Push = Tell });
            Tell();
        });

        private RelayCommand<EqBandVm> _removeEqBandCommand;
        public RelayCommand<EqBandVm> RemoveEqBandCommand => _removeEqBandCommand ??= new RelayCommand<EqBandVm>(row =>
        {
            if (row == null || !EqBands.Remove(row)) return;
            row.Push = null;
            Tell();
        });

        private RelayCommand _clearEqBandsCommand;
        public RelayCommand ClearEqBandsCommand => _clearEqBandsCommand ??= new RelayCommand(() =>
        {
            if (EqBands.Count > 0) Fill([]);
        });

        private string _eqImportStatus = string.Empty;

        /// <summary>What the last import did. One that finds nothing says so
        /// and leaves the equalizer as it is.</summary>
        public string EqImportStatus
        {
            get => _eqImportStatus;
            private set
            {
                if (SetProperty(ref _eqImportStatus, value)) OnPropertyChanged(nameof(HasEqImportStatus));
            }
        }

        public bool HasEqImportStatus => EqImportStatus.Length > 0;

        private RelayCommand _importAutoEqFileCommand;

        /// <summary>From one of the files that AutoEq offers.</summary>
        public RelayCommand ImportAutoEqFileCommand => _importAutoEqFileCommand ??= new RelayCommand(() =>
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = Strings.Instance.Pad_Audio_EqImportFileTitle,
                Filter = Strings.Instance.FileDialog_AutoEqFilter,
                CheckFileExists = true,
            };
            try { if (dialog.ShowDialog() != true) return; }
            catch { return; }
            ImportFile(dialog.FileName);
        });

        private RelayCommand _importAutoEqCommand;

        /// <summary>From the clipboard.</summary>
        public RelayCommand ImportAutoEqCommand => _importAutoEqCommand ??= new RelayCommand(() => Import(
            () => System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : null,
            Strings.Instance.Pad_Audio_EqImport_ClipboardLabel));

        public void ImportFile(string path) => Import(() => System.IO.File.ReadAllText(path), System.IO.Path.GetFileName(path));

        private void Import(Func<string> read, string from)
        {
            string text;
            try { text = read(); }
            // The file is gone, or another program holds the clipboard.
            catch (Exception ex)
            {
                EqImportStatus = string.Format(Strings.Instance.Pad_Audio_EqImport_ReadFailed_Format, ex.Message);
                return;
            }
            ImportText(text, from);
        }

        /// <summary>A profile is the whole correction for one headphone, so it
        /// takes the place of the bands that are there and brings its own
        /// preamp.</summary>
        /// <param name="from">Where the text comes from, for the user.</param>
        public void ImportText(string text, string from)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                EqImportStatus = Strings.Instance.Pad_Audio_EqImport_Empty;
                return;
            }
            var (bands, preamp) = AutoEqProfile.Parse(text);
            if (bands.Count == 0)
            {
                EqImportStatus = Strings.Instance.Pad_Audio_EqImport_NoFilters;
                return;
            }
            Together(() =>
            {
                Fill(bands);
                EqPreampDb = preamp;
                EqEnabled = true;
            });
            EqImportStatus = Strings.Counted(nameof(Strings.Pad_Audio_EqImport_Ok_Format), bands.Count, EqPreampDb, from);
        }

        private RelayCommand _resetEqCommand;
        public RelayCommand ResetEqCommand => _resetEqCommand ??= new RelayCommand(() => Together(() =>
        {
            EqEnabled = false;
            EqPreampDb = 0;
            ClearEqBandsCommand.Execute(null);
        }));

        private RelayCommand _resetEqPreampCommand;
        public RelayCommand ResetEqPreampCommand => _resetEqPreampCommand ??= new RelayCommand(() => EqPreampDb = 0);

        private int _crossfeedLevel;
        public int CrossfeedLevel
        {
            get => _crossfeedLevel;
            set
            {
                if (!SetProperty(ref _crossfeedLevel, Math.Clamp(value, CrossfeedStage.Off, CrossfeedStage.MaxLevel))) return;
                OnPropertyChanged(nameof(CrossfeedIsCustom));
                Tell();
            }
        }

        /// <summary>The two values below count at this level alone.</summary>
        public bool CrossfeedIsCustom => CrossfeedLevel == CrossfeedStage.Custom;

        private int _crossfeedCutHz = SoundShape.DefaultCrossfeedCutHz;
        public int CrossfeedCutHz
        {
            get => _crossfeedCutHz;
            set => Set(ref _crossfeedCutHz, Math.Clamp(value, CrossfeedStage.MinCutHz, CrossfeedStage.MaxCutHz));
        }

        private double _crossfeedFeedDb = SoundShape.DefaultCrossfeedFeedDb;
        public double CrossfeedFeedDb
        {
            get => _crossfeedFeedDb;
            set => Set(ref _crossfeedFeedDb, Math.Clamp(value, CrossfeedStage.MinFeedDb, CrossfeedStage.MaxFeedDb));
        }

        private RelayCommand _resetCrossfeedCommand;
        public RelayCommand ResetCrossfeedCommand => _resetCrossfeedCommand ??= new RelayCommand(() => CrossfeedLevel = CrossfeedStage.Off);

        private RelayCommand _resetCrossfeedCutCommand;
        public RelayCommand ResetCrossfeedCutCommand => _resetCrossfeedCutCommand ??= new RelayCommand(() => CrossfeedCutHz = SoundShape.DefaultCrossfeedCutHz);

        private RelayCommand _resetCrossfeedFeedCommand;
        public RelayCommand ResetCrossfeedFeedCommand => _resetCrossfeedFeedCommand ??= new RelayCommand(() => CrossfeedFeedDb = SoundShape.DefaultCrossfeedFeedDb);

        private bool _limiterEnabled = true;
        public bool LimiterEnabled { get => _limiterEnabled; set => Set(ref _limiterEnabled, value); }

        private int _limiterCeiling = SoundShape.DefaultLimiterCeiling;
        public int LimiterCeiling
        {
            get => _limiterCeiling;
            set => Set(ref _limiterCeiling, Math.Clamp(value, SoundShape.MinLimiterCeiling, 100));
        }

        private RelayCommand _resetLimiterCommand;
        public RelayCommand ResetLimiterCommand => _resetLimiterCommand ??= new RelayCommand(() => LimiterEnabled = true);

        private RelayCommand _resetLimiterCeilingCommand;
        public RelayCommand ResetLimiterCeilingCommand => _resetLimiterCeilingCommand ??= new RelayCommand(() => LimiterCeiling = SoundShape.DefaultLimiterCeiling);
    }
}
