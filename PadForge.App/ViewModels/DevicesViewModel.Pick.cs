using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.Input;
using PadForge.Common.Input;
using PadForge.Resources.Strings;

namespace PadForge.ViewModels
{
    /// <summary>A tile of the picked devices' stack on the panel's stage
    /// (#611): the device, where its tile stands from the stage's middle, and
    /// whether it is the front one.</summary>
    public sealed class PickedTile
    {
        public DeviceRowViewModel Row { get; init; }
        public double X { get; init; }
        public double Y { get; init; }
        public int Z { get; init; }
        public bool IsFront { get; init; }
    }

    /// <summary>
    /// The devices picked on the Devices page (#611). Ctrl and Shift pick
    /// several rows, across the main list and its folds. One device picked
    /// shows that device's panel (<see cref="SelectedDevice"/>), and several
    /// show one panel for all of them: Used By, Hide from List or Show in
    /// List, Copy Details and Remove Devices. Nothing is picked when the page
    /// opens.
    /// </summary>
    public partial class DevicesViewModel
    {
        private List<DeviceRowViewModel> _picked = new();
        private bool _settingPick;

        /// <summary>The picked rows, in the lists' order.</summary>
        public IReadOnlyList<DeviceRowViewModel> PickedDevices => _picked;

        public int PickedCount => _picked.Count;

        /// <summary>Whether nothing is picked: the panel's hint shows.</summary>
        public bool HasNoPick => _picked.Count == 0;

        /// <summary>Whether several devices are picked: the panel for all of
        /// them shows.</summary>
        public bool IsBatch => _picked.Count > 1;

        /// <summary>Picks these rows, in this order. A row the page no
        /// longer holds is left out. <see cref="SelectedDevice"/> becomes the
        /// one device picked, or none for no device or several.</summary>
        public void SetPicked(IEnumerable<DeviceRowViewModel> rows)
        {
            var next = new List<DeviceRowViewModel>();
            if (rows != null)
                foreach (var row in rows)
                    if (row != null && !next.Contains(row) && Devices.Contains(row)) next.Add(row);
            bool same = next.SequenceEqual(_picked);
            _picked = next;
            _settingPick = true;
            try
            {
                SelectedDevice = next.Count == 1 ? next[0] : null;
            }
            finally
            {
                _settingPick = false;
            }
            if (!same) RaisePick();
        }

        /// <summary>Something set <see cref="SelectedDevice"/> itself: a
        /// search's landing, a program, a removal. The pick follows it.</summary>
        private void FollowSelectedDevice(DeviceRowViewModel value)
        {
            if (_settingPick) return;
            var next = value != null ? new List<DeviceRowViewModel> { value } : new List<DeviceRowViewModel>();
            if (next.SequenceEqual(_picked)) return;
            _picked = next;
            RaisePick();
        }

        /// <summary>The panel's heading for several devices: how many, never
        /// one, since one device shows its own panel.</summary>
        public string BatchTitle => IsBatch
            ? string.Format(Strings.Instance.Devices_SelectedCount_Format, _picked.Count)
            : string.Empty;

        /// <summary>The kinds the picked devices are, each once, as their rows
        /// name them.</summary>
        public string BatchKinds => string.Join(", ",
            _picked.Select(d => d.DeviceType).Where(t => !string.IsNullOrEmpty(t)).Distinct());

        /// <summary>The first four picked devices, which the panel names.</summary>
        public IReadOnlyList<DeviceRowViewModel> BatchNames => _picked.Take(BatchNamesShown).ToList();

        internal const int BatchNamesShown = 4;

        public bool HasBatchMore => _picked.Count > BatchNamesShown;

        /// <summary>How many more devices are picked than the panel names.</summary>
        public string BatchMore => HasBatchMore
            ? string.Format(Strings.Instance.Devices_SelectedMore_Format, _picked.Count - BatchNamesShown)
            : string.Empty;

        /// <summary>Up to three picked devices' tiles, stacked on the stage:
        /// the first in front at the lower left, each next one 16 to the
        /// right and 12 up behind it, the stack centered.</summary>
        public IReadOnlyList<PickedTile> BatchStack
        {
            get
            {
                var tiles = new List<PickedTile>();
                int n = Math.Min(3, _picked.Count);
                double mid = (n - 1) / 2.0;
                for (int k = 0; k < n; k++)
                    tiles.Add(new PickedTile { Row = _picked[k], X = (k - mid) * 16, Y = -(k - mid) * 12, Z = n - k, IsFront = k == 0 });
                return tiles;
            }
        }

        /// <summary>Whether a picked device stands in the lists: Hide from
        /// List has one to move.</summary>
        public bool CanHidePicked => _picked.Any(d => !d.IsHiddenFromList);

        /// <summary>Whether a picked device stands in the Hidden fold: Show in
        /// List has one to move.</summary>
        public bool CanShowPicked => _picked.Any(d => d.IsHiddenFromList);

        /// <summary>The Used By chips for several devices: each controller's
        /// chip filled while every picked device is assigned to it, with an
        /// ember edge while some are.</summary>
        public ObservableCollection<SlotButtonItem> BatchSlotItems { get; } = new();

        private void RaisePick()
        {
            OnPropertyChanged(nameof(PickedDevices));
            OnPropertyChanged(nameof(PickedCount));
            OnPropertyChanged(nameof(HasNoPick));
            OnPropertyChanged(nameof(IsBatch));
            OnPropertyChanged(nameof(BatchTitle));
            OnPropertyChanged(nameof(BatchKinds));
            OnPropertyChanged(nameof(BatchNames));
            OnPropertyChanged(nameof(HasBatchMore));
            OnPropertyChanged(nameof(BatchMore));
            OnPropertyChanged(nameof(BatchStack));
            RaiseHidingFacts();
            RefreshBatchSlots();
        }

        private void RaiseHidingFacts()
        {
            OnPropertyChanged(nameof(CanHidePicked));
            OnPropertyChanged(nameof(CanShowPicked));
            _hideFromListCommand?.NotifyCanExecuteChanged();
            _showInListCommand?.NotifyCanExecuteChanged();
            _batchToggleSlotCommand?.NotifyCanExecuteChanged();
        }

        /// <summary>Puts the batch chips in step with the controllers and the
        /// picked devices' assignments. Nothing while one device or none is
        /// picked.</summary>
        internal void RefreshBatchSlots()
        {
            if (!IsBatch)
            {
                BatchSlotItems.Clear();
                OnPropertyChanged(nameof(HasBatchSlots));
                return;
            }
            var assigned = _picked.Select(d => SettingsManager.GetAssignedSlots(d.InstanceGuid)).ToList();
            // The same controllers in the same order keep their chips and
            // change only their states, as RefreshSlotButtons does, so a chip
            // pressed from the keyboard keeps the focus.
            bool sameControllers = BatchSlotItems.Count == ActiveSlotItems.Count;
            for (int i = 0; sameControllers && i < ActiveSlotItems.Count; i++)
            {
                var have = BatchSlotItems[i];
                var slot = ActiveSlotItems[i];
                sameControllers = have.PadIndex == slot.PadIndex && have.VcType == slot.VcType
                    && have.SlotNumber == slot.SlotNumber && have.TypeNumber == slot.TypeNumber;
            }
            if (!sameControllers)
            {
                BatchSlotItems.Clear();
                foreach (var slot in ActiveSlotItems)
                    BatchSlotItems.Add(new SlotButtonItem
                    {
                        PadIndex = slot.PadIndex,
                        SlotNumber = slot.SlotNumber,
                        VcType = slot.VcType,
                        TypeNumber = slot.TypeNumber,
                    });
            }
            foreach (var chip in BatchSlotItems)
            {
                int on = assigned.Count(slots => slots.Contains(chip.PadIndex));
                chip.IsAssigned = on == _picked.Count;
                chip.IsPartly = on > 0 && on < _picked.Count;
            }
            OnPropertyChanged(nameof(HasBatchSlots));
        }

        /// <summary>Whether a controller exists for the chips. With none, the
        /// panel for several devices leaves Used By out, since New Controller
        /// takes one device.</summary>
        public bool HasBatchSlots => BatchSlotItems.Count > 0;

        /// <summary>Raised with the slot, whether to assign or unassign, and
        /// the devices, when a batch chip is clicked. DeviceService does it
        /// for each device, as the one-device chip does for one.</summary>
        public event EventHandler<(int PadIndex, bool Assign, IReadOnlyList<Guid> Devices)> BatchSlotRequested;

        private RelayCommand<int> _batchToggleSlotCommand;

        /// <summary>A batch chip: every picked device onto the controller, or,
        /// while all of them are on it, all of them off.</summary>
        public RelayCommand<int> BatchToggleSlotCommand =>
            _batchToggleSlotCommand ??= new RelayCommand<int>(
                padIndex =>
                {
                    var devices = _picked.ToList();
                    bool all = devices.All(d => SettingsManager.GetAssignedSlots(d.InstanceGuid).Contains(padIndex));
                    if (all && !MayUnassign(BatchSlotItems.FirstOrDefault(c => c.PadIndex == padIndex), padIndex, devices))
                        return;
                    BatchSlotRequested?.Invoke(this, (padIndex, !all, devices.Select(d => d.InstanceGuid).ToList()));
                    RefreshBatchSlots();
                },
                _ => IsBatch);

        /// <summary>Raised with the devices and their new state when Hide from
        /// List or Show in List moves them. DeviceService saves it on each
        /// device's record.</summary>
        public event EventHandler<(IReadOnlyList<Guid> Devices, bool Hidden)> ListHidingRequested;

        private RelayCommand _hideFromListCommand;
        private RelayCommand _showInListCommand;

        /// <summary>Hide from List: the picked devices leave their groups for
        /// the Hidden fold.</summary>
        public RelayCommand HideFromListCommand =>
            _hideFromListCommand ??= new RelayCommand(() => SetHiddenFromList(_picked.ToList(), true), () => CanHidePicked);

        /// <summary>Show in List: the picked devices go back to their
        /// groups.</summary>
        public RelayCommand ShowInListCommand =>
            _showInListCommand ??= new RelayCommand(() => SetHiddenFromList(_picked.ToList(), false), () => CanShowPicked);

        /// <summary>Moves rows to the Hidden fold or back. The device keeps
        /// working: this page and the Unmapped Device Overlay, which leaves a
        /// hidden device out, are the flag's only readers. The pick is let
        /// go, since the rows have left the list they were picked in.</summary>
        internal void SetHiddenFromList(IReadOnlyList<DeviceRowViewModel> rows, bool hidden)
        {
            var changed = rows.Where(r => r != null && r.IsHiddenFromList != hidden).ToList();
            if (changed.Count == 0) return;
            foreach (var row in changed) row.IsHiddenFromList = hidden;
            ListHidingRequested?.Invoke(this, (changed.Select(r => r.InstanceGuid).ToList(), hidden));
            SetPicked(null);
            RefreshCounts();
        }
    }
}
